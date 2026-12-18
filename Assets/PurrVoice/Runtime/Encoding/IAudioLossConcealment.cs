namespace PurrNet.Voice
{
    /// <summary>
    /// Optional for an <see cref="IAudioCodec"/>: fills in for a frame that never arrived, so a lost packet
    /// becomes a short, smooth guess instead of a hole in the audio.
    /// </summary>
    public interface IAudioLossConcealment
    {
        /// <summary>
        /// Writes a stand-in for the lost frame just before <paramref name="next"/> into <paramref name="output"/>
        /// and returns how many samples it wrote. <paramref name="next"/> is the packet that arrived after the
        /// loss, when the codec can recover the lost frame from it (Opus in-band FEC), or null to only conceal.
        /// </summary>
        int DecodeMissing(byte[] next, int offset, int count, float[] output);
    }
}
