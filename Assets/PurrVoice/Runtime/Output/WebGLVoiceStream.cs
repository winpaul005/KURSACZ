#if UNITY_WEBGL && !UNITY_EDITOR
using System;
using System.Runtime.InteropServices;
using UnityEngine;

namespace PurrNet.Voice
{
    /// <summary>
    /// Plays a voice stream through Web Audio (see PurrVoicePlayback.jslib).
    /// Unity's WebGL audio copies an AudioClip into a Web Audio buffer when it starts playing, so
    /// writing into a playing clip is never heard. The samples go to a dedicated Web Audio node
    /// instead, and the AudioSource only loops a silent carrier clip: the node is wired into that
    /// clip's audio channel so the AudioSource still drives volume, mute, pause and spatialization.
    /// </summary>
    internal sealed class WebGLVoiceStream
    {
        [DllImport("__Internal")]
        private static extern int PurrVoice_PlaybackCreate(float preBufferSeconds, float capacitySeconds, int carrierLength, float carrierMarker);

        [DllImport("__Internal")]
        private static extern void PurrVoice_PlaybackWrite(int id, float[] samples, int offset, int count, int sampleRate);

        [DllImport("__Internal")]
        private static extern int PurrVoice_PlaybackSync(int id, int shouldPlay, float fallbackVolume);

        [DllImport("__Internal")]
        private static extern void PurrVoice_PlaybackDestroy(int id);

        // The carrier's sample count identifies its channel on the JavaScript side.
        private const int CARRIER_MIN_LENGTH = 4096;
        private const int CARRIER_LENGTH_RANGE = 8192;
        private const float CARRIER_MARKER = 1f / (1 << 20);

        private static int _nextCarrier;

        private readonly AudioSource _source;
        private readonly AudioClip _carrier;
        private readonly int _id;
        private bool _wasActive;

        public WebGLVoiceStream(AudioSource source, float preBufferSeconds, float capacitySeconds)
        {
            _source = source;

            int length = CARRIER_MIN_LENGTH + _nextCarrier;
            _nextCarrier = (_nextCarrier + 1) % CARRIER_LENGTH_RANGE;

            int sampleRate = AudioSettings.outputSampleRate;
            if (sampleRate <= 0)
                sampleRate = 48000;

            var samples = new float[length];
            samples[0] = CARRIER_MARKER;

            _carrier = AudioClip.Create("PurrVoiceCarrier", length, 1, sampleRate, false);
            _carrier.SetData(samples, 0);

            _id = PurrVoice_PlaybackCreate(preBufferSeconds, capacitySeconds, length, CARRIER_MARKER);
        }

        public void Write(ArraySegment<float> samples, int sampleRate)
        {
            if (samples.Array == null || samples.Count <= 0 || sampleRate <= 0)
                return;

            PurrVoice_PlaybackWrite(_id, samples.Array, samples.Offset, samples.Count, sampleRate);
        }

        public void Tick()
        {
            if (!_source)
                return;

            bool active = _source.isActiveAndEnabled;
            if (active && !_wasActive)
            {
                _source.clip = _carrier;
                _source.loop = true;
                _source.Play();
            }
            _wasActive = active;

            float fallbackVolume = _source.mute || AudioListener.pause ? 0f : _source.volume * AudioListener.volume;
            PurrVoice_PlaybackSync(_id, active ? 1 : 0, fallbackVolume);
        }

        public void Dispose()
        {
            PurrVoice_PlaybackDestroy(_id);

            if (_source && _source.clip == _carrier)
            {
                _source.Stop();
                _source.clip = null;
            }

            if (_carrier)
                UnityEngine.Object.Destroy(_carrier);
        }
    }
}
#endif
