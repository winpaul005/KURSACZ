namespace PurrNet.Voice
{
    /// <summary>
    /// Decides whether the server relays one more voice packet from a voice player's owner.
    /// One instance per voice player on the server; receivers use another for audio that arrives over PurrPipes.
    /// </summary>
    internal sealed class VoiceRelayLimiter
    {
        /// <summary>
        /// Highest sustained bytes per second relayed per voice player, whatever its codec settings ask for.
        /// </summary>
        public const int MaxBytesPerSecond = 64 * 1024;

        /// <summary>
        /// Bytes per second relayed for one voice player, given its codec settings (null for raw PCM) and its
        /// stream frequency. Uses the server's own codec settings, which a client can't change.
        /// </summary>
        public static int BudgetFor(AudioCodecSettings codecSettings, int streamFrequency)
        {
            // A codec's own budget (Opus: 16 KiB/s, twice its highest preset), never above the raw PCM cap.
            if (codecSettings)
                return System.Math.Clamp(codecSettings.maxRelayBytesPerSecond, 1, MaxBytesPerSecond);

            // Raw PCM: the stream itself (2 bytes per sample, plus a 5-byte header on 50 packets/s) and 25%
            // headroom. Raw streams never go above 16 kHz, so an unknown or higher frequency gets that budget.
            int frequency = VoiceServerChecks.IsValidStreamFrequency(streamFrequency)
                ? System.Math.Min(streamFrequency, RawPcm16.MaxFrequency)
                : RawPcm16.MaxFrequency;

            long stream = (long)frequency * RawPcm16.BytesPerSample + 50 * 5;
            return (int)System.Math.Min(MaxBytesPerSecond, stream * 5 / 4);
        }

        /// <summary>
        /// Sustained bytes per second this limiter allows. At most <see cref="MaxBytesPerSecond"/>.
        /// Lowering it also lowers the burst already saved up.
        /// </summary>
        public int bytesPerSecond
        {
            get => _bytesPerSecond;
            set
            {
                _bytesPerSecond = System.Math.Clamp(value, 1, MaxBytesPerSecond);
                _byteTokens = System.Math.Min(_byteTokens, _bytesPerSecond);
            }
        }

        /// <summary>
        /// Sustained packets per second relayed per voice player. Voice sends one packet per 20 ms.
        /// </summary>
        public const int MaxPacketsPerSecond = 100;

        /// <summary>
        /// Largest single packet: senders split everything into slices of at most this many bytes.
        /// </summary>
        public const int MaxPacketBytes = 900;

        /// <summary>
        /// Returns true when a packet of <paramref name="wireBytes"/> arriving at <paramref name="now"/>
        /// (seconds) should be relayed.
        /// </summary>
        public bool TryConsume(int wireBytes, double now)
        {
            if (wireBytes <= 0 || wireBytes > MaxPacketBytes)
                return false;

            // Two token buckets, each holding at most one second of budget and starting full,
            // so normal voice that arrives in bursts after a network stall still goes through.
            if (!_started)
            {
                _started = true;
                _byteTokens = _bytesPerSecond;
                _packetTokens = MaxPacketsPerSecond;
                _lastRefill = now;
            }
            else if (now > _lastRefill)
            {
                double elapsed = now - _lastRefill;
                _lastRefill = now;
                _byteTokens = System.Math.Min(_bytesPerSecond, _byteTokens + elapsed * _bytesPerSecond);
                _packetTokens = System.Math.Min(MaxPacketsPerSecond, _packetTokens + elapsed * MaxPacketsPerSecond);
            }

            if (_byteTokens < wireBytes || _packetTokens < 1d)
                return false;

            _byteTokens -= wireBytes;
            _packetTokens -= 1d;
            return true;
        }

        private int _bytesPerSecond = MaxBytesPerSecond;
        private bool _started;
        private double _lastRefill;
        private double _byteTokens;
        private double _packetTokens;
    }
}
