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
        float[] rawKickFlux = _kickFlux.ToArray();
        float[] rawSnareFlux = _snareFlux.ToArray();
        float[] rawHatFlux = _hatFlux.ToArray();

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

        float[] rawEnvelope = (float[])envelope.Clone();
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
            BuildSections(bands, rms, _rms.ToArray(), centroid, envelope, rawEnvelope,
                flux, rawKickFlux, rawSnareFlux, rawHatFlux,
                beatTimes, beatSeconds, frameRate, duration);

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
    /// <summary>
    /// Finds musical sections by change-point segmentation instead of a fixed
    /// section count. Bars are described by eight core features (loudness, onset
    /// density, kick/snare activity, bass/low/mid/high band energy) plus three
    /// lightly weighted texture features (brightness, air band, hi-hat activity).
    /// A penalised piecewise-linear fit finds sustained changes; gradual builds
    /// fit a line and are not split, and weak trend kinks are pruned. Boundaries
    /// are then refined on the frame-level signal so a change in the middle of a
    /// bar snaps to the onset where it actually happens.
    /// </summary>
    private static (SongSection[] Sections, InstrumentEntrance[] Entrances) BuildSections(
        float[][] bands, float[] rmsNorm, float[] rawRms, float[] centroid,
        float[] envelopeNorm, float[] rawEnvelope,
        float[] totalFlux, float[] kickFlux, float[] snareFlux, float[] hatFlux,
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
        int frames = Math.Max(1, Math.Min(rawRms.Length, rawEnvelope.Length));
        frames = Math.Min(frames, Math.Min(centroid.Length, kickFlux.Length));
        frames = Math.Min(frames, Math.Min(snareFlux.Length, hatFlux.Length));
        frames = Math.Min(frames, bands[0].Length);
        frames = Math.Min(frames, (int)(duration * frameRate) + 256);
        int bars = Math.Max(1, (int)Math.Ceiling((duration - beatTimes[0]) / barSeconds));

        float[] barRmsNorm = new float[bars];
        float[] barRawRms = new float[bars];
        float[] barEnvNorm = new float[bars];
        float[] barRawEnv = new float[bars];
        float[] barKick = new float[bars];
        float[] barSnare = new float[bars];
        float[] barHat = new float[bars];
        float[] barCentroid = new float[bars];
        float[,] barBands = new float[bars, 5];

        for (int b = 0; b < bars; b++)
        {
            float from = beatTimes[0] + b * barSeconds;
            int f0 = Math.Clamp((int)(from * frameRate), 0, frames - 1);
            int f1 = Math.Clamp((int)((from + barSeconds + 0.001f) * frameRate), f0 + 1, frames);
            int n = Math.Max(1, f1 - f0);

            float rmsSum = 0f, rawRmsSum = 0f, envSum = 0f, rawEnvSum = 0f;
            float kickSum = 0f, snareSum = 0f, hatSum = 0f, centSum = 0f;
            var bandSum = new float[5];

            for (int f = f0; f < f1; f++)
            {
                rmsSum += rmsNorm[f];
                rawRmsSum += rawRms[f];
                envSum += envelopeNorm[f];
                rawEnvSum += rawEnvelope[f];
                kickSum += kickFlux[f];
                snareSum += snareFlux[f];
                hatSum += hatFlux[f];
                centSum += centroid[f];

                for (int i = 0; i < 5; i++)
                {
                    bandSum[i] += bands[i][f];
                }
            }

            barRmsNorm[b] = rmsSum / n;
            barRawRms[b] = rawRmsSum / n;
            barEnvNorm[b] = envSum / n;
            barRawEnv[b] = rawEnvSum / n;
            barKick[b] = kickSum / n;
            barSnare[b] = snareSum / n;
            barHat[b] = hatSum / n;
            barCentroid[b] = centSum / n;

            for (int i = 0; i < 5; i++)
            {
                barBands[b, i] = bandSum[i] / n;
            }
        }

        // Trailing silence is not a musical section. Trim it so the silent tail
        // neither creates a section nor distorts the feature standardisation.
        float[] rmsSorted = (float[])barRawRms.Clone();
        Array.Sort(rmsSorted);
        float rmsHigh = rmsSorted[Math.Clamp((int)(bars * 0.95f), 0, bars - 1)];
        float silenceFloor = Math.Max(0.006f, rmsHigh * 0.10f);
        int musicBars = bars;

        while (musicBars > 1 && barRawRms[musicBars - 1] < silenceFloor)
        {
            musicBars--;
        }

        bars = musicBars;

        if (Environment.GetEnvironmentVariable("SOB_ANALYSEBARS") == "1")
        {
            for (int b = 0; b < bars; b++)
            {
                Console.WriteLine($"ANALYSEBAR {b} t={beatTimes[0] + b * barSeconds:0.000} " +
                                  $"rms={barRawRms[b]:0.0000} env={barRawEnv[b]:0.000} " +
                                  $"kick={barKick[b]:0.000} snare={barSnare[b]:0.000} hat={barHat[b]:0.000} " +
                                  $"cent={barCentroid[b]:0.0} f0={barBands[b, 0]:0.000} f1={barBands[b, 1]:0.000} " +
                                  $"f2={barBands[b, 2]:0.000} f3={barBands[b, 3]:0.000} f4={barBands[b, 4]:0.000}");
            }
        }

        // Build the bar feature matrix used for segmentation. Core features
        // describe intensity, rhythmic activity and register; texture features
        // carry a lower weight so a timbre change such as drums entering still
        // marks a boundary without letting timbre noise fragment steady parts.
        const int coreCount = 8;
        const int featureCount = 11;
        double[,] rawFeatures = new double[bars, featureCount];

        for (int b = 0; b < bars; b++)
        {
            rawFeatures[b, 0] = Math.Log(barRawRms[b] * 100.0 + 1.0);
            rawFeatures[b, 1] = Math.Log(barRawEnv[b] + 1.0);
            rawFeatures[b, 2] = Math.Log(barKick[b] + 1.0);
            rawFeatures[b, 3] = Math.Log(barSnare[b] + 1.0);

            for (int i = 0; i < 4; i++)
            {
                rawFeatures[b, 4 + i] = barBands[b, i];
            }

            rawFeatures[b, 8] = Math.Log2(Math.Max(barCentroid[b], 50.0));
            rawFeatures[b, 9] = barBands[b, 4];
            rawFeatures[b, 10] = Math.Log(barHat[b] + 1.0);
        }

        double[,] coreZ = new double[bars, coreCount];
        double[,] weightedZ = new double[bars, featureCount];
        const double textureWeight = 0.35;

        for (int j = 0; j < featureCount; j++)
        {
            double mean = 0.0;

            for (int b = 0; b < bars; b++)
            {
                mean += rawFeatures[b, j];
            }

            mean /= Math.Max(1, bars);
            double variance = 0.0;

            for (int b = 0; b < bars; b++)
            {
                double d = rawFeatures[b, j] - mean;
                variance += d * d;
            }

            double std = Math.Sqrt(variance / Math.Max(1, bars));

            if (std < 1e-6)
            {
                std = 1.0;
            }

            double weight = j < coreCount ? 1.0 : textureWeight;

            for (int b = 0; b < bars; b++)
            {
                double z = (rawFeatures[b, j] - mean) / std;

                if (j < coreCount)
                {
                    coreZ[b, j] = z;
                }

                weightedZ[b, j] = z * weight;
            }
        }

        int minLen = Math.Max(2, (int)Math.Round(10f / barSeconds, MidpointRounding.AwayFromZero));
        var segments = new List<(int Start, int End)>();

        if (bars <= minLen)
        {
            segments.Add((0, bars));
        }
        else
        {
            segments = SegmentBars(weightedZ, bars, featureCount, minLen, 7.5);

            // The fit can still put a boundary on a slight trend kink with almost
            // no sustained level change. Merge those away: a boundary must move
            // the core features by a real amount.
            const double minBoundaryStrength = 0.50;

            while (segments.Count > 1)
            {
                int weakest = -1;
                double weakestStrength = double.MaxValue;

                for (int s = 0; s < segments.Count - 1; s++)
                {
                    double strength = BoundaryStrength(coreZ, coreCount, segments[s], segments[s + 1]);

                    if (strength < weakestStrength)
                    {
                        weakestStrength = strength;
                        weakest = s;
                    }
                }

                if (weakest < 0 || weakestStrength >= minBoundaryStrength)
                {
                    break;
                }

                segments[weakest] = (segments[weakest].Start, segments[weakest + 1].End);
                segments.RemoveAt(weakest + 1);
            }
        }

        int sectionCount = segments.Count;
        var nominal = new float[sectionCount + 1];

        for (int i = 0; i < sectionCount; i++)
        {
            nominal[i] = beatTimes[0] + segments[i].Start * barSeconds;
        }

        nominal[sectionCount] = Math.Min(duration, beatTimes[0] + bars * barSeconds);

        var starts = new float[sectionCount];
        var ends = new float[sectionCount];

        for (int i = 0; i < sectionCount; i++)
        {
            starts[i] = nominal[i];
            ends[i] = nominal[i + 1];
        }

        // Start where the music actually starts, including quiet ambient intros
        // that sit far below an absolute loudness threshold.
        float[] sortedRms = (float[])rawRms[..frames].Clone();
        Array.Sort(sortedRms);
        float rms90 = sortedRms[Math.Clamp((int)(frames * 0.90f), 0, frames - 1)];
        float startThreshold = Math.Max(0.004f, rms90 * 0.03f);
        int firstAudible = 0;

        for (int f = 0; f < frames; f++)
        {
            if (rawRms[f] >= startThreshold)
            {
                firstAudible = f;
                break;
            }
        }

        float musicStart = Math.Max(0f, Math.Min(ends[0] - 0.5f, firstAudible / (float)frameRate - 0.05f));
        starts[0] = musicStart;

        // Refine interior boundaries on the frame-level signal so a boundary in
        // the middle of a bar (drums kicking in, say) lands on the onset rather
        // than the start of the bar window that contains it.
        if (sectionCount > 1)
        {
            RefineBoundaries(starts, ends, nominal, barSeconds,
                bands, rawRms, rawEnvelope, kickFlux, snareFlux, frameRate, frames);
        }

        for (int i = 0; i < sectionCount; i++)
        {
            starts[i] = Math.Max(0f, Math.Min(duration, starts[i]));
            ends[i] = Math.Max(starts[i] + 0.05f, Math.Min(duration, ends[i]));
        }

        // --- per-section character + mood label -----------------------------
        double[,] profiles = new double[sectionCount, 8];
        float[] sectionBright = new float[sectionCount];
        float[] sectionDensity = new float[sectionCount];
        float[] sectionKick = new float[sectionCount];
        float[] sectionSnare = new float[sectionCount];
        float[] sectionHat = new float[sectionCount];
        float[] sectionMelodic = new float[sectionCount];

        // Reference envelope level so onset density is expressed on a 0..1 scale
        // comparable to the pattern profiles.
        float[] envSorted = new float[Math.Max(1, bars)];
        for (int b = 0; b < bars; b++)
        {
            envSorted[b] = barRawEnv[b];
        }
        Array.Sort(envSorted);
        float envReference = Math.Max(1e-4f, envSorted[Math.Clamp((int)(bars * 0.95f), 0, Math.Max(0, bars - 1))]);

        for (int i = 0; i < sectionCount; i++)
        {
            int f0 = Math.Clamp((int)(starts[i] * frameRate), 0, frames - 1);
            int f1 = Math.Clamp((int)(ends[i] * frameRate), f0 + 1, frames);
            int n = Math.Max(1, f1 - f0);
            double[] sum = new double[8];
            double brightSum = 0.0;
            double envSum = 0.0;
            double fluxSum = 0.0, kickSum = 0.0, snareSum = 0.0, hatSum = 0.0;

            for (int f = f0; f < f1; f++)
            {
                sum[0] += bands[0][f];
                sum[1] += bands[1][f];
                sum[2] += bands[2][f];
                sum[3] += bands[3][f];
                sum[4] += bands[4][f];
                sum[5] += rmsNorm[f];
                sum[6] += Math.Clamp(centroid[f] / 3000f, 0f, 1f);
                sum[7] += envelopeNorm[f];

                brightSum += Math.Clamp((float)(Math.Log2(Math.Max(60.0, centroid[f]) / 200.0) / 5.0), 0f, 1f);
                envSum += rawEnvelope[f];
                fluxSum += totalFlux[f];
                kickSum += kickFlux[f];
                snareSum += snareFlux[f];
                hatSum += hatFlux[f];
            }

            for (int j = 0; j < 8; j++)
            {
                profiles[i, j] = sum[j] / n;
            }

            sectionBright[i] = (float)(brightSum / n);
            sectionDensity[i] = Math.Clamp((float)(envSum / n / envReference), 0f, 1f);
            double other = Math.Max(0.0, fluxSum - kickSum - snareSum - hatSum);
            double total = kickSum + snareSum + hatSum + other;

            if (total <= 1e-9)
            {
                sectionKick[i] = sectionSnare[i] = sectionHat[i] = sectionMelodic[i] = 0.25f;
            }
            else
            {
                sectionKick[i] = (float)(kickSum / total);
                sectionSnare[i] = (float)(snareSum / total);
                sectionHat[i] = (float)(hatSum / total);
                sectionMelodic[i] = (float)(other / total);
            }
        }

        float Rank(int section, int feature)
        {
            float value = (float)profiles[section, feature];
            int below = 0;
            int equal = 0;

            for (int other = 0; other < sectionCount; other++)
            {
                float candidate = (float)profiles[other, feature];

                if (candidate < value - 1e-6f)
                {
                    below++;
                }
                else if (Math.Abs(candidate - value) <= 1e-6f)
                {
                    equal++;
                }
            }

            if (sectionCount <= 1)
            {
                return 0.5f;
            }

            return (below + 0.5f * (equal - 1)) / (sectionCount - 1);
        }

        var sections = new List<SongSection>(sectionCount);

        for (int i = 0; i < sectionCount; i++)
        {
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

            sections.Add(new SongSection
            {
                Start = starts[i],
                End = ends[i],
                Index = i,
                Energy = Math.Clamp((float)profiles[i, 5], 0f, 1f),
                Brightness = sectionBright[i],
                Density = sectionDensity[i],
                KickMix = sectionKick[i],
                SnareMix = sectionSnare[i],
                HatMix = sectionHat[i],
                MelodicMix = sectionMelodic[i],
                Mood = mood,
            });
        }

        return (sections.ToArray(), FindEntrances(bands, frameRate, duration));
    }

    /// <summary>
    /// Optimal piecewise-linear change-point segmentation of the bar feature
    /// matrix: minimise the residual error of a line per segment plus a fixed
    /// penalty per boundary. Linear segments let a gradual intro build stay in
    /// one piece; the penalty decides how strong a sustained change has to be,
    /// so the section count is data-driven instead of fixed.
    /// </summary>
    private static List<(int Start, int End)> SegmentBars(double[,] z, int bars, int features,
        int minLen, double penalty)
    {
        var prefix = new double[features, bars + 1];
        var prefixI = new double[features, bars + 1];
        var prefixSq = new double[features, bars + 1];

        for (int j = 0; j < features; j++)
        {
            for (int b = 0; b < bars; b++)
            {
                double x = z[b, j];
                prefix[j, b + 1] = prefix[j, b] + x;
                prefixI[j, b + 1] = prefixI[j, b] + b * x;
                prefixSq[j, b + 1] = prefixSq[j, b] + x * x;
            }
        }

        double[] sumI = new double[bars + 1];
        double[] sumI2 = new double[bars + 1];

        for (int b = 0; b < bars; b++)
        {
            sumI[b + 1] = sumI[b] + b;
            sumI2[b + 1] = sumI2[b] + (double)b * b;
        }

        double Cost(int a, int b)
        {
            int m = b - a;
            double si = sumI[b] - sumI[a];
            double si2 = sumI2[b] - sumI2[a];
            double sxx = si2 - si * si / m;
            double cost = 0.0;

            for (int j = 0; j < features; j++)
            {
                double sy = prefix[j, b] - prefix[j, a];
                double syy = prefixSq[j, b] - prefixSq[j, a];

                if (m <= 2 || sxx <= 1e-12)
                {
                    cost += syy - sy * sy / m;
                }
                else
                {
                    double sxy = prefixI[j, b] - prefixI[j, a] - si * sy / m;
                    cost += syy - sy * sy / m - sxy * sxy / sxx;
                }
            }

            return Math.Max(0.0, cost);
        }

        double[] dp = new double[bars + 1];
        int[] previous = new int[bars + 1];

        for (int b = 0; b <= bars; b++)
        {
            dp[b] = double.PositiveInfinity;
            previous[b] = -1;
        }

        dp[0] = 0.0;

        for (int b = minLen; b <= bars; b++)
        {
            double best = double.PositiveInfinity;
            int bestStart = -1;

            for (int a = 0; a <= b - minLen; a++)
            {
                if (double.IsPositiveInfinity(dp[a]))
                {
                    continue;
                }

                double candidate = dp[a] + Cost(a, b) + penalty;

                if (candidate < best)
                {
                    best = candidate;
                    bestStart = a;
                }
            }

            dp[b] = best;
            previous[b] = bestStart;
        }

        var segments = new List<(int Start, int End)>();
        int cursor = bars;

        while (cursor > 0)
        {
            int start = previous[cursor];

            if (start < 0)
            {
                segments.Clear();
                segments.Add((0, bars));
                return segments;
            }

            segments.Add((start, cursor));
            cursor = start;
        }

        segments.Reverse();
        return segments;
    }

    private static double BoundaryStrength(double[,] coreZ, int coreFeatures,
        (int Start, int End) left, (int Start, int End) right)
    {
        double sum = 0.0;

        for (int j = 0; j < coreFeatures; j++)
        {
            double leftMean = 0.0;
            double rightMean = 0.0;

            for (int b = left.Start; b < left.End; b++)
            {
                leftMean += coreZ[b, j];
            }

            for (int b = right.Start; b < right.End; b++)
            {
                rightMean += coreZ[b, j];
            }

            leftMean /= Math.Max(1, left.End - left.Start);
            rightMean /= Math.Max(1, right.End - right.Start);
            double d = rightMean - leftMean;
            sum += d * d;
        }

        return Math.Sqrt(sum / coreFeatures);
    }

    private static void RefineBoundaries(float[] starts, float[] ends, float[] nominal,
        float barSeconds, float[][] bands, float[] rawRms, float[] rawEnvelope,
        float[] kickFlux, float[] snareFlux, int frameRate, int frames)
    {
        const int featureCount = 8;
        int w = Math.Max(3, (int)(0.35f * frameRate));
        int length = Math.Min(frames, Math.Min(rawRms.Length, rawEnvelope.Length));
        length = Math.Min(length, Math.Min(kickFlux.Length, snareFlux.Length));
        length = Math.Min(length, bands[0].Length);

        if (length <= w * 2 + 2)
        {
            return;
        }

        double[][] values = new double[featureCount][];

        for (int j = 0; j < featureCount; j++)
        {
            values[j] = new double[length];
        }

        for (int f = 0; f < length; f++)
        {
            double env = 0.0, kick = 0.0, snare = 0.0;
            int count = 0;

            for (int k = Math.Max(0, f - 2); k <= Math.Min(length - 1, f + 2); k++)
            {
                env += rawEnvelope[k];
                kick += kickFlux[k];
                snare += snareFlux[k];
                count++;
            }

            env /= Math.Max(1, count);
            kick /= Math.Max(1, count);
            snare /= Math.Max(1, count);

            values[0][f] = Math.Log(Math.Max(0f, rawRms[f]) * 100.0 + 1.0);
            values[1][f] = Math.Log(env + 1.0);
            values[2][f] = Math.Log(kick + 1.0);
            values[3][f] = Math.Log(snare + 1.0);

            for (int i = 0; i < 4; i++)
            {
                values[4 + i][f] = bands[i][f];
            }
        }

        // Standardise each frame feature, then store prefix sums so the
        // before/after window contrast at any frame is O(features).
        double[][] prefix = new double[featureCount][];

        for (int j = 0; j < featureCount; j++)
        {
            double mean = 0.0;

            for (int f = 0; f < length; f++)
            {
                mean += values[j][f];
            }

            mean /= length;
            double variance = 0.0;

            for (int f = 0; f < length; f++)
            {
                double d = values[j][f] - mean;
                variance += d * d;
            }

            double std = Math.Sqrt(variance / length);

            if (std < 1e-6)
            {
                std = 1.0;
            }

            prefix[j] = new double[length + 1];
            double acc = 0.0;

            for (int f = 0; f < length; f++)
            {
                acc += (values[j][f] - mean) / std;
                prefix[j][f + 1] = acc;
            }
        }

        int sectionCount = starts.Length;

        for (int i = 1; i < sectionCount; i++)
        {
            float centre = starts[i];
            float loTime = Math.Max(starts[i - 1] + 1.0f, centre - barSeconds);
            float hiTime = Math.Min(ends[i] - 1.0f, centre + barSeconds);

            if (i + 1 < sectionCount)
            {
                hiTime = Math.Min(hiTime, nominal[i + 1] - 1.0f);
            }

            int lo = Math.Max(w, (int)(loTime * frameRate));
            int hi = Math.Min(length - w - 1, (int)(hiTime * frameRate));

            if (hi <= lo)
            {
                continue;
            }

            int bestFrame = -1;
            double bestScore = -1.0;

            for (int f = lo; f <= hi; f++)
            {
                double score = 0.0;

                for (int j = 0; j < featureCount; j++)
                {
                    double before = (prefix[j][f] - prefix[j][f - w]) / w;
                    double after = (prefix[j][f + w] - prefix[j][f]) / w;
                    double d = after - before;
                    score += d * d;
                }

                score = Math.Sqrt(score / featureCount);

                if (score > bestScore)
                {
                    bestScore = score;
                    bestFrame = f;
                }
            }

            if (bestFrame > 0)
            {
                float refined = bestFrame / (float)frameRate;
                const float minGap = 0.75f;

                if (refined > starts[i - 1] + minGap && refined < ends[i] - minGap)
                {
                    starts[i] = refined;
                    ends[i - 1] = refined;
                }
            }
        }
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
