using System;

namespace PurrNet.Voice
{
    /// <summary>
    /// Linear-interpolation resampler for one audio stream, fed in consecutive chunks. It keeps its position and
    /// the previous chunk's last sample, so chunk boundaries don't click and the output rate stays exact.
    /// Not thread safe: use one instance per stream and thread.
    /// </summary>
    internal sealed class LinearResampler
    {
        // Position of the next output sample, in input samples relative to the start of the next chunk.
        // -1 refers to the previous chunk's last sample.
        private double _position;
        private float _previous;
        private bool _hasPrevious;

        /// <summary>
        /// Forgets the stream so far. Call when the stream restarts (new device, gap, rate change).
        /// </summary>
        public void Reset()
        {
            _position = 0d;
            _previous = 0f;
            _hasPrevious = false;
        }

        /// <summary>
        /// Most samples <see cref="Process"/> can write for <paramref name="count"/> input samples.
        /// </summary>
        public static int MaxOutputCount(int count, int srcRate, int dstRate)
        {
            if (count <= 0 || srcRate <= 0 || dstRate <= 0)
                return 0;

            return (int)Math.Ceiling(count * (double)dstRate / srcRate) + 2;
        }

        /// <summary>
        /// Resamples the next <paramref name="count"/> samples of the stream from <paramref name="srcRate"/>
        /// to <paramref name="dstRate"/> into <paramref name="dst"/> and returns how many it wrote.
        /// <paramref name="dst"/> must hold at least <see cref="MaxOutputCount"/> samples.
        /// </summary>
        public int Process(float[] src, int offset, int count, int srcRate, int dstRate, float[] dst)
        {
            if (count <= 0 || srcRate <= 0 || dstRate <= 0)
                return 0;

            double step = srcRate / (double)dstRate;
            double t = _hasPrevious ? _position : Math.Max(0d, _position);
            int last = count - 1;
            int written = 0;

            while (t <= last && written < dst.Length)
            {
                int s0 = (int)Math.Floor(t);
                float frac = (float)(t - s0);
                float a = s0 < 0 ? _previous : src[offset + s0];
                float b = s0 + 1 <= last ? src[offset + s0 + 1] : a;
                dst[written++] = a + (b - a) * frac;
                t += step;
            }

            _position = t - count;
            _previous = src[offset + last];
            _hasPrevious = true;
            return written;
        }
    }
}
