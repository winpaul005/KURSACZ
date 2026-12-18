using System;
using System.Collections.Generic;
using UnityEngine;

namespace PurrNet.Voice.LipSync
{
    public class PurrLipSync : uLipSync.uLipSync
    {
        [SerializeField] PurrVoicePlayer _purrVoicePlayer;

        /// <summary>
        /// The voice player this lip-sync listens to. When set, audio comes from its samples instead of OnAudioFilterRead.
        /// </summary>
        public PurrVoicePlayer purrVoicePlayer => _purrVoicePlayer;

        public event Action<string> onPhonemeChanged;
        private readonly Queue<string> _phonemeHistory = new Queue<string>();

        private float _lastSampleTime;
        const float SAMPLE_INTERVAL = 0.02f;

        protected override void OnEnable()
        {
            base.OnEnable();
            if (_purrVoicePlayer)
            {
                _purrVoicePlayer.onLocalSample += OnLocalSample;
                _purrVoicePlayer.onReceivedSample += OnReceivedSample;
            }
        }

        protected override void OnDisable()
        {
            base.OnDisable();
            if (_purrVoicePlayer)
            {
                _purrVoicePlayer.onLocalSample -= OnLocalSample;
                _purrVoicePlayer.onReceivedSample -= OnReceivedSample;
            }
        }

        private const int PHONEME_HISTORY = 5;

        private string GetPhoneme()
        {
            bool silent = result.volume < 0.1f;
            _phonemeHistory.Enqueue(silent ? string.Empty : result.phoneme);
            while (_phonemeHistory.Count > PHONEME_HISTORY)
                _phonemeHistory.Dequeue();

            if (silent)
                return string.Empty;

            // Most frequent of the last few phonemes (ties go to the oldest). Runs 50 times a second, so no LINQ.
            string best = null;
            int bestCount = 0;
            foreach (var candidate in _phonemeHistory)
            {
                int count = 0;
                foreach (var other in _phonemeHistory)
                {
                    if (other == candidate)
                        count++;
                }

                if (count > bestCount)
                {
                    best = candidate;
                    bestCount = count;
                }
            }

            return best;
        }
        
        private void LateUpdate()
        {
            if (Time.time - _lastSampleTime < SAMPLE_INTERVAL)
                return;

            _lastSampleTime = Time.time;

            var f = GetPhoneme();
        
            OnPhonemeChanged(f);
            onPhonemeChanged?.Invoke(f);
        }

        private void OnLocalSample(ArraySegment<float> samples)
        {
            OnDataReceived(samples, 1);
        }

        private void OnReceivedSample(ArraySegment<float> samples)
        {
            OnDataReceived(samples, 1);
        }

        protected override void OnAudioFilterRead(float[] input, int channels)
        {
            if (_purrVoicePlayer)
                return;
            base.OnAudioFilterRead(input, channels);
        }
        
        protected virtual void OnPhonemeChanged(string phoneme)
        {
        }
    }
}
