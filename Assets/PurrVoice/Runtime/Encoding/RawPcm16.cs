using System;

namespace PurrNet.Voice
{
    /// <summary>
    /// Wire format of voice sent without a codec: 16-bit little-endian samples, at most
    /// <see cref="MaxFrequency"/> Hz, so a 20 ms frame (645 bytes with its header) fits one packet.
    /// </summary>
    internal static class RawPcm16
    {
        /// <summary>
        /// Highest stream rate without a codec. Microphones above it are resampled down to it.
        /// </summary>
        public const int MaxFrequency = 16000;

        public const int BytesPerSample = sizeof(short);

        /// <summary>
        /// Writes <paramref name="count"/> samples as 16-bit PCM and returns the bytes written.
        /// </summary>
        public static int Write(float[] source, int offset, int count, byte[] destination, int destinationOffset)
        {
            for (int i = 0; i < count; i++)
            {
                float sample = source[offset + i];
                if (float.IsNaN(sample)) sample = 0f;
                else if (sample > 1f) sample = 1f;
                else if (sample < -1f) sample = -1f;
                int value = (int)Math.Round(sample * short.MaxValue);

                int at = destinationOffset + i * BytesPerSample;
                destination[at] = (byte)value;
                destination[at + 1] = (byte)(value >> 8);
            }

            return count * BytesPerSample;
        }

        /// <summary>
        /// Reads <paramref name="sampleCount"/> 16-bit samples into <paramref name="destination"/>.
        /// </summary>
        public static void Read(byte[] source, int offset, int sampleCount, float[] destination, int destinationOffset)
        {
            for (int i = 0; i < sampleCount; i++)
            {
                int at = offset + i * BytesPerSample;
                short value = (short)(source[at] | (source[at + 1] << 8));
                destination[destinationOffset + i] = value / 32768f;
            }
        }
    }
}
