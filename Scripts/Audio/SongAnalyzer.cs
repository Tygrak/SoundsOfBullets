using System;
using System.Collections.Generic;

namespace SoundOfBullets.Audio;

/// <summary>
/// Automatic music analysis for the danmaku generator.
///
/// <para>Pipeline (all incremental so a long track never freezes the game):</para>
/// <list type="number">
/// <item><description>Short-time Fourier transform: 1024-sample Hann windows with a
/// 256-sample hop (46 ms window, 11.6 ms hop at 22.05 kHz).</description></item>
/// <item><description>Per frame: spectral flux (a broadband onset detector), flux
/// restricted to the kick / snare / hi-hat bands, RMS loudness and the spectral
/// centroid (brightness).</description></item>
/// <item><description>Onset picking on an adaptively thresholded flux curve. Each
/// onset is labelled kick / snare / hat by which band rose the most.</description></item>
/// <item><description>Tempo: autocorrelation of the onset envelope, then an octave
/// check (half / double) scored with a comb filter, and a phase search to place the
/// beat grid.</description></item>
/// <item><description>Per-bar intensity, a 12-bin chroma for key detection, and
/// section-level loudness used to scale the bullet patterns.</description></item>
/// </list>
/// </summary>
public sealed class SongAnalyzer
{
    private const int SampleRate = 22050;
    private const int FftSize = 1024;
    private const int Hop = 256;
    private const int FramesPerStep = 240;

    private readonly float[] _samples;
    private readonly int _sampleCount;
    private readonly Fft _fft = new(FftSize);
    private readonly float[] _window;
    private readonly float[] _re = new float[FftSize];
    private readonly float[] _im = new float[FftSize];
    private readonly float[] _magnitude = new float[FftSize / 2];
    private readonly float[] _previous = new float[FftSize / 2];

    private readonly List<float> _flux = new(8192);
    private readonly List<float> _kickFlux = new(8192);
    private readonly List<float> _snareFlux = new(8192);
    private readonly List<float> _hatFlux = new(8192);
    private readonly List<float> _rms = new(8192);

    /// <summary>Sustained energy per band: bass, low, mid, high, air.</summary>
    private readonly List<float>[] _bands =
    {
        new(8192), new(8192), new(8192), new(8192), new(8192),
    };

    private static readonly (float Low, float High)[] BandRanges =
    {
        (30f, 120f),
        (120f, 500f),
        (500f, 2000f),
        (2000f, 6000f),
        (6000f, 11000f),
    };
    private readonly List<float> _centroid = new(8192);
    private readonly float[] _chroma = new float[12];

    /// <summary>Dominant MIDI note per frame, 0 when there is no clear pitch.</summary>
    private readonly List<float> _frameMidi = new(8192);

    // --- narrow bands used to spot a whole new layer entering the mix ---------
    private const int LayerBandCount = 64;
    private const float LayerBandBase = 40f;
    private const float LayerBandRatio = 1.187f;   // quarter octaves

    private static readonly float[] LayerBandCentres = BuildLayerCentres();
    private static readonly int[] BinLayer = BuildBinLayerMap();

    private readonly List<float>[] _layerBands = CreateLayerBands();

    private static float[] BuildLayerCentres()
    {
        var centres = new float[LayerBandCount];

        for (int i = 0; i < LayerBandCount; i++)
        {
            centres[i] = LayerBandBase * MathF.Pow(LayerBandRatio, i + 0.5f);
        }

        return centres;
    }

    private static List<float>[] CreateLayerBands()
    {
        var lists = new List<float>[LayerBandCount];

        for (int i = 0; i < LayerBandCount; i++)
        {
            lists[i] = new List<float>(8192);
        }

        return lists;
    }

    /// <summary>FFT bin to quarter-octave band, or -1 outside the analysed range.</summary>
    private static int[] BuildBinLayerMap()
    {
        var map = new int[FftSize / 2];
        double binHz = SampleRate / (double)FftSize;

        for (int i = 1; i < map.Length; i++)
        {
            float frequency = (float)(i * binHz);
            int band = -1;

            if (frequency >= LayerBandBase)
            {
                band = (int)Math.Floor(Math.Log(frequency / LayerBandBase) / Math.Log(LayerBandRatio));

                if (band >= LayerBandCount)
                {
                    band = -1;
                }
            }

            map[i] = band;
        }

        return map;
    }

    private readonly string _songName;

    private int _frame;

    public float Progress { get; private set; }
    public bool Finished { get; private set; }
    public SongAnalysis? Result { get; private set; }

    /// <summary>Band edges in Hz, converted to FFT bins by the analyzer.</summary>
    private static readonly (float Low, float High) KickBand = (32f, 125f);
    private static readonly (float Low, float High) SnareBand = (160f, 460f);
    private static readonly (float Low, float High) HatBand = (6000f, 10500f);

    public SongAnalyzer(DecodedSong song)
    {
        _songName = song.Name;
        _samples = song.Samples;
        _sampleCount = song.Samples.Length;

        _window = new float[FftSize];
        for (int i = 0; i < FftSize; i++)
        {
            _window[i] = (float)(0.5 - 0.5 * Math.Cos(2.0 * Math.PI * i / (FftSize - 1)));
        }
    }

    public int FrameCount => Math.Max(1, (_sampleCount - FftSize) / Hop + 1);

    /// <summary>Processes a slice of frames. Returns false once everything is done.</summary>
    public bool Step()
    {
        if (Finished)
        {
            return false;
        }

        int total = FrameCount;
        int end = Math.Min(total, _frame + FramesPerStep);

        for (; _frame < end; _frame++)
        {
            AnalyseFrame(_frame);
        }

        Progress = _frame / (float)total;

        if (_frame >= total)
        {
            Finished = true;
            Progress = 1f;
            Result = PostProcess();
            return false;
        }

        return true;
    }

    private void AnalyseFrame(int index)
    {
        int offset = index * Hop;
        double sumSquares = 0.0;
        int windowEnd = Math.Min(FftSize, Math.Max(0, _sampleCount - offset));

        for (int i = 0; i < FftSize; i++)
        {
            int s = offset + i;
            float sample = s < _sampleCount ? _samples[s] : 0f;
            _re[i] = sample * _window[i];
            _im[i] = 0f;

            if (i < windowEnd)
            {
                sumSquares += sample * sample;
            }
        }

        _fft.Forward(_re, _im);

        double binHz = SampleRate / (double)FftSize;
        int half = FftSize / 2;

        float flux = 0f;
        float kick = 0f;
        float snare = 0f;
        float hat = 0f;
        double weightedFreq = 0.0;
        double totalMagnitude = 0.0;

        // Strongest spectral peak in the melodic range, for the chart's pitch contour.
        float peakMagnitude = 0f;
        int peakBin = -1;

        Span<double> bandSum = stackalloc double[BandRanges.Length];
        Span<double> layerSum = stackalloc double[LayerBandCount];

        int kickLo = Math.Max(1, (int)(KickBand.Low / binHz));
        int kickHi = Math.Max(kickLo + 1, (int)(KickBand.High / binHz));
        int snareLo = Math.Max(1, (int)(SnareBand.Low / binHz));
        int snareHi = Math.Max(snareLo + 1, (int)(SnareBand.High / binHz));
        int hatLo = Math.Max(1, (int)(HatBand.Low / binHz));
        int hatHi = Math.Min(half - 1, (int)(HatBand.High / binHz));

        for (int i = 1; i < half; i++)
        {
            float magnitude = (float)Math.Sqrt(_re[i] * _re[i] + _im[i] * _im[i]);
            _magnitude[i] = magnitude;

            float delta = magnitude - _previous[i];
            if (delta > 0f)
            {
                flux += delta;

                if (i >= kickLo && i <= kickHi)
                {
                    kick += delta;
                }
                else if (i >= snareLo && i <= snareHi)
                {
                    snare += delta;
                }
                else if (i >= hatLo && i <= hatHi)
                {
                    hat += delta;
                }
            }

            float frequency = (float)(i * binHz);
            weightedFreq += frequency * magnitude;
            totalMagnitude += magnitude;

            if (frequency >= 70f && frequency <= 1200f && magnitude > peakMagnitude)
            {
                peakMagnitude = magnitude;
                peakBin = i;
            }

            for (int b = 0; b < BandRanges.Length; b++)
            {
                if (frequency >= BandRanges[b].Low && frequency < BandRanges[b].High)
                {
                    bandSum[b] += magnitude;
                    break;
                }
            }

            int layer = BinLayer[i];

            if (layer >= 0)
            {
                layerSum[layer] += magnitude;
            }

            // Chroma from the musically useful range only.
            if (frequency >= 55f && frequency <= 2000f && magnitude > 0f)
            {
                double note = 69.0 + 12.0 * Math.Log2(frequency / 440.0);
                int pc = ((int)Math.Round(note) % 12 + 12) % 12;
                _chroma[pc] += magnitude;
            }
        }

        Array.Copy(_magnitude, _previous, half);

        _flux.Add(flux);
        _kickFlux.Add(kick);
        _snareFlux.Add(snare);
        _hatFlux.Add(hat);

        for (int b = 0; b < BandRanges.Length; b++)
        {
            // Log-compressed so quiet bands are still comparable to loud ones.
            _bands[b].Add((float)Math.Log10(1.0 + bandSum[b]));
        }

        for (int b = 0; b < LayerBandCount; b++)
        {
            _layerBands[b].Add((float)Math.Log10(1.0 + layerSum[b]));
        }

        _rms.Add((float)Math.Sqrt(sumSquares / Math.Max(1, windowEnd)));
        _centroid.Add(totalMagnitude > 1e-9 ? (float)(weightedFreq / totalMagnitude) : 0f);

        float midi = 0f;

        if (peakBin > 0 && peakMagnitude > 1e-4f)
        {
            double peakHz = peakBin * binHz;
            midi = (float)(69.0 + 12.0 * Math.Log2(peakHz / 440.0));
        }

        _frameMidi.Add(midi);
    }

    // -------------------------------------------------------------------------
    // Post-processing
    // -------------------------------------------------------------------------

    private SongAnalysis PostProcess()
    {
        int frameRate = SampleRate / Hop;
        float duration = _sampleCount / (float)SampleRate;

        float[] rms = Normalise(_rms);

        float[][] bands = new float[BandRanges.Length][];
        for (int b = 0; b < BandRanges.Length; b++)
        {
            bands[b] = Normalise(_bands[b]);
        }
        float[] centroid = _centroid.ToArray();
        float[] flux = _flux.ToArray();

        // --- onset envelope: flux minus its local average --------------------
        float[] envelope = new float[flux.Length];
        int window = Math.Max(3, frameRate / 12); // ~85 ms of context on each side

        for (int i = 0; i < flux.Length; i++)
        {
            float mean = 0f;
            int count = 0;

            for (int k = Math.Max(0, i - window); k <= Math.Min(flux.Length - 1, i + window); k++)
            {
                mean += flux[k];
                count++;
            }

            mean /= Math.Max(1, count);
            envelope[i] = Math.Max(0f, flux[i] - mean * 1.15f);
        }

        envelope = Normalise(envelope);

        // --- onsets ---------------------------------------------------------
        float[] kickEnv = Normalise(_kickFlux);
        float[] snareEnv = Normalise(_snareFlux);
        float[] hatEnv = Normalise(_hatFlux);

        int minGap = Math.Max(2, frameRate / 25);

        // Adaptive threshold: a sliding median plus a margin. A fixed cut misses
        // quiet hits in busy passages and fires on noise in quiet ones.
        int medianRadius = Math.Max(4, frameRate * 7 / 20);
        var threshold = new float[envelope.Length];
        var scratch = new float[medianRadius * 2 + 1];

        for (int i = 0; i < envelope.Length; i++)
        {
            int lo = Math.Max(0, i - medianRadius);
            int hi = Math.Min(envelope.Length - 1, i + medianRadius);
            int n = 0;

            for (int k = lo; k <= hi; k++)
            {
                scratch[n++] = envelope[k];
            }

            Array.Sort(scratch, 0, n);
            threshold[i] = Math.Max(0.05f, scratch[n / 2] * 1.6f + 0.03f);
        }

        var peakFrames = new List<int>();
        var onsetFrames = new List<int>();
        var onsetStrength = new List<float>();

        for (int i = 2; i < envelope.Length - 2; i++)
        {
            float value = envelope[i];

            if (value < threshold[i])
            {
                continue;
            }

            if (value < envelope[i - 1] || value < envelope[i + 1])
            {
                continue;
            }

            if (peakFrames.Count > 0 && i - peakFrames[^1] < minGap)
            {
                // Keep the stronger of two close peaks.
                if (value > onsetStrength[^1])
                {
                    peakFrames[^1] = i;
                    onsetStrength[^1] = value;
                }

                continue;
            }

            peakFrames.Add(i);
            onsetStrength.Add(value);
        }

        // The flux peak sits a frame or two after the transient (the analysis window is
        // 46 ms). Walk back from the peak to where the attack actually starts, so the
        // event time is the hit, not its echo in the window.
        foreach (int peak in peakFrames)
        {
            int start = peak;
            float top = 0f;

            for (int k = Math.Max(1, peak - 5); k <= peak; k++)
            {
                top = Math.Max(top, flux[k]);
            }

            for (int k = peak; k >= Math.Max(1, peak - 5); k--)
            {
                if (flux[k] < top * 0.35f)
                {
                    break;
                }

                start = k;
            }

            onsetFrames.Add(start);
        }


        // --- classify each onset by which band *jumped*, relative to its own
        //     usual level. Comparing raw flux would always favour the hi-hat,
        //     which is broadband and fires constantly.
        float[] kickRel = RelativeRise(_kickFlux, frameRate);
        float[] snareRel = RelativeRise(_snareFlux, frameRate);
        float[] hatRel = RelativeRise(_hatFlux, frameRate);

        var kinds = new DrumKind[onsetFrames.Count];

        for (int i = 0; i < onsetFrames.Count; i++)
        {
            int f = peakFrames[i];
            float k = kickRel[f];
            float s = snareRel[f];
            float h = hatRel[f];

            DrumKind kind = DrumKind.Other;

            if (k >= s && k >= h && k > 1.6f)
            {
                kind = DrumKind.Kick;
            }
            else if (s >= h && s > 1.6f)
            {
                kind = DrumKind.Snare;
            }
            else if (h > 1.6f)
            {
                kind = DrumKind.Hat;
            }

            kinds[i] = kind;
        }

        // --- tempo ----------------------------------------------------------
        (float bpm, float phase) = EstimateTempo(envelope, frameRate);

        float beatSeconds = 60f / Math.Max(1f, bpm);
        var beatTimes = new List<float>();

        for (float t = phase / frameRate; t < duration; t += beatSeconds)
        {
            beatTimes.Add(t);
        }

        // --- attach onsets to the beat grid ---------------------------------
        var events = new List<MusicEvent>(onsetFrames.Count + beatTimes.Count);

        for (int i = 0; i < onsetFrames.Count; i++)
        {
            float time = onsetFrames[i] / (float)frameRate;
            float midi = _frameMidi[Math.Clamp(onsetFrames[i], 0, _frameMidi.Count - 1)];
            events.Add(new MusicEvent(time, MathF.Sqrt(Math.Clamp(onsetStrength[i], 0f, 1f)),
                kinds[i], BeatInBarFor(time, beatTimes), midi));
        }

        // Add the beat grid itself so quiet bars still get a pulse.
        for (int i = 0; i < beatTimes.Count; i++)
        {
            float time = beatTimes[i];
            // Skip if an onset already sits on this beat.
            bool covered = events.Exists(e => Math.Abs(e.Time - time) < beatSeconds * 0.25f);

            if (covered)
            {
                continue;
            }

            float strength = envelope[Math.Clamp((int)(time * frameRate), 0, envelope.Length - 1)];
            float lowEnergy = kickRel[Math.Clamp((int)(time * frameRate), 0, kickRel.Length - 1)];

            events.Add(new MusicEvent(
                time,
                Math.Max(0.15f, Math.Min(1f, strength * 2f + lowEnergy * 0.5f)),
                lowEnergy > 0.3f ? DrumKind.Kick : DrumKind.Other,
                i % 4,
                _frameMidi[Math.Clamp((int)(time * frameRate), 0, _frameMidi.Count - 1)]));
        }

        events.Sort((a, b) => a.Time.CompareTo(b.Time));

        // --- per-bar intensity ----------------------------------------------
        // Loudness alone is flat on a mastered track, so intensity mixes loudness
        // with how busy the bar is (onset strength) and how bright it is.
        int bars = Math.Max(1, (beatTimes.Count + 3) / 4);
        float[] barIntensity = new float[bars];
        float[] barDensity = new float[bars];
        float[] barBright = new float[bars];

        for (int bar = 0; bar < bars; bar++)
        {
            float from = (beatTimes.Count > 0 ? beatTimes[0] : 0f) + bar * beatSeconds * 4f;
            float to = from + beatSeconds * 4f;

            int f0 = Math.Clamp((int)(from * frameRate), 0, rms.Length - 1);
            int f1 = Math.Clamp((int)(to * frameRate), 0, rms.Length - 1);

            float loudSum = 0f;
            float densitySum = 0f;
            float brightSum = 0f;
            int count = 0;

            for (int f = f0; f <= f1; f++)
            {
                loudSum += rms[f];
                densitySum += envelope[f];
                brightSum += centroid[f];
                count++;
            }

            int n = Math.Max(1, count);
            barIntensity[bar] = loudSum / n;
            barDensity[bar] = densitySum / n;
            barBright[bar] = brightSum / n;
        }

        ScaleToPercentile(barIntensity, 0.9f);
        ScaleToPercentile(barDensity, 0.9f);
        ScaleToPercentile(barBright, 0.9f);

        for (int bar = 0; bar < bars; bar++)
        {
            float blended = 0.55f * barIntensity[bar] + 0.35f * barDensity[bar] + 0.10f * barBright[bar];
            barIntensity[bar] = Math.Clamp(MathF.Pow(blended, 1.1f), 0.05f, 1f);
        }

        // --- sections + instrument entrances ---------------------------------
        (SongSection[] sections, InstrumentEntrance[] entrances) =
            BuildSections(bands, rms, centroid, envelope, beatTimes, beatSeconds, frameRate, duration);

        // --- genre ----------------------------------------------------------
        string genre = GuessGenre(bpm, rms, centroid, envelope, _chroma);

        // --- key ------------------------------------------------------------
        (string keyName, int pitchClass, bool _, float __) = EstimateKey(_chroma);

        int kicks = 0;
        int snares = 0;
        int hats = 0;

        foreach (DrumKind kind in kinds)
        {
            switch (kind)
            {
                case DrumKind.Kick: kicks++; break;
                case DrumKind.Snare: snares++; break;
                case DrumKind.Hat: hats++; break;
            }
        }

        return new SongAnalysis
        {
            SongName = _songName,
            FrameRate = frameRate,
            Duration = duration,
            Bpm = bpm,
            BeatsPerBar = 4,
            BeatTimes = beatTimes.ToArray(),
            Rms = rms,
            IntegratedLufs = ApparentLoudness.MeasureLufs(_samples, SampleRate),
            Peak = ApparentLoudness.Peak(_samples),
            Centroid = centroid,
            BarIntensity = barIntensity,
            Events = events.ToArray(),
            Chroma = (float[])_chroma.Clone(),
            KeyName = keyName,
            KickCount = kicks,
            SnareCount = snares,
            HatCount = hats,
            Sections = sections,
            Entrances = entrances,
            LayerChanges = FindLayerChanges(
                Array.ConvertAll(_layerBands, list => list.ToArray()), frameRate, duration),
            Genre = genre,
        };
    }

    private static int BeatInBarFor(float time, List<float> beats)
    {
        if (beats.Count == 0)
        {
            return -1;
        }

        int index = (int)Math.Round((time - beats[0]) / Math.Max(1e-4f, beats.Count > 1 ? beats[1] - beats[0] : 0.5f));
        return index >= 0 ? index % 4 : -1;
    }

    /// <summary>
    /// Tempo estimation: autocorrelate the onset envelope, then use a comb filter
    /// to decide between the estimate and its half / double, and to find the phase
    /// (offset of the first beat).
    /// </summary>
    private static (float Bpm, float PhaseFrames) EstimateTempo(float[] envelope, int frameRate)
    {
        // Remove the DC component so silence does not dominate the correlation.
        float mean = 0f;
        for (int i = 0; i < envelope.Length; i++)
        {
            mean += envelope[i];
        }

        mean /= Math.Max(1, envelope.Length);

        float[] centred = new float[envelope.Length];
        for (int i = 0; i < envelope.Length; i++)
        {
            centred[i] = envelope[i] - mean;
        }

        int minLag = Math.Max(4, (int)(frameRate * 60.0 / 200.0)); // 200 BPM
        int maxLag = (int)(frameRate * 60.0 / 70.0);              // 70 BPM
        maxLag = Math.Min(maxLag, centred.Length / 2);

        int bestLag = minLag;
        double bestScore = double.MinValue;

        for (int lag = minLag; lag <= maxLag; lag++)
        {
            double sum = 0.0;

            for (int i = 0; i + lag < centred.Length; i++)
            {
                sum += centred[i] * centred[i + lag];
            }

            // Bias compensation: longer lags have fewer terms.
            double score = sum / Math.Max(1, centred.Length - lag);

            // Mild preference for the 80-170 BPM range.
            double bpm = 60.0 * frameRate / lag;
            double preference = Math.Exp(-Math.Pow(Math.Log2(bpm / 118.0) / 0.55, 2.0));
            score *= 0.55 + 0.45 * preference;

            if (score > bestScore)
            {
                bestScore = score;
                bestLag = lag;
            }
        }

        // Comb-check the estimate against half and double tempo.
        var candidates = new List<int> { bestLag };

        if (bestLag / 2 >= minLag)
        {
            candidates.Add(bestLag / 2);
        }

        if (bestLag * 2 <= maxLag)
        {
            candidates.Add(bestLag * 2);
        }

        int chosen = bestLag;
        double chosenScore = double.MinValue;
        float chosenPhase = 0f;

        foreach (int period in candidates)
        {
            (double score, float phase) = CombScore(envelope, period);
            double bpm = 60.0 * frameRate / period;

            if (bpm < 62.0 || bpm > 205.0)
            {
                continue;
            }

            if (score > chosenScore)
            {
                chosenScore = score;
                chosen = period;
                chosenPhase = phase;
            }
        }

        float finalBpm = 60f * frameRate / Math.Max(1, chosen);
        return (Math.Clamp(finalBpm, 40f, 220f), chosenPhase);
    }

    /// <summary>Best phase for a beat period, scored by how much onset energy lands on the grid.</summary>
    private static (double Score, float Phase) CombScore(float[] envelope, int period)
    {
        double best = double.MinValue;
        float bestPhase = 0f;

        for (int phase = 0; phase < period; phase++)
        {
            double sum = 0.0;
            int beats = 0;

            for (int pos = phase; pos < envelope.Length; pos += period)
            {
                // Take the local maximum within a small tolerance window.
                double local = 0.0;
                for (int k = -2; k <= 2; k++)
                {
                    int p = pos + k;
                    if ((uint)p < (uint)envelope.Length && envelope[p] > local)
                    {
                        local = envelope[p];
                    }
                }

                sum += local;
                beats++;
            }

            if (beats == 0)
            {
                continue;
            }

            double score = sum / beats;

            if (score > best)
            {
                best = score;
                bestPhase = phase;
            }
        }

        return (best, bestPhase);
    }

    /// <summary>
    /// Splits the track into sections and finds instrument entrances.
    ///
    /// <para>Bars are described by a small feature vector (five band energies,
    /// loudness, brightness, onset density). Novelty is the distance between
    /// consecutive bars; section boundaries are the novelty peaks that are at least
    /// four bars apart. Each section is then labelled with a "mood" from its mean
    /// features, which the chart generator maps to a pattern family.</para>
    /// </summary>
    private static (SongSection[] Sections, InstrumentEntrance[] Entrances) BuildSections(
        float[][] bands, float[] rms, float[] centroid, float[] envelope,
        List<float> beatTimes, float beatSeconds, int frameRate, float duration)
    {
        if (beatTimes.Count < 8)
        {
            var only = new SongSection
            {
                Start = 0f,
                End = duration,
                Mood = "pulse",
                Energy = 0.5f,
                Index = 0,
            };

            return (new[] { only }, Array.Empty<InstrumentEntrance>());
        }

        float barSeconds = Math.Max(0.05f, beatSeconds * 4f);
        int bars = Math.Max(1, (int)Math.Ceiling((duration - beatTimes[0]) / barSeconds));
        int features = 8;
        var bar = new float[bars, features];

        for (int b = 0; b < bars; b++)
        {
            float from = beatTimes[0] + b * barSeconds;
            int f0 = Math.Clamp((int)(from * frameRate), 0, rms.Length - 1);
            int f1 = Math.Clamp((int)((from + barSeconds) * frameRate), 0, rms.Length - 1);

            float loud = 0f, bright = 0f, density = 0f;
            var bandMean = new float[bandNames.Length];
            int count = 0;

            for (int f = f0; f <= f1; f++)
            {
                loud += rms[f];
                bright += centroid[f];
                density += envelope[f];

                for (int i = 0; i < bandNames.Length; i++)
                {
                    bandMean[i] += bands[i][f];
                }

                count++;
            }

            int n = Math.Max(1, count);
            bar[b, 0] = bandMean[0] / n;
            bar[b, 1] = bandMean[1] / n;
            bar[b, 2] = bandMean[2] / n;
            bar[b, 3] = bandMean[3] / n;
            bar[b, 4] = bandMean[4] / n;
            bar[b, 5] = loud / n;
            bar[b, 6] = Math.Clamp(bright / n / 3000f, 0f, 1f);
            bar[b, 7] = Math.Clamp(density / n * 2.2f, 0f, 1f);
        }

        // Standardise every feature so loudness and spectrum contribute equally to
        // novelty (otherwise one big feature dominates and sections are missed).
        var featureMean = new float[features];
        var featureStd = new float[features];

        for (int i = 0; i < features; i++)
        {
            float sum = 0f;

            for (int b = 0; b < bars; b++)
            {
                sum += bar[b, i];
            }

            featureMean[i] = sum / Math.Max(1, bars);
        }

        for (int i = 0; i < features; i++)
        {
            float sum = 0f;

            for (int b = 0; b < bars; b++)
            {
                float d = bar[b, i] - featureMean[i];
                sum += d * d;
            }

            featureStd[i] = MathF.Max(0.02f, MathF.Sqrt(sum / Math.Max(1, bars)));
        }

        // Novelty: how far this bar is from the previous one, in standard deviations.
        var novelty = new float[bars];
        for (int b = 1; b < bars; b++)
        {
            float sum = 0f;

            for (int i = 0; i < features; i++)
            {
                sum += Math.Abs(bar[b, i] - bar[b - 1, i]) / featureStd[i];
            }

            novelty[b] = sum / features;
        }

        // Smooth novelty over three bars so single odd bars do not split sections.
        var smoothNovelty = new float[bars];
        for (int b = 0; b < bars; b++)
        {
            float sum = 0f;
            int n = 0;

            for (int k = -1; k <= 1; k++)
            {
                int i = b + k;
                if (i >= 0 && i < bars)
                {
                    sum += novelty[i];
                    n++;
                }
            }

            smoothNovelty[b] = sum / Math.Max(1, n);
        }

        // Choose boundaries from the strongest novelty peaks rather than a fixed
        // threshold: that keeps the section count sane whether the track is a
        // repetitive loop or a busy production. Roughly one section per 18 s.
        int target = Math.Clamp((int)Math.Round(duration / 18f), 3, 12);
        var candidates = new List<int>();

        for (int b = 2; b < bars - 1; b++)
        {
            if (smoothNovelty[b] < smoothNovelty[b - 1] || smoothNovelty[b] < smoothNovelty[b + 1])
            {
                continue;
            }

            candidates.Add(b);
        }

        candidates.Sort((a, b) => smoothNovelty[b].CompareTo(smoothNovelty[a]));

        var picked = new List<int>();

        foreach (int candidate in candidates)
        {
            bool tooClose = false;

            foreach (int existing in picked)
            {
                if (Math.Abs(existing - candidate) < 4)
                {
                    tooClose = true;
                    break;
                }
            }

            if (tooClose)
            {
                continue;
            }

            picked.Add(candidate);

            if (picked.Count >= target - 1)
            {
                break;
            }
        }

        picked.Sort();
        var boundaries = new List<int> { 0 };
        boundaries.AddRange(picked);

        // Average every section's profile first, then label them by how they rank
        // against each other. Ranking (rather than fixed thresholds) guarantees a
        // section's character is expressed *relative to the rest of the track*.
        int sectionCount = boundaries.Count;
        var profiles = new float[sectionCount, 8];
        var starts = new float[sectionCount];
        var ends = new float[sectionCount];

        for (int i = 0; i < sectionCount; i++)
        {
            int startBar = boundaries[i];
            int endBar = i + 1 < sectionCount ? boundaries[i + 1] : bars;

            starts[i] = beatTimes[0] + startBar * barSeconds;
            ends[i] = Math.Min(duration, beatTimes[0] + endBar * barSeconds);
        }

        // The first section starts where the music actually starts, not at 0: the
        // spectrogram shows silence until the first instrument, and a section marker
        // sitting in that silence is a lie.
        int firstLoud = 0;

        for (int i = 0; i < rms.Length; i++)
        {
            if (rms[i] >= 0.10f)
            {
                firstLoud = i;
                break;
            }
        }

        starts[0] = Math.Min(firstLoud / (float)frameRate,
            Math.Max(0f, ends[0] - 0.5f));

        // Interior boundaries: find the steepest sustained level change near the
        // novelty peak. A bar line is quantised to ~2 s; the music changes on a
        // specific beat, which is what the spectrogram shows.
        int halfWindow = Math.Max(4, frameRate / 2);
        int searchRadius = (int)(0.9f * frameRate);

        for (int i = 1; i < sectionCount; i++)
        {
            int centre = (int)(starts[i] * frameRate);
            float bestScore = 0f;
            float bestTime = starts[i];

            for (int f = Math.Max(halfWindow, centre - searchRadius);
                 f <= Math.Min(rms.Length - halfWindow - 1, centre + searchRadius); f++)
            {
                float before = 0f;
                float after = 0f;

                for (int k = 1; k <= halfWindow; k++)
                {
                    before += rms[f - k];
                    after += rms[f + k];
                }

                float score = MathF.Abs(after - before) / halfWindow;

                if (score > bestScore)
                {
                    bestScore = score;
                    bestTime = f / (float)frameRate;
                }
            }

            if (bestScore > 0.04f && bestTime > starts[i - 1] + 1f && bestTime < ends[i] - 1f)
            {
                starts[i] = bestTime;
                ends[i - 1] = bestTime;
            }
        }

        for (int i = 0; i < sectionCount; i++)
        {
            int startBar = boundaries[i];
            int endBar = i + 1 < sectionCount ? boundaries[i + 1] : bars;

            int n = 0;

            for (int b = startBar; b < endBar && b < bars; b++)
            {
                for (int f = 0; f < 8; f++)
                {
                    profiles[i, f] += bar[b, f];
                }

                n++;
            }

            n = Math.Max(1, n);

            for (int f = 0; f < 8; f++)
            {
                profiles[i, f] /= n;
            }
        }

        // Rank of each section within the track for a given feature (0..1).
        float Rank(int section, int feature)
        {
            float value = profiles[section, feature];
            int below = 0;

            for (int other = 0; other < sectionCount; other++)
            {
                if (profiles[other, feature] < value)
                {
                    below++;
                }
            }

            return sectionCount <= 1 ? 0.5f : below / (float)(sectionCount - 1);
        }

        var sections = new List<SongSection>(sectionCount);
        string previous = string.Empty;

        for (int i = 0; i < sectionCount; i++)
        {
            float bass = profiles[i, 0];
            float mid = profiles[i, 2];
            float high = profiles[i, 3];
            float air = profiles[i, 4];
            float loud = profiles[i, 5];
            float bright = profiles[i, 6];
            float density = profiles[i, 7];

            float rankDensity = Rank(i, 7);
            float rankBass = Rank(i, 0);
            float rankMid = Rank(i, 2);
            float rankHigh = Rank(i, 3) + Rank(i, 4);
            float rankBright = Rank(i, 6);
            float rankLoud = Rank(i, 5);

            var scores = new (string Mood, float Score)[]
            {
                ("needle", 0.9f * rankDensity + 0.5f * rankHigh + 0.3f * rankBright),
                ("wall", 1.0f * rankBass + 0.6f * rankLoud - 0.3f * rankDensity),
                ("spiral", 1.0f * (1f - rankDensity) + 0.6f * rankMid),
                ("weave", 0.8f * rankBright + 0.5f * rankHigh + 0.3f * rankDensity),
                ("pulse", 0.55f),
            };

            Array.Sort(scores, (a, b) => b.Score.CompareTo(a.Score));

            string mood = scores[0].Score >= 0.45f ? scores[0].Mood : scores[1].Mood;

            // Never repeat the previous section's family: consecutive sections should
            // look different, which is the whole point of segmenting.
            if (mood == previous && scores.Length > 1)
            {
                mood = scores[0].Mood == previous ? scores[1].Mood : scores[0].Mood;
            }

            previous = mood;

            sections.Add(new SongSection
            {
                Start = starts[i],
                End = ends[i],
                Index = i,
                Energy = Math.Clamp(loud, 0f, 1f),
                Mood = mood,
            });

            _ = bass;
            _ = high;
            _ = air;
            _ = bright;
            _ = density;
            _ = mid;
        }

        return (sections.ToArray(), FindEntrances(bands, frameRate, duration));
    }

    /// <summary>
    /// Finds sustained step changes in the narrow bands: a new instrument or layer
    /// entering the mix. This is the complement of <see cref="FindEntrances"/>, which
    /// looks for a band *returning after being quiet*; a layer that starts on top of
    /// an already busy band (a piano over a guitar bed, say) never goes quiet, but it
    /// does raise several adjacent quarter-octave bands and keep them raised.
    /// </summary>
    private static LayerChange[] FindLayerChanges(float[][] bands, int frameRate, float duration)
    {
        const int baseBlocks = 8;      // 2 s of context
        const int holdFrom = 3;        // stays up from 0.75 s later...
        const int holdCount = 9;       // ...for 3 s
        const float riseMin = 0.30f;   // log10 units, about 2x the energy
        const float stayMin = 0.22f;
        const int runLength = 3;       // adjacent quarter-octave bands
        const float cooldown = 2.5f;

        int frameRateQuarter = Math.Max(4, frameRate / 4);
        float blockSeconds = frameRateQuarter / (float)frameRate;
        int blocks = Math.Max(1, (int)(duration / blockSeconds));
        var block = new float[blocks, LayerBandCount];

        for (int b = 0; b < blocks; b++)
        {
            int from = b * frameRateQuarter;
            int to = Math.Min(bands[0].Length, from + frameRateQuarter);
            int n = Math.Max(1, to - from);

            for (int f = 0; f < LayerBandCount; f++)
            {
                float sum = 0f;

                for (int i = from; i < to; i++)
                {
                    sum += bands[f][i];
                }

                block[b, f] = sum / n;
            }
        }

        var found = new List<LayerChange>();
        float last = -99f;

        for (int b = baseBlocks + 1; b < blocks - (holdFrom + holdCount); b++)
        {
            float time = b * blockSeconds;

            if (time < 2.5f || time - last < cooldown)
            {
                continue;
            }

            float bestScore = 0f;
            int bestBand = -1;

            for (int f = 0; f + runLength - 1 < LayerBandCount; f++)
            {
                float centre = LayerBandCentres[f + runLength / 2];

                if (centre < 50f || centre > 4000f)
                {
                    continue;
                }

                float score = 0f;
                bool rising = true;

                for (int k = 0; k < runLength && rising; k++)
                {
                    int band = f + k;
                    float baseline = 0f;

                    for (int j = 1; j <= baseBlocks; j++)
                    {
                        baseline += block[b - j, band];
                    }

                    baseline /= baseBlocks;

                    float held = 0f;

                    for (int j = 0; j < holdCount; j++)
                    {
                        held += block[b + holdFrom + j, band];
                    }

                    held /= holdCount;

                    float rise = block[b, band] - baseline;
                    float stay = held - baseline;

                    if (rise < riseMin || stay < stayMin)
                    {
                        rising = false;
                    }
                    else
                    {
                        score += rise;
                    }
                }

                if (rising && score > bestScore)
                {
                    bestScore = score;
                    bestBand = f + runLength / 2;
                }
            }

            if (bestBand >= 0)
            {
                found.Add(new LayerChange(time, LayerBandCentres[bestBand], bestScore));
                last = time;
            }
        }

        return found.ToArray();
    }

    private static readonly string[] bandNames = { "bass", "low", "mid", "high", "air" };

    /// <summary>
    /// A coarse genre guess. Deliberately simple: tempo, loudness, brightness and
    /// how busy the spectrum is separate the broad buckets well enough to flavour
    /// the chart, and it costs nothing compared with a network lookup.
    /// </summary>
    private static string GuessGenre(float bpm, float[] rms, float[] centroid, float[] envelope, float[] chroma)
    {
        double loud = 0.0, bright = 0.0, density = 0.0;

        for (int i = 0; i < rms.Length; i++)
        {
            loud += rms[i];
            bright += centroid[i];
            density += envelope[i];
        }

        int n = Math.Max(1, rms.Length);
        loud /= n;
        bright /= n;
        density /= n;

        double lowEnd = 0.0;

        for (int i = 0; i < 12; i++)
        {
            lowEnd += chroma[i];
        }

        _ = lowEnd;

        if (bpm < 82.0 && density < 0.09)
        {
            return "ambient";
        }

        if (bpm > 148.0 && density > 0.16 && bright > 900.0)
        {
            return "drum & bass";
        }

        if (bpm > 132.0 && loud > 0.16 && density > 0.10)
        {
            return "metal";
        }

        if (density > 0.14 && bright > 1100.0)
        {
            return "electronic";
        }

        if (bpm >= 88.0 && bpm <= 136.0 && bright < 1200.0)
        {
            return "pop";
        }

        return "rock";
    }

    /// <summary>
    /// Finds moments where a band comes back after being quiet, which usually means a
    /// new instrument or layer entering.
    /// </summary>
    private static InstrumentEntrance[] FindEntrances(float[][] bands, int frameRate, float duration)
    {
        var found = new List<InstrumentEntrance>();
        int quietFrames = Math.Max(4, frameRate * 3 / 2);
        float cooldown = 6f;

        for (int b = 0; b < bands.Length; b++)
        {
            float[] curve = Smooth(bands[b], Math.Max(1, frameRate / 8));
            float low = Percentile(curve, 0.25f);
            float high = Percentile(curve, 0.7f);

            if (high - low < 0.05f)
            {
                continue;
            }

            float lastEvent = -999f;

            for (int i = quietFrames; i < curve.Length; i++)
            {
                float time = i / (float)frameRate;

                if (time - lastEvent < cooldown)
                {
                    continue;
                }

                if (curve[i] < high)
                {
                    continue;
                }

                // It must have been genuinely quiet recently, otherwise this is just
                // normal fluctuation in an always-present band.
                float before = 0f;
                for (int k = i - quietFrames; k < i - quietFrames / 3; k++)
                {
                    before += curve[k];
                }

                before /= Math.Max(1, quietFrames - quietFrames / 3);

                if (before > low * 1.05f)
                {
                    continue;
                }

                found.Add(new InstrumentEntrance(time, b));
                lastEvent = time;
            }
        }

        found.Sort((a, b) => a.Time.CompareTo(b.Time));
        return found.ToArray();
    }

    private static float[] Smooth(float[] values, int radius)
    {
        var result = new float[values.Length];

        for (int i = 0; i < values.Length; i++)
        {
            float sum = 0f;
            int n = 0;

            for (int k = i - radius; k <= i + radius; k++)
            {
                if (k >= 0 && k < values.Length)
                {
                    sum += values[k];
                    n++;
                }
            }

            result[i] = sum / Math.Max(1, n);
        }

        return result;
    }

    private static float Percentile(float[] values, float fraction)
    {
        if (values.Length == 0)
        {
            return 0f;
        }

        float[] sorted = (float[])values.Clone();
        Array.Sort(sorted);
        int index = Math.Clamp((int)(sorted.Length * fraction), 0, sorted.Length - 1);
        return sorted[index];
    }

    /// <summary>
    /// Per-frame "how much louder than usual is this band" ratio, using a moving
    /// mean over roughly ±0.2 s as the baseline. A band that is always active
    /// (hi-hats on every 8th) therefore reports a small ratio, while a rare hit
    /// (a snare) reports a large one.
    /// </summary>
    private static float[] RelativeRise(List<float> bandFlux, int frameRate)
    {
        int count = bandFlux.Count;
        var rise = new float[count];
        int window = Math.Max(4, frameRate / 5);

        // Prefix sums make the moving mean O(1) per frame.
        var prefix = new double[count + 1];

        for (int i = 0; i < count; i++)
        {
            prefix[i + 1] = prefix[i] + bandFlux[i];
        }

        for (int i = 0; i < count; i++)
        {
            int lo = Math.Max(0, i - window);
            int hi = Math.Min(count, i + window + 1);
            double mean = (prefix[hi] - prefix[lo]) / Math.Max(1, hi - lo);

            if (mean <= 1e-7)
            {
                rise[i] = bandFlux[i] > 1e-6f ? 4f : 0f;
                continue;
            }

            rise[i] = (float)Math.Min(8.0, bandFlux[i] / mean);
        }

        return rise;
    }

    /// <summary>Krumhansl-Schmuckler key estimation from the average chroma.</summary>
    private static (string Name, int PitchClass, bool Minor, float Score) EstimateKey(float[] chroma)
    {
        double[] major = { 6.35, 2.23, 3.48, 2.33, 4.38, 4.09, 2.52, 5.19, 2.39, 3.66, 2.29, 2.88 };
        double[] minor = { 6.33, 2.68, 3.52, 5.38, 2.60, 3.53, 2.54, 4.75, 3.98, 2.69, 3.34, 3.17 };

        string[] names = { "C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B" };

        double sum = 0.0;
        for (int i = 0; i < 12; i++)
        {
            sum += chroma[i];
        }

        if (sum <= 1e-9)
        {
            return ("unknown", 0, false, 0f);
        }

        double best = double.MinValue;
        int bestRoot = 0;
        bool bestMinor = false;

        for (int root = 0; root < 12; root++)
        {
            foreach (bool isMinor in new[] { false, true })
            {
                double[] profile = isMinor ? minor : major;
                double score = 0.0;

                for (int i = 0; i < 12; i++)
                {
                    score += chroma[(i + root) % 12] / sum * profile[i];
                }

                if (score > best)
                {
                    best = score;
                    bestRoot = root;
                    bestMinor = isMinor;
                }
            }
        }

        return (names[bestRoot] + (bestMinor ? " minor" : " major"), bestRoot, bestMinor, (float)best);
    }

    private static float[] Normalise(List<float> values) => Normalise(values.ToArray());

    private static float[] Normalise(float[] values)
    {
        float[] result = (float[])values.Clone();
        float max = 0f;

        for (int i = 0; i < result.Length; i++)
        {
            max = Math.Max(max, result[i]);
        }

        if (max > 1e-9f)
        {
            float scale = 1f / max;
            for (int i = 0; i < result.Length; i++)
            {
                result[i] *= scale;
            }
        }

        return result;
    }

    /// <summary>Scales a curve so the given percentile maps to 1 (robust to outliers).</summary>
    private static void ScaleToPercentile(float[] values, float percentile)
    {
        if (values.Length == 0)
        {
            return;
        }

        float[] sorted = (float[])values.Clone();
        Array.Sort(sorted);

        int index = Math.Clamp((int)(sorted.Length * percentile), 0, sorted.Length - 1);
        float reference = sorted[index];

        if (reference <= 1e-6f)
        {
            return;
        }

        for (int i = 0; i < values.Length; i++)
        {
            values[i] = Math.Clamp(values[i] / reference, 0f, 1f);
        }
    }

    private static void NormaliseInPlace(float[] values, float floor)
    {
        float max = 0f;
        for (int i = 0; i < values.Length; i++)
        {
            max = Math.Max(max, values[i]);
        }

        if (max <= 1e-9f)
        {
            return;
        }

        for (int i = 0; i < values.Length; i++)
        {
            values[i] = Math.Clamp(values[i] / max, floor, 1f);
        }
    }
}
