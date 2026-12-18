using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using PurrNet.Logging;
using Unity.Collections;
using UnityEngine;
using Object = UnityEngine.Object;

namespace PurrNet.Voice
{
    public class StreamedAudioClip : IVoiceOutput
    {
        public AudioSource source;

        public event Action<ArraySegment<float>> onStartPlayingSample;
        public event Action<ArraySegment<float>> onEndPlayingSample;

        private ProcessSamplesDelegate _processSamples;
        private FilterLevel[] _levels;

        public float preBufferSeconds = 0.2f;
        public float bufferCapacitySeconds = 1f;
        public IAudioInputSource inputSource;

        /// <summary>
        /// Whether this output's audio counts as remote voice for <see cref="VoicePlaybackMonitor"/> (and so for
        /// ducking). Turned off for local mic monitoring, so a player's own voice doesn't duck their microphone.
        /// </summary>
        public bool reportsPlayback = true;

        public int frequency => inputSource?.frequency ?? -1;

        private bool _isReady;
        private bool _setupAudioPending;
        private bool _loggedMissingSource;
        private bool _isAttached;
        private bool _isSubscribed;
        private bool _startedInput;
        private bool _isMirror;

        private AudioClip _streamClip;
        private bool _audioSetup;

        private int _clipLen;
        private readonly PlaybackPosition _position = new PlaybackPosition();
        private int _desiredLag;

        private int _criticalLowSamples;
        private NativeArray<float> _writeScratch;
        private NativeArray<float> _zerosScratch;
        private int _scratchFill;

        private NetworkManager _tickSource;

        // Outputs that play the samples this one writes (MultiAudioSourceVoiceProvider), so filters and
        // resampling run once however many speakers there are.
        private readonly List<StreamedAudioClip> _mirrors = new List<StreamedAudioClip>();

#if UNITY_WEBGL && !UNITY_EDITOR
        // Writing into a playing clip is never heard on WebGL, so samples go to Web Audio instead.
        private WebGLVoiceStream _webStream;
#endif

        private struct FilterWorkItem
        {
            public float[] buffer;
            public int count;
            public int outRate;
            public int inRate;
            public int generation;
        }

        private struct PendingWrite
        {
            public float[] buffer;
            public int count;
            public int generation;
        }

        private readonly ConcurrentQueue<FilterWorkItem> _filterInputQueue = new ConcurrentQueue<FilterWorkItem>();
        private readonly ConcurrentQueue<PendingWrite> _pendingWrites = new ConcurrentQueue<PendingWrite>();
        private CoalescedWork _drainFilterQueue;

        // Bumped whenever playback restarts: work queued before that is dropped instead of played late.
        private int _generation;
        private readonly LinearResampler _workerResampler = new LinearResampler();
        private readonly LinearResampler _mainResampler = new LinearResampler();
        private int _workerResamplerGeneration = -1;

        public void Init(IAudioInputSource inputSource, ProcessSamplesDelegate processSamples = null, params FilterLevel[] levels)
        {
            this.inputSource = inputSource;
            _processSamples = processSamples;
            _levels = levels;
            _drainFilterQueue ??= new CoalescedWork(DrainFilterQueue);
            EnsureTickSubscription();
        }

        private void EnsureTickSubscription()
        {
            if (_tickSource)
                return;

            _tickSource = NetworkManager.main;
            if (_tickSource)
                _tickSource.onTick += OnTick;
        }

        public void SetAudioSource(AudioSource source)
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            if (_webStream != null && this.source != source)
            {
                DisposeWebStream();
                _audioSetup = false;
            }
#endif
            if (this.source != source && _streamClip)
            {
                // The new source starts from scratch with a clip of its own.
                DestroyStreamClip();
                _audioSetup = false;
                _isReady = false;
            }

            this.source = source;

            if (source != null && _setupAudioPending)
            {
                _setupAudioPending = false;
                source.loop = true;
                source.playOnAwake = false;
                DropQueuedAudio();
            }
        }

        /// <summary>
        /// Switches to another input. Playback continues from it if it was running. The new input is not started:
        /// whoever owns it (the voice player) starts it.
        /// </summary>
        public void SetInput(IAudioInputSource mic)
        {
            if (mic == null || mic == inputSource)
                return;

            bool wasAttached = _isAttached;
            DetachInput();

            if (_startedInput && inputSource != null && inputSource.isRecording)
                inputSource.Stop();
            _startedInput = false;

            inputSource = mic;

            if (wasAttached)
                AttachInput();
        }

        public void Start()
        {
            if (inputSource == null)
                return;

            if (!inputSource.isRecording)
            {
                if (inputSource.Start() != StartDeviceResult.Success)
                    return;
                _startedInput = true;
            }

            AttachInput();
        }

        public void AttachInput()
        {
            if (inputSource == null || _isAttached) return;
            _isAttached = true;
            SetupAudio();
        }

        public void DetachInput()
        {
            if (inputSource == null || !_isAttached) return;
            _isAttached = false;
            StopAudio();
        }

        public void SetupAudio()
        {
            if (inputSource == null)
                return;

            EnsureTickSubscription();
            _drainFilterQueue ??= new CoalescedWork(DrainFilterQueue);

            if (!_isMirror && !_isSubscribed)
            {
                inputSource.onSampleReady += OnSampleReady;
                _isSubscribed = true;
            }

            if (source != null)
            {
                source.loop = true;
                source.playOnAwake = false;
            }
            else
            {
                _setupAudioPending = true;
            }

            Interlocked.Increment(ref _generation);
            _mainResampler.Reset();
            _isReady = false;
            _audioSetup = false;
        }

        private void EnsureAudioClipCreated()
        {
            if (_audioSetup || frequency <= 0 || source == null) return;
#if UNITY_WEBGL && !UNITY_EDITOR
            _webStream = new WebGLVoiceStream(source, preBufferSeconds, bufferCapacitySeconds);
#else
            CreateStreamClip();
#endif
            _audioSetup = true;
        }

#if UNITY_WEBGL && !UNITY_EDITOR
        private void DisposeWebStream()
        {
            _webStream?.Dispose();
            _webStream = null;
        }
#endif

        private void CreateStreamClip()
        {
            DestroyStreamClip();

            int sr = AudioSettings.outputSampleRate;
            _clipLen = Math.Max(sr, (int)(sr * bufferCapacitySeconds));
            _streamClip = AudioClip.Create("StreamedVoice", _clipLen, 1, sr, false);
            source.clip = _streamClip;
            AudioSettings.GetDSPBufferSize(out int dsp, out int num);
            _desiredLag = (int)Math.Ceiling(preBufferSeconds * sr) + (dsp * num);
            // The pre-buffer and a guard of silence after it must fit in the loop.
            _desiredLag = Math.Min(_desiredLag, _clipLen / 3);

            _criticalLowSamples = Math.Max(sr / 20, dsp * num + sr / 100);
            _position.Reset(_clipLen);

            int scratchSize = Math.Max(_desiredLag * 2, sr / 4);
            DisposeScratch();
            _writeScratch = new NativeArray<float>(scratchSize, Allocator.Persistent, NativeArrayOptions.UninitializedMemory);
            _zerosScratch = new NativeArray<float>(scratchSize, Allocator.Persistent, NativeArrayOptions.ClearMemory);
            _scratchFill = 0;
        }

        private void DestroyStreamClip()
        {
            if (!_streamClip)
            {
                _streamClip = null;
                return;
            }

            if (source && source.clip == _streamClip)
            {
                if (source.isPlaying) source.Stop();
                source.clip = null;
            }

            if (Application.isPlaying)
                Object.Destroy(_streamClip);
            else
                Object.DestroyImmediate(_streamClip);
            _streamClip = null;
        }

        private void DisposeScratch()
        {
            if (_writeScratch.IsCreated) _writeScratch.Dispose();
            if (_zerosScratch.IsCreated) _zerosScratch.Dispose();
        }

        public void Stop()
        {
            if (inputSource == null)
                return;

            DetachInput();
            if (_startedInput && inputSource.isRecording)
                inputSource.Stop();
            _startedInput = false;
        }

        public void Dispose()
        {
            Stop();
            DetachMirror();

            if (_tickSource)
                _tickSource.onTick -= OnTick;
            _tickSource = null;

#if UNITY_WEBGL && !UNITY_EDITOR
            DisposeWebStream();
#endif
            DisposeScratch();
            DestroyStreamClip();
        }

        public void StopAudio()
        {
            if (_isSubscribed && inputSource != null)
                inputSource.onSampleReady -= OnSampleReady;
            _isSubscribed = false;

#if UNITY_WEBGL && !UNITY_EDITOR
            DisposeWebStream();
#endif
            if (source)
            {
                if (source.isPlaying) source.Stop();
                source.pitch = 1f;
            }
            _currentPitch = 1f;

            Interlocked.Increment(ref _generation);
            DropQueuedAudio();
            DisposeScratch();

            _audioSetup = false;
            _isReady = false;
        }

        private void DropQueuedAudio()
        {
            while (_filterInputQueue.TryDequeue(out var item))
                ArrayPool<float>.Shared.Return(item.buffer);
            while (_pendingWrites.TryDequeue(out var pending))
                ArrayPool<float>.Shared.Return(pending.buffer);
        }

        public void HandleAudioFilterRead(float[] data, int channels)
        {
        }

        // ---- Mirrors (MultiAudioSourceVoiceProvider) ----

        /// <summary>
        /// Plays what <paramref name="primary"/> writes, instead of processing the input itself.
        /// </summary>
        internal void AttachAsMirrorOf(StreamedAudioClip primary)
        {
            if (primary == null || primary == this)
                return;

            DetachMirror();
            if (_isAttached)
                DetachInput();

            _isMirror = true;
            inputSource = primary.inputSource;
            primary._mirrors.Add(this);
            _mirrorOf = primary;
            _isAttached = true;
            SetupAudio();
        }

        private StreamedAudioClip _mirrorOf;

        internal void DetachMirror()
        {
            if (!_isMirror)
                return;

            _mirrorOf?._mirrors.Remove(this);
            _mirrorOf = null;
            _isAttached = false;
            StopAudio();
            _isMirror = false;
        }

        private void WriteMirrored(float[] buffer, int count)
        {
            EnsureAudioClipCreated();
            if (!_audioSetup)
                return;

#if UNITY_WEBGL && !UNITY_EDITOR
            _webStream?.Write(new ArraySegment<float>(buffer, 0, count), AudioSettings.outputSampleRate);
#else
            WriteFromBuffer(buffer, 0, count);
            FlushScratch();
#endif
        }

        // ---- Receiving ----

        private void OnSampleReady(ArraySegment<float> data)
        {
            EnsureAudioClipCreated();
            if (!_audioSetup)
                return; // No AudioSource (or rate) yet: nothing could play this, so don't queue it.

            int inRate = frequency;
            int outRate = AudioSettings.outputSampleRate;

            if (VoiceThreading.IsMultithreadingSupported)
            {
                int count = data.Count;
                var buffer = ArrayPool<float>.Shared.Rent(count);
                Array.Copy(data.Array!, data.Offset, buffer, 0, count);

                _filterInputQueue.Enqueue(new FilterWorkItem
                {
                    buffer = buffer,
                    count = count,
                    inRate = inRate,
                    outRate = outRate,
                    generation = Volatile.Read(ref _generation)
                });
                _drainFilterQueue.Schedule();
                return;
            }

            // Single-threaded (WebGL): work on a copy, the input's buffer is shared with other listeners.
            var copy = ArrayPool<float>.Shared.Rent(data.Count);
            try
            {
                Array.Copy(data.Array!, data.Offset, copy, 0, data.Count);
                var segment = new ArraySegment<float>(copy, 0, data.Count);
                onStartPlayingSample?.Invoke(segment);
                if (_processSamples != null) segment = _processSamples(segment, inRate, _levels);
#if UNITY_WEBGL && !UNITY_EDITOR
                _webStream?.Write(segment, inRate);
                for (int i = 0; i < _mirrors.Count; i++)
                    _mirrors[i]._webStream?.Write(segment, inRate);
#else
                WriteResampled(segment, inRate, outRate);
#endif
                if (reportsPlayback)
                    VoicePlaybackMonitor.ReportPlayback(segment, inRate > 0 ? segment.Count / (double)inRate : 0d);
                onEndPlayingSample?.Invoke(segment);
            }
            finally
            {
                ArrayPool<float>.Shared.Return(copy);
            }
        }

        private void WriteResampled(ArraySegment<float> data, int inRate, int outRate)
        {
            if (inRate == outRate || inRate <= 0)
            {
                WriteAndMirror(data.Array!, data.Offset, data.Count);
                return;
            }

            var tmp = ArrayPool<float>.Shared.Rent(LinearResampler.MaxOutputCount(data.Count, inRate, outRate));
            try
            {
                int outCount = _mainResampler.Process(data.Array, data.Offset, data.Count, inRate, outRate, tmp);
                WriteAndMirror(tmp, 0, outCount);
            }
            finally
            {
                ArrayPool<float>.Shared.Return(tmp);
            }
        }

        private void WriteAndMirror(float[] buffer, int offset, int count)
        {
            WriteFromBuffer(buffer, offset, count);
            FlushScratch();

            if (_mirrors.Count == 0)
                return;

            var copy = offset == 0 ? buffer : null;
            if (copy == null)
            {
                copy = ArrayPool<float>.Shared.Rent(count);
                Array.Copy(buffer, offset, copy, 0, count);
            }

            for (int i = 0; i < _mirrors.Count; i++)
                _mirrors[i].WriteMirrored(copy, count);

            if (!ReferenceEquals(copy, buffer))
                ArrayPool<float>.Shared.Return(copy);
        }

        private void DrainFilterQueue()
        {
            while (_filterInputQueue.TryDequeue(out var item))
            {
                int generation = Volatile.Read(ref _generation);
                if (item.generation != generation)
                {
                    ArrayPool<float>.Shared.Return(item.buffer);
                    continue;
                }

                if (_workerResamplerGeneration != generation)
                {
                    _workerResamplerGeneration = generation;
                    _workerResampler.Reset();
                }

                var segment = new ArraySegment<float>(item.buffer, 0, item.count);
                if (_processSamples != null)
                    segment = _processSamples(segment, item.inRate, _levels);

                if (item.inRate > 0 && item.inRate != item.outRate)
                {
                    var resampled = ArrayPool<float>.Shared.Rent(LinearResampler.MaxOutputCount(segment.Count, item.inRate, item.outRate));
                    int outCount = _workerResampler.Process(segment.Array, segment.Offset, segment.Count, item.inRate, item.outRate, resampled);
                    ArrayPool<float>.Shared.Return(item.buffer);
                    _pendingWrites.Enqueue(new PendingWrite { buffer = resampled, count = outCount, generation = item.generation });
                }
                else
                {
                    _pendingWrites.Enqueue(new PendingWrite { buffer = item.buffer, count = segment.Count, generation = item.generation });
                }
            }
        }

        private void DrainPendingWrites()
        {
            int generation = Volatile.Read(ref _generation);
            int outRate = AudioSettings.outputSampleRate;
            bool wrote = false;

            while (_pendingWrites.TryDequeue(out var pending))
            {
                if (pending.generation != generation)
                {
                    ArrayPool<float>.Shared.Return(pending.buffer);
                    continue;
                }

                var segment = new ArraySegment<float>(pending.buffer, 0, pending.count);
                onStartPlayingSample?.Invoke(segment);
                if (reportsPlayback)
                    VoicePlaybackMonitor.ReportPlayback(segment, pending.count / (double)outRate);
                // Gathered in the scratch buffer and handed to the clip in as few SetData calls as possible.
                WriteFromBuffer(pending.buffer, 0, pending.count);
                for (int i = 0; i < _mirrors.Count; i++)
                    _mirrors[i].WriteMirrored(pending.buffer, pending.count);
                onEndPlayingSample?.Invoke(segment);
                ArrayPool<float>.Shared.Return(pending.buffer);
                wrote = true;
            }

            if (wrote)
                FlushScratch();
        }

        private const float SOFT_CATCHUP_START_RATIO = 1.1f;
        private const float SOFT_CATCHUP_MAX_RATIO = 1.8f;
        private const float SOFT_CATCHUP_MAX_PITCH = 1.05f;
        private const float HARD_CORRECTION_RATIO = 2.5f;
        private float _currentPitch = 1f;

        public void OnTick(bool asServer)
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            if (_webStream != null)
            {
                _webStream.Tick();
                return;
            }
#endif
            if (!_audioSetup || _streamClip == null || source == null)
            {
                if (!_pendingWrites.IsEmpty)
                {
                    if (!_loggedMissingSource)
                    {
                        _loggedMissingSource = true;
                        PurrLogger.LogError($"StreamedAudioClip is receiving audio but cannot play it. AudioSource: {(source ? source.name : "null")} | AudioSetup: {_audioSetup} | StreamClip: {(_streamClip != null ? "ok" : "null")} | Frequency: {frequency}");
                    }

                    // Nothing can play it: don't let it pile up.
                    while (_pendingWrites.TryDequeue(out var pending))
                        ArrayPool<float>.Shared.Return(pending.buffer);
                }
                return;
            }

            if (!_isMirror)
                DrainPendingWrites();

            // The source was stopped from outside (disabled, deactivated): buffer again and restart it.
            if (_isReady && !source.isPlaying && source.isActiveAndEnabled)
            {
                _isReady = false;
                SetCatchupPitch(1f);
            }

            int ahead = _position.Ahead(source.timeSamples);

            if (!_isReady)
            {
                if (ahead >= _desiredLag && source.isActiveAndEnabled)
                {
                    int startPos = _position.PositionBehindWriter(_desiredLag);
                    source.timeSamples = startPos;
                    _position.PlayheadMovedTo(startPos);
                    source.Play();
                    _isReady = true;
                }
            }
            else
            {
                if (ahead <= 0)
                {
                    // Playback ran past everything written (a hitch, or a slow tick). It has been playing the
                    // silence guard; carry on writing from where it is now.
                    _position.MoveWriterTo(source.timeSamples);
                    ahead = 0;
                }

                if (ahead < _criticalLowSamples)
                {
                    WriteZeros(_desiredLag - ahead);
                    ahead = _desiredLag;
                }

                ApplyAdaptivePlaybackRate(ahead);
                ahead = _position.Ahead(source.timeSamples);
            }

            WriteSilenceGuard(ahead);
        }

        private void ApplyAdaptivePlaybackRate(int ahead)
        {
            if (_desiredLag <= 0 || source == null)
                return;

            float lagRatio = ahead / (float)_desiredLag;

            if (lagRatio > HARD_CORRECTION_RATIO)
            {
                int startPos = _position.PositionBehindWriter(_desiredLag);
                source.timeSamples = startPos;
                _position.PlayheadMovedTo(startPos);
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
            if (source != null)
                source.pitch = pitch;
        }

        /// <summary>
        /// Clears the stretch after the write head without advancing it, so playback that overtakes the writer
        /// before the next tick plays silence instead of the audio from one loop ago.
        /// </summary>
        private void WriteSilenceGuard(int ahead)
        {
            // Never into audio that is written but not played yet (it sits right behind the write head, and the
            // guard would wrap onto it in a short loop).
            int guard = Math.Min(Math.Min(_desiredLag, _zerosScratch.Length), _clipLen - Math.Max(0, ahead) - 1);
            if (guard <= 0 || !_zerosScratch.IsCreated)
                return;

            _streamClip.SetData(_zerosScratch.GetSubArray(0, guard), _position.writeHead);
        }

        private void WriteZeros(int count)
        {
            FlushScratch();
            int written = 0;
            while (written < count)
            {
                int slice = Math.Min(_zerosScratch.Length, count - written);
                _streamClip.SetData(_zerosScratch.GetSubArray(0, slice), _position.writeHead);
                _position.Wrote(slice);
                written += slice;
            }
        }

        /// <summary>
        /// Adds samples to the scratch buffer; it goes to the clip when full or on <see cref="FlushScratch"/>.
        /// </summary>
        private void WriteFromBuffer(float[] buffer, int srcOffset, int count)
        {
            if (_streamClip == null || !_writeScratch.IsCreated)
                return;

            int written = 0;
            while (written < count)
            {
                int slice = Math.Min(_writeScratch.Length - _scratchFill, count - written);
                NativeArray<float>.Copy(buffer, srcOffset + written, _writeScratch, _scratchFill, slice);
                _scratchFill += slice;
                written += slice;

                if (_scratchFill == _writeScratch.Length)
                    FlushScratch();
            }
        }

        private void FlushScratch()
        {
            if (_scratchFill <= 0 || _streamClip == null || !_writeScratch.IsCreated)
            {
                _scratchFill = 0;
                return;
            }

            _streamClip.SetData(_writeScratch.GetSubArray(0, _scratchFill), _position.writeHead);
            _position.Wrote(_scratchFill);
            _scratchFill = 0;
        }
    }
}
