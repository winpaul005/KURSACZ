using UnityEngine;

namespace PurrNet.Voice
{
    public abstract class AudioCodecSettings : ScriptableObject
    {
        /// <summary>
        /// Default for <see cref="maxRelayBytesPerSecond"/>: twice the highest Opus preset (Ultra, 64 kbps,
        /// about 8.3 KB/s with headers), so variable bitrate peaks always fit.
        /// </summary>
        public const int DefaultMaxRelayBytesPerSecond = 16 * 1024;

        public abstract IAudioCodec CreateCodec();

        /// <summary>
        /// Most bytes per second the server relays for one voice player using this codec, including the
        /// 5-byte header of each packet. Voice over it is dropped. Override it in a custom codec whose
        /// bitrate goes above <see cref="DefaultMaxRelayBytesPerSecond"/>.
        /// </summary>
        public virtual int maxRelayBytesPerSecond => DefaultMaxRelayBytesPerSecond;
    }
}
