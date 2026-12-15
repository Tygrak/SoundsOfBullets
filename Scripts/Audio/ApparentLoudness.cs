using System;

namespace SoundOfBullets.Audio;

/// <summary>
/// Perceived loudness measurement for a decoded track.
///
/// <para>Plain RMS / peak dB is not a good guide to how loud music sounds: the
/// ear is much less sensitive to low frequencies and a short quiet intro should
/// not drag the whole track's level down. This follows the ITU-R BS.1770
/// loudness model (the LUFS scale used by broadcast and streaming loudness
/// normalisation):</para>
/// <list type="number">
/// <item><description>K-weighting: a +4 dB high shelf around 1.7 kHz and a
/// ~38 Hz high-pass, implemented as two biquads whose coefficients are derived
/// for the decoded sample rate (not the 48 kHz reference table).</description></item>
/// <item><description>400 ms blocks with 75% overlap, measuring mean squared
/// K-weighted amplitude.</description></item>
/// <item><description>Absolute (-70 LUFS) and relative (-10 LU) gating, so
/// silence and the quietest passages do not dominate the result.</description></item>
/// </list>
///
/// <para>The decoder downmixes to mono, so this is the mono BS.1770 loudness;
/// only relative levels between tracks matter for normalisation, and the chart
/// generator's target was measured with this same function.</para>
/// </summary>
public static class ApparentLoudness
{
    /// <summary>
    /// Level auto-generated charts target: Kantina measures about -15.79 LUFS
    /// with this model, and a new chart is aimed 0.5 LU just under it.
    /// </summary>
    public const float TargetLufs = -16.3f;

    /// <summary>
    /// Linear playback gain that moves a track from <paramref name="lufs"/> toward
    /// <see cref="TargetLufs"/>. Headroom keeps the boosted waveform below 0.98,
    /// and the gain is clamped so very quiet or very loud masters only move "a bit".
    /// </summary>
    public static float NormalisedGain(float lufs, float peak)
    {
        if (float.IsNaN(lufs) || float.IsNaN(peak) || lufs <= -60f || peak <= 0.0001f)
        {
            return 1f;
        }

        double desired = Math.Pow(10.0, (TargetLufs - lufs) / 20.0);
        double headroom = 0.98 / peak;
        double gain = Math.Min(desired, headroom);
        return Math.Clamp((float)gain, 0.25f, 1.75f);
    }

    /// <summary>Integrated gated loudness in LUFS. Silence returns -70.</summary>
    public static float MeasureLufs(float[] samples, int sampleRate)
    {
        if (samples.Length == 0 || sampleRate < 8000)
        {
            return -70f;
        }

        Biquad shelf = Biquad.HighShelf(sampleRate, 1681.974450955533, 3.999843853973347, 0.7071752369554196);
        Biquad highPass = Biquad.HighPass(sampleRate, 38.13547087602444, 0.5003270373238773);

        var weighted = new float[samples.Length];

        for (int i = 0; i < samples.Length; i++)
        {
            double y = highPass.Process(shelf.Process(samples[i]));
            weighted[i] = (float)y;
        }

        int block = Math.Max(1, (int)Math.Round(sampleRate * 0.4));
        int hop = Math.Max(1, (int)Math.Round(sampleRate * 0.1));

        if (samples.Length < block)
        {
            // Too short for a gating window: measure what is there.
            double only = 0.0;
            for (int i = 0; i < weighted.Length; i++)
            {
                only += weighted[i] * (double)weighted[i];
            }

            only /= Math.Max(1, weighted.Length);
            return (float)(-0.691 + 10.0 * Math.Log10(only + 1e-12));
        }

        int blockCount = (samples.Length - block) / hop + 1;
        var energies = new double[blockCount];

        for (int b = 0; b < blockCount; b++)
        {
            int start = b * hop;
            double sum = 0.0;

            for (int i = start; i < start + block; i++)
            {
                double v = weighted[i];
                sum += v * v;
            }

            energies[b] = sum / block;
        }

        // Absolute gate at -70 LUFS.
        double absSum = 0.0;
        int absCount = 0;

        for (int b = 0; b < blockCount; b++)
        {
            double loudness = BlockLoudness(energies[b]);
            if (loudness > -70.0)
            {
                absSum += energies[b];
                absCount++;
            }
        }

        if (absCount == 0)
        {
            return -70f;
        }

        double absMean = absSum / absCount;
        double relativeThreshold = BlockLoudness(absMean) - 10.0;

        // Relative gate: ignore blocks more than 10 LU below the gated mean.
        double gatedSum = 0.0;
        int gatedCount = 0;

        for (int b = 0; b < blockCount; b++)
        {
            if (BlockLoudness(energies[b]) > relativeThreshold)
            {
                gatedSum += energies[b];
                gatedCount++;
            }
        }

        if (gatedCount == 0)
        {
            return (float)BlockLoudness(absMean);
        }

        return (float)BlockLoudness(gatedSum / gatedCount);
    }

    /// <summary>Highest absolute sample value in the buffer, 0..1 (or higher if clipped).</summary>
    public static float Peak(float[] samples)
    {
        float peak = 0f;

        for (int i = 0; i < samples.Length; i++)
        {
            float v = Math.Abs(samples[i]);
            if (v > peak)
            {
                peak = v;
            }
        }

        return peak;
    }

    private static double BlockLoudness(double energy) =>
        -0.691 + 10.0 * Math.Log10(energy + 1e-12);

    /// <summary>Transposed direct-form II biquad, normalized so a0 = 1.</summary>
    private struct Biquad
    {
        public double B0, B1, B2, A1, A2;
        private double _z1, _z2;

        public double Process(double x)
        {
            double y = B0 * x + _z1;
            _z1 = B1 * x - A1 * y + _z2;
            _z2 = B2 * x - A2 * y;
            return y;
        }

        /// <summary>RBJ cookbook high-shelf, matching BS.1770's K-weighting pre-filter.</summary>
        public static Biquad HighShelf(int fs, double f0, double gainDb, double q)
        {
            double a = Math.Pow(10.0, gainDb / 40.0);
            double w0 = 2.0 * Math.PI * f0 / fs;
            double cos = Math.Cos(w0);
            double sin = Math.Sin(w0);
            double alpha = sin / (2.0 * q);
            double sqrtA = Math.Sqrt(a);

            double b0 = a * ((a + 1.0) + (a - 1.0) * cos + 2.0 * sqrtA * alpha);
            double b1 = -2.0 * a * ((a - 1.0) + (a + 1.0) * cos);
            double b2 = a * ((a + 1.0) + (a - 1.0) * cos - 2.0 * sqrtA * alpha);
            double a0 = (a + 1.0) - (a - 1.0) * cos + 2.0 * sqrtA * alpha;
            double a1 = 2.0 * ((a - 1.0) - (a + 1.0) * cos);
            double a2 = (a + 1.0) - (a - 1.0) * cos - 2.0 * sqrtA * alpha;

            return new Biquad
            {
                B0 = b0 / a0,
                B1 = b1 / a0,
                B2 = b2 / a0,
                A1 = a1 / a0,
                A2 = a2 / a0,
            };
        }

        /// <summary>RBJ cookbook second-order high-pass, matching the BS.1770 RLB stage.</summary>
        public static Biquad HighPass(int fs, double f0, double q)
        {
            double w0 = 2.0 * Math.PI * f0 / fs;
            double cos = Math.Cos(w0);
            double sin = Math.Sin(w0);
            double alpha = sin / (2.0 * q);

            double b0 = (1.0 + cos) * 0.5;
            double b1 = -(1.0 + cos);
            double b2 = (1.0 + cos) * 0.5;
            double a0 = 1.0 + alpha;
            double a1 = -2.0 * cos;
            double a2 = 1.0 - alpha;

            return new Biquad
            {
                B0 = b0 / a0,
                B1 = b1 / a0,
                B2 = b2 / a0,
                A1 = a1 / a0,
                A2 = a2 / a0,
            };
        }
    }
}
