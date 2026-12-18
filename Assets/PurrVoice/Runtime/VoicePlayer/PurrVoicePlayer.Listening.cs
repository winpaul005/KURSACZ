using System;
using UnityEngine;

namespace PurrNet.Voice
{
    public partial class PurrVoicePlayer
    {
        [Tooltip("Peak level above which this player counts as speaking (for isSpeaking and the speaking events).")]
        [SerializeField, Range(0f, 1f)] private float _speakingThreshold = 0.02f;

        [Tooltip("How long the voice must stay quiet before onStoppedSpeaking, in seconds. Keeps short pauses from flickering.")]
        [SerializeField, Min(0f)] private float _speakingHoldSeconds = 0.3f;

        /// <summary>
        /// Peak level above which this player counts as speaking.
        /// </summary>
        public float speakingThreshold
        {
            get => _speakingThreshold;
            set => _speakingThreshold = Mathf.Clamp01(value);
        }

        /// <summary>
        /// True while this player is speaking: the local microphone for your own player, the voice heard here for
        /// others (so a muted player, or any player while <see cref="deafened"/>, does not count as speaking).
        /// </summary>
        public bool isSpeaking { get; private set; }

        /// <summary>
        /// Raised on the main thread when this player starts speaking.
        /// </summary>
        public event Action onStartedSpeaking;

        /// <summary>
        /// Raised on the main thread when this player has been quiet for the hold time.
        /// </summary>
        public event Action onStoppedSpeaking;

        // Read by the filter worker.
        private volatile float _volume = 1f;

        /// <summary>
        /// How loud this player is heard here, 0 to 2. Local only: other players are not affected.
        /// </summary>
        public float volume
        {
            get => _volume;
            set => _volume = Mathf.Clamp(value, 0f, 2f);
        }

        private static volatile bool _deafened;

        // Entering Play Mode without a domain reload keeps statics: start every session hearing everyone.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetDeafened() => _deafened = false;

        /// <summary>
        /// When true, no other player's voice is played on this machine. Your own voice is still sent
        /// (set <see cref="muted"/> on your own player to stop that too).
        /// </summary>
        public static bool deafened
        {
            get => _deafened;
            set => _deafened = value;
        }

        /// <summary>
        /// Voice packets from this player that never arrived (gaps in the packet sequence).
        /// </summary>
        public int lostPacketCount => _transport?.lostPacketCount ?? 0;

        /// <summary>
        /// Share of this player's voice packets lost on the way, 0 to 1, since playback started.
        /// </summary>
        public float packetLossRatio
        {
            get
            {
                int lost = lostPacketCount;
                int total = lost + receivedPacketCount;
                return total > 0 ? lost / (float)total : 0f;
            }
        }

        private double _lastLoudTime;

        private void Update()
        {
            UpdateSpeaking();
        }

        private void UpdateSpeaking()
        {
            double now = Time.realtimeSinceStartupAsDouble;
            bool loud = IsSpeaking(_speakingThreshold);
            if (loud)
                _lastLoudTime = now;

            bool speaking = loud || (isSpeaking && now - _lastLoudTime < _speakingHoldSeconds);
            if (speaking == isSpeaking)
                return;

            isSpeaking = speaking;
            if (speaking)
                onStartedSpeaking?.Invoke();
            else
                onStoppedSpeaking?.Invoke();
        }

        private static void ApplyVolume(ArraySegment<float> samples, float gain)
        {
            if (gain == 1f || samples.Array == null)
                return;

            int end = samples.Offset + samples.Count;
            for (int i = samples.Offset; i < end; i++)
                samples.Array[i] *= gain;
        }
    }
}
