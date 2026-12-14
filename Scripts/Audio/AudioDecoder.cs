using System;
using Godot;

namespace SoundOfBullets.Audio;

/// <summary>
/// One decoded track: mono samples at <see cref="SampleRate"/>, plus the original
/// stream so it can be played back.
/// </summary>
public sealed class DecodedSong
{
    public required float[] Samples { get; init; }
    public required int SampleRate { get; init; }
    public required string Name { get; init; }
    public required string Path { get; init; }
    public required AudioStream Stream { get; init; }

    /// <summary>Per-channel spectrogram, built while decoding (for the chart editor).</summary>
    public required Spectrum Spectrum { get; init; }

    public float Duration => Samples.Length / (float)SampleRate;
}

/// <summary>
/// Pulls PCM out of any Godot <see cref="AudioStream"/>.
///
/// Godot exposes <see cref="AudioStreamPlayback.MixAudio"/> ("mix_audio"), which
/// mixes the stream into memory and advances it — that gives us the whole track as
/// samples without needing a native decoder, and it works for mp3, ogg and wav
/// alike. Decoding is done in slices from the main loop so a long track does not
/// stall the game.
///
/// The mixer runs at the audio server's rate (44.1 or 48 kHz), so the samples are
/// resampled to <see cref="TargetRate"/> with linear interpolation. Using an exact
/// fractional ratio matters: the analysis converts frames to seconds with the
/// target rate, and a 48 kHz mix truncated to a 44.1 kHz rate would stretch both
/// the duration and the tempo estimate by 8.8%.
/// </summary>
public sealed class AudioDecoder
{
    private const int ChunkFrames = 8192;

    public const int TargetRate = 22050;

    private readonly AudioStream _stream;
    private readonly AudioStreamPlayback _playback;
    private readonly int _mixRate;
    private readonly double _step;
    private readonly bool _needsResample;
    private readonly SpectrumBuilder _spectrum;

    private float[] _samples;
    private int _written;
    private bool _finished;

    private float _previousSample;
    private double _sourcePos;
    private int _emptyAttempts;

    public string Name { get; }
    public string Path { get; }

    /// <summary>0..1 progress of the decode.</summary>
    public float Progress { get; private set; }

    public bool Finished => _finished;

    public AudioDecoder(string path, AudioStream stream, int targetRate = TargetRate)
    {
        Path = path;
        Name = System.IO.Path.GetFileNameWithoutExtension(path);
        _stream = stream;

        _mixRate = Math.Max(8000, (int)AudioServer.GetMixRate());
        _step = _mixRate / (double)targetRate;
        _needsResample = Math.Abs(_step - 1.0) > 1e-6;
        _spectrum = new SpectrumBuilder(_mixRate);

        double expectedSeconds = stream.GetLength();
        int expectedSamples = (int)(Math.Max(1.0, expectedSeconds) * targetRate);
        _samples = new float[Math.Max(4096, expectedSamples + targetRate)];

        _playback = stream.InstantiatePlayback()
                    ?? throw new InvalidOperationException($"Cannot instantiate playback for {path}");

        _playback.Start(0.0);
    }

    /// <summary>
    /// Decodes the next slice. Returns false when the whole stream has been read.
    /// </summary>
    public bool Step()
    {
        if (_finished)
        {
            return false;
        }

        Vector2[] frames = _playback.MixAudio(1.0f, ChunkFrames);

        if (frames.Length == 0)
        {
            // Some drivers return an empty buffer for a frame or two before the
            // stream is primed; only give up after a few tries.
            if (++_emptyAttempts >= 4)
            {
                Finish();
                return false;
            }

            return true;
        }

        _emptyAttempts = 0;
        _spectrum.Add(frames);

        if (!_needsResample)
        {
            AppendDirect(frames);
        }
        else
        {
            AppendResampled(frames);
        }

        Progress = (float)Math.Clamp(
            _written / Math.Max(1.0, _stream.GetLength() * TargetRate), 0f, 1f);

        return true;
    }

    private void AppendDirect(Vector2[] frames)
    {
        EnsureCapacity(_written + frames.Length);

        for (int i = 0; i < frames.Length; i++)
        {
            Vector2 frame = frames[i];
            _samples[_written++] = (frame.X + frame.Y) * 0.5f;
        }
    }

    /// <summary>
    /// Fractional resampling with linear interpolation, remembering the last source
    /// sample so chunk boundaries interpolate correctly.
    /// </summary>
    private void AppendResampled(Vector2[] frames)
    {
        int count = frames.Length;
        EnsureCapacity(_written + (int)(count / _step) + 2);

        float SampleAt(int index) => index < 0 ? _previousSample : (frames[index].X + frames[index].Y) * 0.5f;

        while (_sourcePos + 1.0 < count)
        {
            int index = (int)_sourcePos;
            double fraction = _sourcePos - index;

            float a = SampleAt(index);
            float b = SampleAt(index + 1);

            _samples[_written++] = a + (b - a) * (float)fraction;
            _sourcePos += _step;
        }

        // Carry the fractional position and the last sample into the next chunk.
        _sourcePos -= count;
        _previousSample = SampleAt(count - 1);
    }

    private void EnsureCapacity(int needed)
    {
        if (needed <= _samples.Length)
        {
            return;
        }

        int size = Math.Max(needed, _samples.Length * 2);
        Array.Resize(ref _samples, size);
    }

    private void Finish()
    {
        _finished = true;
        Progress = 1f;

        try
        {
            _playback.Stop();
        }
        catch (Exception)
        {
            // Not fatal: the stream is simply left in whatever state it was.
        }

        if (_written < _samples.Length)
        {
            Array.Resize(ref _samples, _written);
        }
    }

    public DecodedSong? Build()
    {
        if (!_finished)
        {
            return null;
        }

        return new DecodedSong
        {
            Samples = _samples,
            SampleRate = TargetRate,
            Name = Name,
            Path = Path,
            Stream = _stream,
            Spectrum = _spectrum.Build(),
        };
    }
}
