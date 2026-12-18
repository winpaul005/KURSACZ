using System;
using System.Threading;

namespace PurrNet.Voice
{
    /// <summary>
    /// Ring of voice samples between one writer (the main thread, once per tick) and one reader (an audio thread:
    /// FMOD's mixer, Wwise's Audio Input callback). Each counter has a single owner: the writer moves only the
    /// total written and the reader only the total read. Both only grow, so a position is never ambiguous after
    /// a wrap. When the writer wants the reader to drop audio (too much buffered) it leaves a request that the
    /// reader applies on its next read, and only if it is still ahead of where the reader is.
    /// </summary>
    internal sealed class VoiceRingBuffer
    {
        private readonly float[] _buffer;
        private long _written;
        private long _read;
        // Total-read count the reader should jump to, or -1.
        private long _pendingSkip = -1;

        public VoiceRingBuffer(int size)
        {
            _buffer = new float[Math.Max(2, size)];
        }

        public int capacity => _buffer.Length - 1;

        /// <summary>
        /// Samples written and not read yet (as far as this thread can tell).
        /// </summary>
        public int available
        {
            get
            {
                long written = Interlocked.Read(ref _written);
                long read = Math.Max(Interlocked.Read(ref _read), Interlocked.Read(ref _pendingSkip));
                return (int)Math.Max(0, Math.Min(capacity, written - read));
            }
        }

        /// <summary>
        /// Empties the ring. Only while nothing reads it (before playback starts or after it stopped).
        /// </summary>
        public void Clear()
        {
            Interlocked.Exchange(ref _pendingSkip, -1);
            Interlocked.Exchange(ref _read, 0);
            Interlocked.Exchange(ref _written, 0);
        }

        /// <summary>
        /// Writer: adds samples. When the reader falls more than a full ring behind, it continues from the
        /// newest half instead of playing what was overwritten.
        /// </summary>
        public void Write(float[] source, int offset, int count)
        {
            if (count <= 0)
                return;

            int size = _buffer.Length;
            if (count > capacity)
            {
                offset += count - capacity;
                count = capacity;
            }

            long written = Interlocked.Read(ref _written);
            int write = (int)(written % size);

            int first = Math.Min(count, size - write);
            Array.Copy(source, offset, _buffer, write, first);
            if (count > first)
                Array.Copy(source, offset + first, _buffer, 0, count - first);

            Interlocked.Exchange(ref _written, written + count);
        }

        /// <summary>
        /// Writer: asks the reader to drop everything but the newest <paramref name="samples"/> samples.
        /// Has no effect if the reader has already played past that point by the time it reads.
        /// </summary>
        public void KeepLatest(int samples)
        {
            samples = Math.Max(0, Math.Min(samples, capacity));
            long target = Interlocked.Read(ref _written) - samples;
            if (target > 0)
                Interlocked.Exchange(ref _pendingSkip, target);
        }

        /// <summary>
        /// Reader: copies up to <paramref name="count"/> samples into <paramref name="destination"/> and returns
        /// how many there were.
        /// </summary>
        public int Read(float[] destination, int offset, int count)
        {
            long read = Interlocked.Read(ref _read);
            long skip = Interlocked.Exchange(ref _pendingSkip, -1);
            // Only forward: a request computed before the reader moved on must not replay audio.
            if (skip > read)
                read = skip;

            long written = Interlocked.Read(ref _written);
            // Fell a full ring behind (the reader stalled): what it would read next is overwritten.
            if (written - read > capacity)
                read = written - capacity / 2;

            int toRead = (int)Math.Min(count, written - read);
            if (toRead > 0)
            {
                int size = _buffer.Length;
                int from = (int)(read % size);
                int first = Math.Min(toRead, size - from);
                Array.Copy(_buffer, from, destination, offset, first);
                if (toRead > first)
                    Array.Copy(_buffer, 0, destination, offset + first, toRead - first);
                read += toRead;
            }
            else
            {
                toRead = 0;
            }

            Interlocked.Exchange(ref _read, read);
            return toRead;
        }
    }
}
