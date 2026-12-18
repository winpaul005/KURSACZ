using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;

using FMODUnity;
using UnityEngine;

namespace PurrNet.Voice.FMODIntegration
{
    /// <summary>
    /// IVoiceOutput implementation that plays received voice audio through FMOD's low-level API
    /// using a programmer sound with a PCM read callback.
    /// </summary>
    public class FMODVoiceOutput : IVoiceOutput
    {
        private static readonly FMOD.SOUND_PCMREAD_CALLBACK StaticPcmReadCallback = StaticPcmRead;

        public event Action<ArraySegment<float>> onStartPlayingSample;
        public event Action<ArraySegment<float>> onEndPlayingSample;

        public int frequency => _inputSource?.frequency ?? -1;

        /// <summary>
        /// FMOD channel priority. 0 = highest priority (never culled), 256 = lowest.
        /// Set this before calling Start() or change it at runtime via the property.
        /// </summary>
        public int channelPriority
        {
            get => _channelPriority;
            set
            {
                _channelPriority = Mathf.Clamp(value, 0, 256);
                if (_channel.hasHandle())
                    _channel.setPriority(_channelPriority);
            }
        }

        public float volume
        {
            get => _volume;
            set
            {
                _volume = Mathf.Clamp01(value);
                if (_channel.hasHandle())
                    _channel.setVolume(_volume);
            }
        }

        public int decodeBufferMs = 100;
        public int preBufferMs = 200;

        public bool spatialize
        {
            get => _spatialize;
            set
            {
                _spatialize = value;
                ApplySpatialSettings();
            }
        }

        public Transform trackingTransform
        {
            get => _trackingTransform;
            set => _trackingTransform = value;
        }

        public float minDistance
        {
            get => _minDistance;
            set
            {
                _minDistance = Mathf.Max(0f, value);
                if (_maxDistance < _minDistance)
                    _maxDistance = _minDistance;
                ApplySpatialSettings();
            }
        }

        public float maxDistance
        {
            get => _maxDistance;
            set
            {
                _maxDistance = Mathf.Max(_minDistance, value);
                ApplySpatialSettings();
            }
        }

        public VoiceRolloffMode rolloffMode
        {
            get => _rolloffMode;
            set
            {
                _rolloffMode = value;
                ApplySpatialSettings();
            }
        }

        private IAudioInputSource _inputSource;
        private ProcessSamplesDelegate _processSamples;
        private FilterLevel[] _levels;

        private FMOD.System _fmodSystem;
        private FMOD.Sound _sound;
        private FMOD.Channel _channel;
        private int _channelPriority;
        private float _volume = 1f;
        private bool _spatialize = true;
        private Transform _trackingTransform;
        private float _minDistance = 5f;
        private float _maxDistance = 55f;
        private VoiceRolloffMode _rolloffMode = VoiceRolloffMode.InverseTapered;

        private int _outputRate;

        // Written by the main thread, read by FMOD's mixer thread.
        private VoiceRingBuffer _ring;

        private readonly ConcurrentQueue<FilterWorkItem> _filterInputQueue = new();
        private readonly ConcurrentQueue<PendingWrite> _pendingWrites = new();
        private Action _drainFilterQueueCallback;

        // One resampler per thread that resamples; the worker's is reset through the flag when playback restarts.
        private readonly LinearResampler _workerResampler = new LinearResampler();
        private readonly LinearResampler _mainResampler = new LinearResampler();
        private volatile bool _resetWorkerResampler;

        private NetworkManager _tickSource;
        private bool _startedInput;

        private bool _isPlaying;
        private bool _isInitialized;
        private bool _isAttached;
        private volatile bool _isReady;
        private int _desiredLag;

        private GCHandle _selfHandle;

        private float[] _pcmReadBuffer;

        private struct FilterWorkItem
        {
            public float[] buffer;
            public int count;
            public int outRate;
        }

        private struct PendingWrite
        {
            public float[] buffer;
            public int count;
        }

        public void Init(IAudioInputSource inputSource, ProcessSamplesDelegate processSamples = null,
            params FilterLevel[] levels)
        {
            _inputSource = inputSource;
            _processSamples = processSamples;
            _levels = levels;
            _drainFilterQueueCallback = DrainFilterQueue;

            _fmodSystem = FMODUnity.RuntimeManager.CoreSystem;

            _fmodSystem.getSoftwareFormat(out _outputRate, out _, out _);

            int preBufferSamples = _outputRate * preBufferMs / 1000;
            _ring = new VoiceRingBuffer(Math.Max(_outputRate, preBufferSamples * 4));
            _isReady = false;
            _desiredLag = preBufferSamples;

            int decodeBufferSamples = _outputRate * decodeBufferMs / 1000;
            _pcmReadBuffer = new float[decodeBufferSamples];

            _isInitialized = true;
            EnsureTickSubscription();
        }

        private void EnsureTickSubscription()
        {
            if (_tickSource)
                return;

            // No NetworkManager yet (output set up before the network): subscribe when playback starts.
            _tickSource = NetworkManager.main;
            if (_tickSource)
                _tickSource.onTick += OnTick;
        }

        public void Start()
        {
            if (!_isInitialized || _inputSource == null)
                return;

            if (!_inputSource.isRecording)
            {
                if (_inputSource.Start() != StartDeviceResult.Success)
                    return;
                _startedInput = true;
            }

            AttachInput();
        }

        public void Stop()
        {
            if (_inputSource == null)
                return;

            DetachInput();
            // Only an input this output started: a remote player's stream belongs to the voice player.
            if (_startedInput && _inputSource.isRecording)
                _inputSource.Stop();
            _startedInput = false;
        }

        public void AttachInput()
        {
            if (!_isInitialized || _inputSource == null || _isAttached)
                return;

            EnsureTickSubscription();
            _isAttached = true;
            _isPlaying = false;
            _isReady = false;
            _ring.Clear();
            _mainResampler.Reset();
            _resetWorkerResampler = true;
            _currentPitch = 1f;
            _inputSource.onSampleReady += OnSampleReady;
        }

        public void DetachInput()
        {
            if (!_isAttached)
                return;

            _isAttached = false;
            if (_inputSource != null)
                _inputSource.onSampleReady -= OnSampleReady;
            ReleaseFMODSound();

            while (_filterInputQueue.TryDequeue(out var item))
                ArrayPool<float>.Shared.Return(item.buffer);
            while (_pendingWrites.TryDequeue(out var pending))
                ArrayPool<float>.Shared.Return(pending.buffer);

            _isPlaying = false;
            _isReady = false;
            _currentPitch = 1f;
        }

        /// <summary>
        /// Switches to another input. Playback continues from it if it was running; the new input is not started
        /// (whoever owns it starts it).
        /// </summary>
        public void SetInput(IAudioInputSource mic)
        {
            if (mic == null || mic == _inputSource)
                return;

            bool wasAttached = _isAttached;
            DetachInput();

            if (_startedInput && _inputSource != null && _inputSource.isRecording)
                _inputSource.Stop();
            _startedInput = false;

            _inputSource = mic;
            if (wasAttached)
                AttachInput();
        }

        public void HandleAudioFilterRead(float[] data, int channels)
        {
            // Not used for FMOD
        }

        public void Dispose()
        {
            Stop();
            if (_tickSource)
                _tickSource.onTick -= OnTick;
            _tickSource = null;
            _isInitialized = false;
        }

        private void CreateFMODSound()
        {
            var exInfo = new FMOD.CREATESOUNDEXINFO
            {
                cbsize = Marshal.SizeOf<FMOD.CREATESOUNDEXINFO>(),
                numchannels = 1,
                defaultfrequency = _outputRate,
                decodebuffersize = (uint)(_outputRate * decodeBufferMs / 1000),
                length = (uint)(_outputRate * sizeof(float)) * 60,
                format = FMOD.SOUND_FORMAT.PCMFLOAT,
                pcmreadcallback = StaticPcmReadCallback
            };

            var result = _fmodSystem.createSound((string)null,
                FMOD.MODE.OPENUSER | FMOD.MODE.LOOP_NORMAL | FMOD.MODE.CREATESTREAM,
                ref exInfo, out _sound);

            if (result != FMOD.RESULT.OK)
            {
                UnityEngine.Debug.LogError($"[PurrVoice] FMOD createSound failed: {result}");
                return;
            }

            if (!_selfHandle.IsAllocated)
                _selfHandle = GCHandle.Alloc(this, GCHandleType.Normal);

            result = _sound.setUserData(GCHandle.ToIntPtr(_selfHandle));
            if (result != FMOD.RESULT.OK)
            {
                UnityEngine.Debug.LogError($"[PurrVoice] FMOD setUserData failed: {result}");
                _sound.release();
                _sound.clearHandle();
                return;
            }

            result = _fmodSystem.playSound(_sound, default, false, out _channel);
            if (result != FMOD.RESULT.OK)
            {
                UnityEngine.Debug.LogError($"[PurrVoice] FMOD playSound failed: {result}");
                _sound.setUserData(IntPtr.Zero);
                _sound.release();
                _sound.clearHandle();
                return;
            }

            _channel.setPriority(_channelPriority);
            _channel.setVolume(_volume);
            ApplySpatialSettings();
            UpdateTracking();
            _isPlaying = true;
        }

        private void ReleaseFMODSound()
        {
            if (_channel.hasHandle())
            {
                _channel.stop();
                _channel.clearHandle();
            }

            if (_sound.hasHandle())
            {
                _sound.setUserData(IntPtr.Zero);
                _sound.release();
                _sound.clearHandle();
            }

            if (_selfHandle.IsAllocated)
                _selfHandle.Free();
        }

        /// <summary>
        /// FMOD PCM read callback — called on the FMOD mixer thread.
        /// Reads samples from the ring buffer into FMOD's output buffer.
        /// </summary>
        [AOT.MonoPInvokeCallback(typeof(FMOD.SOUND_PCMREAD_CALLBACK))]
        private static FMOD.RESULT StaticPcmRead(IntPtr soundPtr, IntPtr data, uint datalen)
        {
            var sound = new FMOD.Sound(soundPtr);
            var result = sound.getUserData(out var userData);
            if (result != FMOD.RESULT.OK || userData == IntPtr.Zero)
            {
                ClearOutputBuffer(data, datalen);
                return FMOD.RESULT.OK;
            }

            var handle = GCHandle.FromIntPtr(userData);
            if (!(handle.Target is FMODVoiceOutput output))
            {
                ClearOutputBuffer(data, datalen);
                return FMOD.RESULT.OK;
            }

            return output.HandlePcmRead(data, datalen);
        }

        private FMOD.RESULT HandlePcmRead(IntPtr data, uint datalen)
        {
            int sampleCount = (int)(datalen / sizeof(float));
            var ring = _ring;

            if (_pcmReadBuffer == null || _pcmReadBuffer.Length < sampleCount)
                _pcmReadBuffer = new float[sampleCount];

            if (ring == null)
            {
                Array.Clear(_pcmReadBuffer, 0, sampleCount);
                Marshal.Copy(_pcmReadBuffer, 0, data, sampleCount);
                return FMOD.RESULT.OK;
            }

            if (!_isReady)
            {
                if (ring.available < _desiredLag)
                {
                    Array.Clear(_pcmReadBuffer, 0, sampleCount);
                    Marshal.Copy(_pcmReadBuffer, 0, data, sampleCount);
                    return FMOD.RESULT.OK;
                }
                _isReady = true;
            }

            int toRead = ring.Read(_pcmReadBuffer, 0, sampleCount);

            if (toRead < sampleCount)
            {
                const int FADE_OUT = 32;
                int fadeLen = Math.Min(FADE_OUT, toRead);
                for (int i = 0; i < fadeLen; i++)
                    _pcmReadBuffer[toRead - fadeLen + i] *= (fadeLen - i) / (float)(fadeLen + 1);

                for (int i = toRead; i < sampleCount; i++)
                    _pcmReadBuffer[i] = 0f;

                _isReady = false;
            }

            Marshal.Copy(_pcmReadBuffer, 0, data, sampleCount);

            return FMOD.RESULT.OK;
        }

        [ThreadStatic] private static float[] _silenceBuffer;

        private static void ClearOutputBuffer(IntPtr data, uint datalen)
        {
            int sampleCount = (int)(datalen / sizeof(float));
            if (sampleCount <= 0)
                return;

            if (_silenceBuffer == null || _silenceBuffer.Length < sampleCount)
                _silenceBuffer = new float[sampleCount];
            else
                Array.Clear(_silenceBuffer, 0, sampleCount);

            Marshal.Copy(_silenceBuffer, 0, data, sampleCount);
        }

        private void OnSampleReady(ArraySegment<float> data)
        {
            if (!_isAttached) return;

            if (VoiceThreading.IsMultithreadingSupported)
            {
                int count = data.Count;
                var buffer = ArrayPool<float>.Shared.Rent(count);
                Array.Copy(data.Array!, data.Offset, buffer, 0, count);

                _filterInputQueue.Enqueue(new FilterWorkItem
                {
                    buffer = buffer,
                    count = count,
                    outRate = _outputRate
                });
                VoiceThreading.QueueWork(_drainFilterQueueCallback);
            }
            else
            {
                // The input's buffer is shared with its other listeners: process a copy.
                var copy = ArrayPool<float>.Shared.Rent(data.Count);
                try
                {
                    Array.Copy(data.Array!, data.Offset, copy, 0, data.Count);
                    var segment = new ArraySegment<float>(copy, 0, data.Count);
                    onStartPlayingSample?.Invoke(segment);
                    if (_processSamples != null)
                        segment = _processSamples(segment, frequency, _levels);
                    WriteToRingBuffer(segment, frequency);
                    VoicePlaybackMonitor.ReportPlayback(segment, frequency > 0 ? segment.Count / (double)frequency : 0d);
                    onEndPlayingSample?.Invoke(segment);
                }
                finally
                {
                    ArrayPool<float>.Shared.Return(copy);
                }
            }
        }

        private void DrainFilterQueue()
        {
            int inRate = frequency;
            if (_resetWorkerResampler)
            {
                _resetWorkerResampler = false;
                _workerResampler.Reset();
            }

            while (_filterInputQueue.TryDequeue(out var item))
            {
                var segment = new ArraySegment<float>(item.buffer, 0, item.count);
                if (_processSamples != null)
                    segment = _processSamples(segment, inRate, _levels);

                if (inRate > 0 && inRate != item.outRate)
                {
                    var resampled = ArrayPool<float>.Shared.Rent(LinearResampler.MaxOutputCount(segment.Count, inRate, item.outRate));
                    int outCount = _workerResampler.Process(segment.Array, segment.Offset, segment.Count, inRate, item.outRate, resampled);

                    ArrayPool<float>.Shared.Return(item.buffer);
                    _pendingWrites.Enqueue(new PendingWrite { buffer = resampled, count = outCount });
                }
                else
                {
                    _pendingWrites.Enqueue(new PendingWrite { buffer = item.buffer, count = segment.Count });
                }
            }
        }
        
        private const float SOFT_CATCHUP_START_RATIO = 1.1f;
        private const float SOFT_CATCHUP_MAX_RATIO = 1.8f;
        private const float SOFT_CATCHUP_MAX_PITCH = 1.05f;
        private const float HARD_CORRECTION_RATIO = 2.5f;
        private float _currentPitch = 1f;

        private void OnTick(bool asServer)
        {
            DrainPendingWrites();

            if (_isAttached && !_isPlaying)
                TryStartFMODSound();

            if (!_isReady || _ring == null)
                return;

            int available = _ring.available;

            if (_desiredLag <= 0)
                return;

            float lagRatio = available / (float)_desiredLag;

            if (lagRatio > HARD_CORRECTION_RATIO)
            {
                // The mixer thread owns the read position: ask it to jump.
                _ring.KeepLatest(_desiredLag);
                SetCatchupPitch(1f);
                return;
            }

            if (lagRatio > SOFT_CATCHUP_START_RATIO)
            {
                float t = Mathf.Clamp01((lagRatio - SOFT_CATCHUP_START_RATIO) /
                                        (SOFT_CATCHUP_MAX_RATIO - SOFT_CATCHUP_START_RATIO));
                SetCatchupPitch(Mathf.Lerp(1f, SOFT_CATCHUP_MAX_PITCH, t));
            }
            else
            {
                SetCatchupPitch(1f);
            }
        }

        private void SetCatchupPitch(float pitch)
        {
            if (Mathf.Approximately(pitch, _currentPitch))
                return;
            _currentPitch = pitch;
            if (_channel.hasHandle())
                _channel.setPitch(pitch);
        }

        public void UpdateTracking()
        {
            if (!_channel.hasHandle() || !_spatialize)
                return;

            var trackedTransform = _trackingTransform;
            Vector3 position = trackedTransform ? trackedTransform.position : Vector3.zero;
            var fmodPosition = position.ToFMODVector();
            var velocity = new FMOD.VECTOR();
            Check(_channel.set3DAttributes(ref fmodPosition, ref velocity), "set3DAttributes");
        }

        private void DrainPendingWrites()
        {
            while (_pendingWrites.TryDequeue(out var pending))
            {
                var segment = new ArraySegment<float>(pending.buffer, 0, pending.count);
                onStartPlayingSample?.Invoke(segment);
                VoicePlaybackMonitor.ReportPlayback(segment, _outputRate > 0 ? pending.count / (double)_outputRate : 0d);
                WriteToRingBuffer(segment, _outputRate);
                onEndPlayingSample?.Invoke(segment);
                ArrayPool<float>.Shared.Return(pending.buffer);
            }
        }

        private void WriteToRingBuffer(ArraySegment<float> data, int inRate)
        {
            if (_ring == null || data.Count <= 0)
                return;

            if (inRate > 0 && inRate != _outputRate)
            {
                var tmp = ArrayPool<float>.Shared.Rent(LinearResampler.MaxOutputCount(data.Count, inRate, _outputRate));
                try
                {
                    int outCount = _mainResampler.Process(data.Array, data.Offset, data.Count, inRate, _outputRate, tmp);
                    _ring.Write(tmp, 0, outCount);
                }
                finally
                {
                    ArrayPool<float>.Shared.Return(tmp);
                }
            }
            else
            {
                _ring.Write(data.Array!, data.Offset, data.Count);
            }
        }

        private void TryStartFMODSound()
        {
            if (_ring == null || _ring.available < _desiredLag)
                return;

            CreateFMODSound();
        }

        private void ApplySpatialSettings()
        {
            if (!_channel.hasHandle())
                return;

            if (_spatialize)
            {
                Check(_channel.setMode(FMOD.MODE._3D | (FMOD.MODE)_rolloffMode), "setMode(3D)");
                Check(_channel.set3DMinMaxDistance(_minDistance, _maxDistance), "set3DMinMaxDistance");
                return;
            }

            Check(_channel.setMode(FMOD.MODE._2D), "setMode(2D)");
        }

        private static void Check(FMOD.RESULT result, string operation)
        {
            if (result == FMOD.RESULT.OK)
                return;

            Debug.LogWarning($"[PurrVoice] FMOD {operation} failed: {result}");
        }
    }
}
