using System;
using System.Collections.Generic;
using Godot;

namespace SoundOfBullets.Audio;

/// <summary>
/// Time/frequency energy of a track, computed per channel while the audio is decoded.
/// 48 log-spaced bands, ~12.5 frames per second, stored as log10 magnitudes.
/// </summary>
public sealed class Spectrum
{
    public const int BandCount = 48;
    public const float LowHz = 40f;
    public const float HighHz = 11000f;

    public required int Fps { get; init; }

    /// <summary>Band edges in Hz, length <see cref="BandCount"/> + 1.</summary>
    public required float[] Edges { get; init; }

    /// <summary>[band][frame] log10 energy, mono / left / right.</summary>
    public required float[][] Mono { get; init; }
    public required float[][] Left { get; init; }
    public required float[][] Right { get; init; }

    public float BandCentre(int band) => (Edges[band] + Edges[band + 1]) * 0.5f;

    public int Frames => Mono.Length > 0 ? Mono[0].Length : 0;

    /// <summary>Strongest value in a channel, for normalising the drawing.</summary>
    public float Peak(int channel)
    {
        float[][] data = Channel(channel);
        float peak = 0.001f;

        foreach (float[] band in data)
        {
            foreach (float value in band)
            {
                if (value > peak)
                {
                    peak = value;
                }
            }
        }

        return peak;
    }

    public float[][] Channel(int channel) => channel switch
    {
        1 => Left,
        2 => Right,
        _ => Mono,
    };
}

/// <summary>Builds a <see cref="Spectrum"/> while the decoder pulls stereo frames.</summary>
public sealed class SpectrumBuilder
{
    private const int FftSize = 2048;

    private readonly int _rate;
    private readonly int _hop;
    private readonly Fft _fft = new(FftSize);
    private readonly float[] _window = new float[FftSize];
    private readonly float[] _re = new float[FftSize];
    private readonly float[] _im = new float[FftSize];
    private readonly List<Vector2> _pending = new(4096);

    private readonly List<float[]> _mono = new();
    private readonly List<float[]> _left = new();
    private readonly List<float[]> _right = new();

    private readonly int[] _binBand;
    private readonly float[] _edges;

    public SpectrumBuilder(int rate)
    {
        _rate = Math.Max(8000, rate);
        _hop = FftSize / 2;                      // ~43 frames per second at 44.1 kHz
        _edges = BuildEdges();

        for (int i = 0; i < FftSize; i++)
        {
            _window[i] = (float)(0.5 - 0.5 * Math.Cos(2.0 * Math.PI * i / (FftSize - 1)));
        }

        _binBand = new int[FftSize / 2];
        double hzPerBin = _rate / (double)FftSize;

        for (int i = 1; i < _binBand.Length; i++)
        {
            float hz = (float)(i * hzPerBin);
            int band = -1;

            if (hz >= _edges[0] && hz <= _edges[^1])
            {
                band = Math.Clamp(
                    (int)Math.Floor(Math.Log(hz / _edges[0]) / Math.Log(_edges[1] / _edges[0])), 0, Spectrum.BandCount - 1);
            }

            _binBand[i] = band;
        }
    }

    private static float[] BuildEdges()
    {
        var edges = new float[Spectrum.BandCount + 1];
        float ratio = MathF.Pow(Spectrum.HighHz / Spectrum.LowHz, 1f / Spectrum.BandCount);

        for (int i = 0; i <= Spectrum.BandCount; i++)
        {
            edges[i] = Spectrum.LowHz * MathF.Pow(ratio, i);
        }

        return edges;
    }

    public void Add(Vector2[] frames)
    {
        _pending.AddRange(frames);

        while (_pending.Count >= FftSize)
        {
            Analyse(0);
            _pending.RemoveRange(0, _hop);
        }
    }

    private void Analyse(int offset)
    {
        var left = new float[Spectrum.BandCount];
        var right = new float[Spectrum.BandCount];

        Accumulate(offset, left, true);
        Accumulate(offset, right, false);

        var mono = new float[Spectrum.BandCount];

        for (int i = 0; i < Spectrum.BandCount; i++)
        {
            mono[i] = (left[i] + right[i]) * 0.5f;
        }

        _left.Add(left);
        _right.Add(right);
        _mono.Add(mono);
    }

    private void Accumulate(int offset, float[] bands, bool leftChannel)
    {
        for (int i = 0; i < FftSize; i++)
        {
            Vector2 frame = _pending[offset + i];
            _re[i] = (leftChannel ? frame.X : frame.Y) * _window[i];
            _im[i] = 0f;
        }

        _fft.Forward(_re, _im);

        for (int i = 1; i < FftSize / 2; i++)
        {
            int band = _binBand[i];

            if (band < 0)
            {
                continue;
            }

            float magnitude = MathF.Sqrt(_re[i] * _re[i] + _im[i] * _im[i]);
            bands[band] += magnitude;
        }

        for (int i = 0; i < Spectrum.BandCount; i++)
        {
            bands[i] = MathF.Log10(1f + bands[i]);
        }
    }

    public Spectrum Build() => new()
    {
        Fps = Math.Max(1, _rate / _hop),
        Edges = _edges,
        Mono = Transpose(_mono),
        Left = Transpose(_left),
        Right = Transpose(_right),
    };

    /// <summary>Frames are stored as [frame][band]; the spectrum is [band][frame].</summary>
    private static float[][] Transpose(List<float[]> frames)
    {
        int count = frames.Count;
        var bands = new float[Spectrum.BandCount][];

        for (int b = 0; b < Spectrum.BandCount; b++)
        {
            bands[b] = new float[count];
        }

        for (int f = 0; f < count; f++)
        {
            float[] frame = frames[f];

            for (int b = 0; b < Spectrum.BandCount; b++)
            {
                bands[b][f] = frame[b];
            }
        }

        return bands;
    }
}
