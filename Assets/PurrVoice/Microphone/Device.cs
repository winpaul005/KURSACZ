using System;
using UnityEngine;

namespace PurrNet.Voice
{
    public class Device : IAudioInputSource
    {
        public DeviceID device { get; }

        public bool isRecording { get; private set; }

        public event Action<bool> onRecordingChanged;

        public event Action<ArraySegment<float>> onSampleReady;

        float[] _buffer = new float[1024];

        private int _frequency = 48000;
        private int _startCount;

        public int frequency => _frequency;

        public Device(DeviceID device)
        {
            this.device = device;
        }

        public override string ToString()
        {
            return device.ToString();
        }

        public StartDeviceResult Start()
        {
            if (!AudioDevices.IsValidDevice(device))
                return StartDeviceResult.DeviceNotFound;

            if (!AudioDevices.hasPermission)
                return StartDeviceResult.NoPermission;

            if (isRecording)
            {
                _startCount++;
                return StartDeviceResult.AlreadyRecording;
            }

            if (Application.platform == RuntimePlatform.WebGLPlayer)
            {
                StartWebGL();
            }
            else
            {
                // The device can fail to open (in use elsewhere, unplugged since the list was read): only call it
                // recording once it actually is, so the next Start tries again instead of counting a reference.
                if (!StartUnity())
                    return StartDeviceResult.DeviceNotFound;
                AudioDevices.onUpdate += UpdateUnity;
            }

            _startCount = 1;
            isRecording = true;
            AudioDevices.onPermissionChanged += PermissionsChanged;
            AudioDevices.onDevicesChanged += DevicesChanged;
            onRecordingChanged?.Invoke(true);

            return StartDeviceResult.Success;
        }

        public void Stop()
        {
            if (!isRecording)
                return;

            if (_startCount > 1)
            {
                _startCount--;
                return;
            }

            _startCount = 0;
            isRecording = false;
            onRecordingChanged?.Invoke(false);

            AudioDevices.onPermissionChanged -= PermissionsChanged;
            AudioDevices.onDevicesChanged -= DevicesChanged;

            if (Application.platform == RuntimePlatform.WebGLPlayer)
            {
                StopWebGL();
            }
            else
            {
                AudioDevices.onUpdate -= UpdateUnity;
                StopUnity();
            }
        }

        internal void ForceStop()
        {
            _startCount = 1;
            Stop();
        }

        private void DevicesChanged()
        {
            bool valid = AudioDevices.IsValidDevice(device);

            switch (valid)
            {
                case false when isRecording:
                    ForceStop();
                    break;
                case true when !isRecording:
                    Start();
                    break;
            }
        }

        private void PermissionsChanged(bool hasPerms)
        {
            switch (hasPerms)
            {
                case false when isRecording:
                    ForceStop();
                    break;
                case true when !isRecording:
                    Start();
                    break;
            }
        }

        private AudioClip _clip;
        private int _lastSamplePos;

        private bool StartUnity()
        {
#if !UNITY_WEBGL || UNITY_EDITOR
            Microphone.GetDeviceCaps(device.id, out int minFreq, out int maxFreq);

            if (minFreq != 0 && maxFreq != 0)
                _frequency = Mathf.Clamp(_frequency, minFreq, maxFreq);

            _clip = Microphone.Start(device.id, true, 10, _frequency);
            _lastSamplePos = 0;
            if (!_clip)
            {
                Debug.LogWarning($"[PurrVoice] Microphone '{device}' could not be opened.");
                return false;
            }

            // Some devices record at another rate than asked for: what the clip holds is what we get.
            if (_clip.frequency > 0)
                _frequency = _clip.frequency;
#endif
            return true;
        }

        private void UpdateUnity()
        {
#if !UNITY_WEBGL || UNITY_EDITOR
            if (!_clip)
                return;

            int currentSamplePos = Microphone.GetPosition(device.id);
            int totalSamples = _clip.samples;

            if (currentSamplePos < _lastSamplePos)
            {
                // Buffer wrapped: read from last to end, then 0 to current
                ReadClip(_lastSamplePos, totalSamples - _lastSamplePos);
                ReadClip(0, currentSamplePos);
            }
            else
            {
                ReadClip(_lastSamplePos, currentSamplePos - _lastSamplePos);
            }

            _lastSamplePos = currentSamplePos;
#endif
        }

        /// <summary>
        /// Hands <paramref name="count"/> recorded samples from <paramref name="position"/> to the listeners.
        /// <see cref="AudioClip.GetData(float[], int)"/> always fills the whole array, so it reads into a buffer of
        /// a fixed size, chunk by chunk, instead of one that grows after a hitch and is then read in full each frame.
        /// </summary>
        private void ReadClip(int position, int count)
        {
            while (count > 0)
            {
                int chunk = Math.Min(count, _buffer.Length);
                _clip.GetData(_buffer, position);
                onSampleReady?.Invoke(new ArraySegment<float>(_buffer, 0, chunk));
                position += chunk;
                count -= chunk;
            }
        }

        private void StopUnity()
        {
#if !UNITY_WEBGL || UNITY_EDITOR
            if (_clip)
            {
                Microphone.End(device.id);
                _clip = null;
            }
#endif
        }

        private void StartWebGL()
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            AudioDevices.PurrVoice_StartRecording(device.id, 24000, AudioDevices.OnWebGLMicSamples);
#endif
        }

        private void StopWebGL()
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            AudioDevices.PurrVoice_StopRecording(device.id);
#endif
        }

        internal void ReceivedWebGLFrequency(int frequency)
        {
            _frequency = frequency;
        }

        internal void ReceivedWebGLSamples(ArraySegment<float> arraySegment)
        {
            onSampleReady?.Invoke(arraySegment);
        }
    }
}
