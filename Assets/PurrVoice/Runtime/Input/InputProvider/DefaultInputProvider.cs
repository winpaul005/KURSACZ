using System;
using UnityEngine;

namespace PurrNet.Voice
{
    public class DefaultInputProvider : InputProvider
    {
        [Tooltip("This decides whether the PurrVoicePlayer will react to changes in the microphone devices. If false, it will not change the microphone when a new one is connected or disconnected.")]
        [SerializeField] private bool _reactToDeviceChanges = true;

        private IAudioInputSource _micDevice;

        public override IAudioInputSource input => _micDevice;
        public override event Action onDeviceChanged;

        public override void Init(PurrVoicePlayer purrVoicePlayer)
        {
            // The list can be empty: WebGL only reports devices once the user grants permission.
            var devices = AudioDevices.devices;
            _micDevice = devices.Count > 0 ? devices[0] : null;
        }

        public override void Cleanup()
        {
            _micDevice?.Stop();
        }

        public override void ChangeInput(IAudioInputSource newInput)
        {
            if (_micDevice == newInput) return;

            Cleanup();
            _micDevice = newInput;
            onDeviceChanged?.Invoke();
        }

        internal override void EnsureInputAvailable()
        {
            if (_micDevice == null || !_reactToDeviceChanges)
                return;

            var devices = AudioDevices.devices;
            for (int i = 0; i < devices.Count; i++)
            {
                if (ReferenceEquals(devices[i], _micDevice))
                    return;
            }

            // The microphone in use was unplugged: fall back to the first one left, if any.
            _micDevice.Stop();
            _micDevice = devices.Count > 0 ? devices[0] : null;
        }

        private void OnEnable()
        {
            if(_reactToDeviceChanges)
                AudioDevices.onDevicesChanged += OnDevicesChanged;
        }

        private void OnDisable()
        {
            AudioDevices.onDevicesChanged -= OnDevicesChanged;
        }

        private void LateUpdate()
        {
            if (Application.platform != RuntimePlatform.WebGLPlayer)
                AudioDevices.QueryDevicesUnity();
        }

        private void OnDevicesChanged()
        {
            if (!this || !gameObject) return;

            onDeviceChanged?.Invoke();
        }
    }
}
