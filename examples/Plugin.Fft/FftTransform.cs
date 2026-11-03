using System.Numerics;

namespace Plugin.Fft;

/// <summary>
/// In-place iterative radix-2 complex FFT. Bit-reversal and twiddle tables are built once in the
/// constructor, so <see cref="Forward"/> and <see cref="Inverse"/> never allocate and are safe to
/// call from the audio thread.
/// </summary>
internal sealed class FftTransform
{
    private readonly int _size;
    private readonly int[] _bitReverse;
    private readonly float[] _cos;
    private readonly float[] _sin;

    public FftTransform(int size)
    {
        if (size < 2 || (size & (size - 1)) != 0)
            throw new ArgumentException("FFT size must be a power of two.", nameof(size));

        _size = size;
        _bitReverse = new int[size];
        _cos = new float[size / 2];
        _sin = new float[size / 2];

        int bits = BitOperations.Log2((uint)size);
        for (int i = 0; i < size; i++)
            _bitReverse[i] = ReverseBits(i, bits);

        // Forward twiddles: e^(-2*pi*i*k/N).
        for (int k = 0; k < size / 2; k++)
        {
            double angle = -2.0 * Math.PI * k / size;
            _cos[k] = (float)Math.Cos(angle);
            _sin[k] = (float)Math.Sin(angle);
        }
    }

    public int Size => _size;

    /// <summary>Forward transform. <paramref name="imag"/> must be zeroed by the caller for real input.</summary>
    public void Forward(float[] real, float[] imag) => Transform(real, imag, inverse: false);

    /// <summary>Inverse transform, scaled by 1/N.</summary>
    public void Inverse(float[] real, float[] imag) => Transform(real, imag, inverse: true);

    private void Transform(float[] real, float[] imag, bool inverse)
    {
        int n = _size;

        for (int i = 0; i < n; i++)
        {
            int j = _bitReverse[i];
            if (j <= i)
                continue;

            (real[i], real[j]) = (real[j], real[i]);
            (imag[i], imag[j]) = (imag[j], imag[i]);
        }

        for (int length = 2; length <= n; length <<= 1)
        {
            int half = length >> 1;
            int step = n / length;

            for (int start = 0; start < n; start += length)
            {
                for (int k = 0, twiddle = 0; k < half; k++, twiddle += step)
                {
                    float wr = _cos[twiddle];
                    float wi = inverse ? -_sin[twiddle] : _sin[twiddle];

                    int a = start + k;
                    int b = a + half;

                    float tr = real[b] * wr - imag[b] * wi;
                    float ti = real[b] * wi + imag[b] * wr;

                    real[b] = real[a] - tr;
                    imag[b] = imag[a] - ti;
                    real[a] += tr;
                    imag[a] += ti;
                }
            }
        }

        if (!inverse)
            return;

        float scale = 1.0f / n;
        for (int i = 0; i < n; i++)
        {
            real[i] *= scale;
            imag[i] *= scale;
        }
    }

    private static int ReverseBits(int value, int bits)
    {
        int result = 0;
        for (int i = 0; i < bits; i++)
        {
            result = (result << 1) | (value & 1);
            value >>= 1;
        }

        return result;
    }
}
