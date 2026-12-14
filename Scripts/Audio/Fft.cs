using System;

namespace SoundOfBullets.Audio;

/// <summary>
/// Minimal radix-2 complex FFT, enough for a short-time Fourier transform over a
/// music track. Twiddle factors are precomputed once per size.
/// </summary>
public sealed class Fft
{
    private readonly int _size;
    private readonly int[] _bitReverse;
    private readonly float[] _cos;
    private readonly float[] _sin;

    public int Size => _size;

    public Fft(int size)
    {
        if (size < 2 || (size & (size - 1)) != 0)
        {
            throw new ArgumentException("FFT size must be a power of two", nameof(size));
        }

        _size = size;
        _bitReverse = new int[size];
        _cos = new float[size / 2];
        _sin = new float[size / 2];

        int bits = 0;
        while ((1 << bits) < size)
        {
            bits++;
        }

        for (int i = 0; i < size; i++)
        {
            int reversed = 0;
            for (int b = 0; b < bits; b++)
            {
                reversed = (reversed << 1) | ((i >> b) & 1);
            }

            _bitReverse[i] = reversed;
        }

        for (int i = 0; i < size / 2; i++)
        {
            double angle = -2.0 * Math.PI * i / size;
            _cos[i] = (float)Math.Cos(angle);
            _sin[i] = (float)Math.Sin(angle);
        }
    }

    /// <summary>
    /// In-place forward transform. <paramref name="re"/> and <paramref name="im"/>
    /// must be at least <see cref="Size"/> long.
    /// </summary>
    public void Forward(float[] re, float[] im)
    {
        int n = _size;

        for (int i = 0; i < n; i++)
        {
            int j = _bitReverse[i];
            if (j > i)
            {
                (re[i], re[j]) = (re[j], re[i]);
                (im[i], im[j]) = (im[j], im[i]);
            }
        }

        for (int length = 2; length <= n; length <<= 1)
        {
            int half = length >> 1;
            int step = n / length;

            for (int start = 0; start < n; start += length)
            {
                for (int k = 0; k < half; k++)
                {
                    int t = k * step;
                    float wr = _cos[t];
                    float wi = _sin[t];

                    int a = start + k;
                    int b = a + half;

                    float xr = re[b] * wr - im[b] * wi;
                    float xi = re[b] * wi + im[b] * wr;

                    re[b] = re[a] - xr;
                    im[b] = im[a] - xi;
                    re[a] += xr;
                    im[a] += xi;
                }
            }
        }
    }
}
