using System;
using System.Buffers;
using System.Collections.Generic;
using System.Linq;
using PurrNet.Transports;
using UnityEngine;

#if PURR_PIPES
using PurrNet.Pipes;
#endif

namespace PurrNet.Voice
{
    [Serializable]
    public partial class NetworkAudioModule : NetworkModule, IAudioInputSource
    {
#if PURR_PIPES
        [SerializeField] private NetworkPipe _pipe;
#endif
        private float[] _chunkBuffer;
        private float[] _decodeBuffer;
        private byte[] _encodeBuffer;
        private byte[] _rawSendBuffer;
        private int _chunkSize;
        private int _bufferPos;
        private readonly SyncVar<int> _frequency = new(-1, ownerAuth:true);
        private IAudioCodec _codec;

        private int _micFrequency;
        private readonly LinearResampler _resampler = new LinearResampler();
        private readonly SilenceSuppressor _silenceSuppressor = new SilenceSuppressor();

        private const byte FLAG_RESUME = 0x01;
        private const byte FLAG_SEQUENCED = 0x80;
        private const int SEQUENCED_HEADER_SIZE = 5;
        private byte[] _wireBuffer;
        private uint _nextSequence;
        private uint _lastReceivedSequence;
        private bool _hasReceivedSequence;

        private void EnsureWireBuffer(int neededLen)
        {
            if (_wireBuffer == null || _wireBuffer.Length < neededLen)
                _wireBuffer = new byte[Math.Max(neededLen, 256)];
        }

        internal void SetSilenceSuppression(SilenceSuppressionSettings s)
        {
            _silenceSuppressor.settings = s;
            _silenceSuppressor.Reset();
        }

        public IAudioCodec codec => _codec;
        public int chunkSize => _chunkSize;
        public int micFrequency => _micFrequency;

        public event Action<int> OnFrequencyChanged
        {
            add => _frequency.onChanged += value;
            remove => _frequency.onChanged -= value;
        }

        public int frequency => _frequency;

        public bool isRecording { get; private set; }

        public event Action<ArraySegment<float>> onSampleReady;

        private const int MAX_CHUNK_SIZE_BYTES = VoiceRelayLimiter.MaxPacketBytes;


        public NetworkAudioModule()
        {
            _frequency.onChanged += OnFrequencySet;
        }

        public void SetCodec(IAudioCodec codec)
        {
            ReleaseCodec(_codec);
            _codec = codec;
            _incompatibleCodec = false;
            _hasReceivedSequence = false;

            _silenceSuppressor.Reset();

            if (_frequency.value > 0)
                OnFrequencySet(_frequency.value);
        }

#if PURR_PIPES
        public override void OnEarlySpawn()
        {
            if (_pipe)
                _pipe.onDataReceivedUntyped += OnPipeData;
        }

        public override void OnDespawned()
        {
            if (_pipe)
                _pipe.onDataReceivedUntyped -= OnPipeData;
        }
#endif

        // The frequency SyncVar is owner-authoritative and nothing limits how often it changes, so each of these
        // is logged once per voice player instead of once per change.
        private bool _loggedInvalidFrequency;
        private bool _loggedCodecRateMismatch;
        private bool _loggedIncompatibleCodec;

        internal void OnFrequencySet(int newFreq)
        {
            if (!VoiceServerChecks.IsValidStreamFrequency(newFreq))
            {
                if (!_loggedInvalidFrequency)
                {
                    _loggedInvalidFrequency = true;
                    Debug.LogWarning($"[PurrVoice] Ignoring invalid network frequency ({newFreq}) for '{(parent ? parent.name : "<no parent>")}'. " +
                                     "Further invalid frequencies from this voice player are ignored without a log.", parent);
                }
                return;
            }

            _incompatibleCodec = false;
            if (_codec != null && _codec.TargetSampleRate != newFreq)
            {
                if (_codec is OpusCodec)
                {
                    // Opus decodes any of its rates, so follow the stream with a fresh Opus decoder.
                    if (!_loggedCodecRateMismatch)
                    {
                        _loggedCodecRateMismatch = true;
                        Debug.LogWarning($"[PurrVoice] Codec target rate ({_codec.TargetSampleRate}) does not match network frequency ({newFreq}). " +
                                         $"Recreating the Opus codec at the stream's rate (logged once per voice player).", parent);
                    }

                    int frameSize = newFreq / 50;
                    OpusCodec recreated;
                    try
                    {
                        recreated = new OpusCodec(newFreq, 1, frameSize);
                    }
                    catch (Exception e)
                    {
                        Debug.LogError($"[PurrVoice] Failed to recreate codec at {newFreq} Hz; keeping the existing codec. {e.Message}", parent);
                        return;
                    }

                    ReleaseCodec(_codec);
                    _codec = recreated;
                    _hasReceivedSequence = false;
                }
                else
                {
                    // A custom codec can't be rebuilt from here, and Opus can't decode its packets: refuse the stream.
                    _incompatibleCodec = true;
                    if (!_loggedIncompatibleCodec)
                    {
                        _loggedIncompatibleCodec = true;
                        Debug.LogError($"[PurrVoice] The stream for '{(parent ? parent.name : "<no parent>")}' is {newFreq} Hz but its codec " +
                                   $"{_codec.GetType().Name} runs at {_codec.TargetSampleRate} Hz. Voice from it is dropped until they match: " +
                                   "give every peer the same codec settings on this voice player.", parent);
                    }
                }
            }

            _chunkSize = newFreq / 50;
            _chunkBuffer = new float[_chunkSize];
            _decodeBuffer = new float[_chunkSize];

            if (_codec != null)
            {
                _encodeBuffer = new byte[OpusCodec.MaxEncodedBytes];
            }
            else
            {
                _rawSendBuffer = new byte[_chunkSize * RawPcm16.BytesPerSample];
            }

            _bufferPos = 0;
        }

        public void SetFrequency(int micFrequency)
        {
            if (!isController)
            {
                Debug.LogError($"Only the controller can set the frequency. Current controller: {owner}, current player: {localPlayer}");
                return;
            }

            _micFrequency = micFrequency;
            _resampler.Reset();

            if (_codec != null)
                _frequency.value = _codec.TargetSampleRate;
            else
                // Resampled into the range every receiver accepts: down above 16 kHz, up below 8 kHz.
                _frequency.value = Math.Max(VoiceServerChecks.MinStreamFrequency, Math.Min(micFrequency, RawPcm16.MaxFrequency));
        }

        public void SendAudioChunk(ArraySegment<float> segment)
        {
            // No chunk buffer yet means no valid stream rate was ever applied.
            if (!isOwner || _frequency.value < 0 || _chunkBuffer == null || _chunkBuffer.Length <= 0) return;
            if (_codec != null && _codec.TargetSampleRate <= 0) return;

            int targetRate = _frequency.value;

            if (_micFrequency > 0 && _micFrequency != targetRate)
            {
                var resampled = ArrayPool<float>.Shared.Rent(LinearResampler.MaxOutputCount(segment.Count, _micFrequency, targetRate));
                try
                {
                    int outCount = _resampler.Process(segment.Array, segment.Offset, segment.Count, _micFrequency, targetRate, resampled);
                    SendAudioChunkInternal(new ArraySegment<float>(resampled, 0, outCount));
                }
                finally
                {
                    ArrayPool<float>.Shared.Return(resampled);
                }
            }
            else
            {
                SendAudioChunkInternal(segment);
            }
        }

        private void SendAudioChunkInternal(ArraySegment<float> segment)
        {
            int offset = 0;
            while (offset < segment.Count)
            {
                int remaining = _chunkSize - _bufferPos;
                int copy = Math.Min(remaining, segment.Count - offset);
                if (copy <= 0) break;
                Array.Copy(segment.Array!, segment.Offset + offset, _chunkBuffer, _bufferPos, copy);
                _bufferPos += copy;
                offset += copy;

                if (_bufferPos == _chunkSize)
                {
                    if (!_silenceSuppressor.ShouldSend(_chunkBuffer, 0, _chunkSize, out bool resuming))
                    {
                        _bufferPos = 0;
                        continue;
                    }

                    (parent as PurrVoicePlayer)?.DebugNetworkSentData(_chunkBuffer);

                    if (_codec != null)
                    {
                        int encodedLen;
                        try
                        {
                            if (resuming)
                                _codec.ResetEncoderState();

                            encodedLen = _codec.Encode(_chunkBuffer, 0, _chunkSize, _encodeBuffer);
                        }
                        catch (Exception e)
                        {
                            Debug.LogException(e, parent);
                            _silenceSuppressor.Reset();
                            _bufferPos = 0;
                            continue;
                        }

                        if (encodedLen > 0)
                        {
                            SendPayload(_encodeBuffer, 0, encodedLen, resuming, true,
                                _chunkBuffer, 0, _chunkSize);
                        }
                    }
                    else
                    {
                        int rawLen = RawPcm16.Write(_chunkBuffer, 0, _chunkSize, _rawSendBuffer, 0);
                        SendPayload(_rawSendBuffer, 0, rawLen, resuming, false,
                            _chunkBuffer, 0, _chunkSize);
                    }

                    _bufferPos = 0;
                }
            }
        }

        /// <summary>
        /// Forgets the partial frame and resampler state of the main-thread send path, and flags the next frame
        /// as a resume. Call when audio queued for sending is thrown away (mute, microphone change).
        /// </summary>
        internal void ResetSendState()
        {
            _bufferPos = 0;
            _resampler.Reset();
            _silenceSuppressor.Reset();
        }

        public bool SendPreEncoded(byte[] data, int offset, int length, bool resume)
        {
            if (!isOwner || length <= 0)
                return false;

            SendPayload(data, offset, length, resume, _codec != null, null, 0, 0);
            return true;
        }

        private bool _loggedOversizedPacket;

        private void SendPayload(byte[] data, int offset, int length, bool resume, bool encoded,
            float[] samples, int sampleOffset, int sampleCount)
        {
            if (length + SEQUENCED_HEADER_SIZE > MAX_CHUNK_SIZE_BYTES)
            {
                // Receivers parse every packet on its own, so a split frame can't be decoded, and the relay
                // refuses packets this big anyway. Drop it and say why.
                if (!_loggedOversizedPacket)
                {
                    _loggedOversizedPacket = true;
                    Debug.LogError($"[PurrVoice] A {length}-byte voice frame doesn't fit one {MAX_CHUNK_SIZE_BYTES}-byte packet, " +
                                   "so it isn't sent. Lower the codec's bitrate.", parent);
                }
                return;
            }

            uint sequence = _nextSequence++;
            byte flags = (byte)(FLAG_SEQUENCED | (resume ? FLAG_RESUME : 0));
            int wireLen = length + SEQUENCED_HEADER_SIZE;
            EnsureWireBuffer(wireLen);
            _wireBuffer[0] = flags;
            VoiceDiagnosticWire.WriteUInt32(_wireBuffer, 1, sequence);

            if (!ReferenceEquals(data, _wireBuffer) || offset != SEQUENCED_HEADER_SIZE)
                Buffer.BlockCopy(data, offset, _wireBuffer, SEQUENCED_HEADER_SIZE, length);

            _diagnosticCapture.RecordSent(data, offset, length, sequence, flags,
                encoded, samples, sampleOffset, sampleCount);
            BroadcastWire(_wireBuffer, wireLen);
        }

        private void BroadcastWire(byte[] wire, int wireLen)
        {
            var data = new ByteData(wire, 0, wireLen);
#if PURR_PIPES
            if (_pipe)
                _pipe.Broadcast(data, Channel.Unreliable);
            else RpcSendAudio(data);
#else
            RpcSendAudio(data);
#endif
        }

#if PURR_PIPES
        private bool _loggedRejectedPipeSender;
        private bool _loggedPipeLimit;
        private readonly VoiceRelayLimiter _pipeLimiter = new VoiceRelayLimiter();

        private void OnPipeData(PlayerID player, ByteData encoded)
        {
            // The pipe delivers whatever any peer broadcasts on it; only this voice player's owner speaks through it.
            _pipeLimiter.bytesPerSecond = VoiceRelayLimiter.BudgetFor((parent as PurrVoicePlayer)?.codecSettings, _frequency.value);
            switch (VoiceServerChecks.CheckPipeAudio(owner, player, encoded.length, _pipeLimiter, Time.realtimeSinceStartupAsDouble))
            {
                case PipeAudioVerdict.WrongSender:
                    if (!_loggedRejectedPipeSender)
                    {
                        _loggedRejectedPipeSender = true;
                        Debug.LogWarning($"[PurrVoice] Ignored pipe audio from {player}; this voice player's owner is {VoiceServerChecks.DescribeOwner(owner)}.", parent);
                    }
                    return;
                case PipeAudioVerdict.OverLimit:
                    if (!_loggedPipeLimit)
                    {
                        _loggedPipeLimit = true;
                        Debug.LogWarning($"[PurrVoice] Pipe voice from {player} is over the voice limit " +
                                         $"({_pipeLimiter.bytesPerSecond} bytes/s, {VoiceRelayLimiter.MaxPacketsPerSecond} packets/s); dropping the excess.", parent);
                    }
                    return;
            }

            ReceiveAudioEncoded(encoded);
        }
#endif

        private bool _loggedRejectedAudioSender;
        private readonly VoiceRelayLimiter _relayLimiter = new VoiceRelayLimiter();
        private bool _loggedRelayLimit;
        private int _droppedByRelayLimit;

        /// <summary>
        /// Voice packets the server dropped because the owner sent more than the relay limit allows.
        /// Only counts on the server.
        /// </summary>
        public int droppedByRelayLimitCount => _droppedByRelayLimit;

        [ServerRpc(channel: Channel.Unreliable, requireOwnership: false)]
        private void RpcSendAudio(ByteData encoded, RPCInfo info = default)
        {
            if (encoded.data == null || encoded.length <= 0)
                return;

            if (!VoiceServerChecks.IsAcceptedAudioSender(owner, info.sender))
            {
                if (!_loggedRejectedAudioSender)
                {
                    _loggedRejectedAudioSender = true;
                    Debug.LogWarning($"[PurrVoice] Rejected audio from {info.sender}; current owner is {VoiceServerChecks.DescribeOwner(owner)}.", parent);
                }
                return;
            }

            _relayLimiter.bytesPerSecond = VoiceRelayLimiter.BudgetFor((parent as PurrVoicePlayer)?.codecSettings, _frequency.value);
            if (!_relayLimiter.TryConsume(encoded.length, Time.realtimeSinceStartupAsDouble))
            {
                _droppedByRelayLimit++;
                if (!_loggedRelayLimit)
                {
                    _loggedRelayLimit = true;
                    Debug.LogWarning($"[PurrVoice] Voice from {info.sender} is over the relay limit " +
                                     $"({_relayLimiter.bytesPerSecond} bytes/s, {VoiceRelayLimiter.MaxPacketsPerSecond} packets/s); dropping the excess.", parent);
                }
                return;
            }

            // Observers are the connected players that can see this voice player, so relay to them directly.
            var targets = observers;
            for (var i = 0; i < targets.Count; i++)
            {
                var player = targets[i];
                if (owner == player) continue;

                if (player == localPlayer)
                {
                    if (_codec != null || _decodeBuffer != null)
                        ReceiveAudioEncoded(encoded);
                    continue;
                }

                TargetReceiveAudio(player, encoded);
            }
        }

        [TargetRpc(channel: Channel.Unreliable)]
        private void TargetReceiveAudio(PlayerID player, ByteData encoded)
        {
            ReceiveAudioEncoded(encoded);
        }

        private bool _loggedNullCodecWarning;
        private int _receivedPackets;
        private int _decodedPackets;
        private int _droppedBeforeReady;
        private bool _loggedDropBeforeReady;
        private bool _loggedFirstDecode;

        /// <summary>
        /// Voice packets received from the network for this stream, before decoding.
        /// </summary>
        public int receivedPacketCount => _receivedPackets;

        /// <summary>
        /// Voice packets decoded into samples for this stream.
        /// </summary>
        public int decodedPacketCount => _decodedPackets;

        /// <summary>
        /// Voice packets dropped because they arrived before the stream frequency was known.
        /// </summary>
        public int droppedBeforeReadyCount => _droppedBeforeReady;

        /// <summary>
        /// Voice packets this stream's owner has sent.
        /// </summary>
        internal int sentPacketCount => (int)_nextSequence;

        private int _decodeErrors;
        private int _droppedLate;
        private int _concealedFrames;
        private bool _incompatibleCodec;
        private bool _loggedDecodeError;
        private bool _loggedIncompatibleDrop;

        /// <summary>
        /// Most lost frames in a row filled in with a concealed (or FEC-recovered) frame. Longer gaps stay silent.
        /// </summary>
        private const int MAX_CONCEALED_FRAMES = 3;

        /// <summary>
        /// A packet this many frames or fewer behind the newest one is late; further back, the sender restarted.
        /// </summary>
        private const uint LATE_WINDOW_FRAMES = 64;

        /// <summary>
        /// Received packets the codec failed to decode. They are dropped and the decoder is reset.
        /// </summary>
        public int decodeErrorCount => _decodeErrors;

        /// <summary>
        /// Received packets dropped because they were duplicates or arrived after a newer packet was played.
        /// </summary>
        public int droppedLateCount => _droppedLate;

        /// <summary>
        /// Lost frames filled in by the codec's loss concealment (or recovered from Opus FEC data).
        /// </summary>
        public int concealedFrameCount => _concealedFrames;

        /// <summary>
        /// Packets that never arrived: gaps in the sequence (a sender restart is not counted).
        /// </summary>
        public int lostPacketCount => _lostPackets;

        private int _lostPackets;

        // A forward jump longer than this (5 s of frames) is a sender that started counting again, not loss.
        private const int MAX_COUNTED_LOSS_GAP = 250;

        internal void ReceiveAudioEncoded(ByteData encoded)
        {
            if (encoded.data == null || encoded.length < 1 || encoded.length > MAX_CHUNK_SIZE_BYTES)
                return;

            _receivedPackets++;

            if (_decodeBuffer == null)
            {
                _droppedBeforeReady++;
                if (!_loggedDropBeforeReady)
                {
                    _loggedDropBeforeReady = true;
                    Debug.Log($"[PurrVoice] Voice data for '{(parent ? parent.name : "<no parent>")}' arrived before its stream frequency was known (frequency SyncVar = {_frequency.value}); dropping until it arrives.", parent);
                }
                return;
            }

            byte flags = encoded.data[encoded.offset];
            bool resetRequested = (flags & FLAG_RESUME) != 0;
            bool sequenced = (flags & FLAG_SEQUENCED) != 0;
            int headerSize = sequenced ? SEQUENCED_HEADER_SIZE : 1;
            if (encoded.length < headerSize)
                return;

            uint sequence = sequenced ? VoiceDiagnosticWire.ReadUInt32(encoded.data, encoded.offset + 1) : 0;
            VoiceDiagnosticDelivery delivery = ResolveDelivery(sequenced, sequence, out int missingBefore);
            int payloadOffset = encoded.offset + headerSize;
            int payloadLen = encoded.length - headerSize;

            if (payloadLen <= 0)
                return;

            if (delivery == VoiceDiagnosticDelivery.Duplicate || delivery == VoiceDiagnosticDelivery.OutOfOrder)
            {
                // The decoder is stateful and playback has moved on: an old frame would only add a glitch.
                _droppedLate++;
                _diagnosticCapture.RecordReceived(encoded.data, payloadOffset, payloadLen, sequence, flags,
                    delivery, missingBefore, _codec != null, null, 0, 0);
                return;
            }

            if (_codec != null)
            {
                if (_incompatibleCodec)
                {
                    if (!_loggedIncompatibleDrop)
                    {
                        _loggedIncompatibleDrop = true;
                        Debug.LogWarning($"[PurrVoice] Dropping voice for '{(parent ? parent.name : "<no parent>")}': its codec doesn't match the stream rate.", parent);
                    }
                    return;
                }

                try
                {
                    if (resetRequested)
                        _codec.ResetDecoderState();
                    else if (delivery == VoiceDiagnosticDelivery.Gap && missingBefore <= MAX_CONCEALED_FRAMES &&
                             _codec is IAudioLossConcealment concealment)
                        ConcealLostFrames(concealment, missingBefore, encoded.data, payloadOffset, payloadLen);

                    int sampleCount = _codec.Decode(encoded.data, payloadOffset, payloadLen, _decodeBuffer);
                    NoteDecoded();
                    _diagnosticCapture.RecordReceived(encoded.data, payloadOffset, payloadLen, sequence, flags,
                        delivery, missingBefore, true, _decodeBuffer, 0, sampleCount);
                    EmitDecoded(sampleCount);
                }
                catch (Exception e)
                {
                    OnDecodeFailed(e);
                }

                return;
            }

            if (!_loggedNullCodecWarning && _frequency.value > 0)
            {
                _loggedNullCodecWarning = true;
                Debug.Log($"[PurrVoice] Receiving raw PCM audio (no codec). Frequency: {_frequency.value}");
            }

            // Raw voice is one whole 20 ms frame of 16-bit samples per packet. Any other size comes from a peer on
            // another wire format (PurrVoice before 16-bit raw sent floats): playing it would be loud noise.
            int rawSamples = payloadLen / RawPcm16.BytesPerSample;
            if (payloadLen % RawPcm16.BytesPerSample != 0 || rawSamples != _chunkSize || rawSamples > _decodeBuffer.Length)
            {
                _droppedMalformedRaw++;
                if (!_loggedMalformedRaw)
                {
                    _loggedMalformedRaw = true;
                    Debug.LogWarning($"[PurrVoice] Dropping raw voice for '{(parent ? parent.name : "<no parent>")}': a {payloadLen}-byte frame " +
                                     $"isn't {_chunkSize} 16-bit samples at {_frequency.value} Hz. Do all peers run the same PurrVoice version?", parent);
                }
                return;
            }

            RawPcm16.Read(encoded.data, payloadOffset, rawSamples, _decodeBuffer, 0);
            NoteDecoded();
            _diagnosticCapture.RecordReceived(encoded.data, payloadOffset, payloadLen, sequence, flags,
                delivery, missingBefore, false, _decodeBuffer, 0, rawSamples);
            EmitDecoded(rawSamples);
        }

        private int _droppedMalformedRaw;
        private bool _loggedMalformedRaw;

        /// <summary>
        /// Raw (codec-free) voice packets dropped because they weren't one frame of 16-bit samples.
        /// </summary>
        public int droppedMalformedRawCount => _droppedMalformedRaw;

        private void ConcealLostFrames(IAudioLossConcealment concealment, int missing, byte[] next, int nextOffset, int nextLength)
        {
            for (int i = 0; i < missing; i++)
            {
                // The packet that arrived carries FEC data for the frame just before it.
                bool last = i == missing - 1;
                int samples = last
                    ? concealment.DecodeMissing(next, nextOffset, nextLength, _decodeBuffer)
                    : concealment.DecodeMissing(null, 0, 0, _decodeBuffer);
                if (samples <= 0)
                    continue;

                _concealedFrames++;
                EmitDecoded(samples);
            }
        }

        private void EmitDecoded(int sampleCount)
        {
            if (sampleCount <= 0)
                return;

            var segment = new ArraySegment<float>(_decodeBuffer, 0, sampleCount);
            (parent as PurrVoicePlayer)?.DebugReceived(segment);
            onSampleReady?.Invoke(segment);
        }

        private void OnDecodeFailed(Exception e)
        {
            _decodeErrors++;
            if (!_loggedDecodeError)
            {
                _loggedDecodeError = true;
                Debug.LogWarning($"[PurrVoice] Dropped a voice packet for '{(parent ? parent.name : "<no parent>")}' that failed to decode " +
                                 $"(further failures are only counted in decodeErrorCount): {e.Message}", parent);
            }

            try
            {
                _codec?.ResetDecoderState();
            }
            catch (Exception resetError)
            {
                Debug.LogException(resetError, parent);
            }
        }

        private void NoteDecoded()
        {
            _decodedPackets++;
            if (_loggedFirstDecode)
                return;

            _loggedFirstDecode = true;
            string dropped = _droppedBeforeReady > 0 ? $" after dropping {_droppedBeforeReady} early packet(s)" : string.Empty;
            Debug.Log($"[PurrVoice] Decoding voice for '{(parent ? parent.name : "<no parent>")}' at {_frequency.value} Hz{dropped}.", parent);
        }

        private VoiceDiagnosticDelivery ResolveDelivery(bool sequenced, uint sequence, out int missingBefore)
        {
            missingBefore = 0;
            if (!sequenced)
                return VoiceDiagnosticDelivery.Unsequenced;

            if (!_hasReceivedSequence)
            {
                _hasReceivedSequence = true;
                _lastReceivedSequence = sequence;
                return VoiceDiagnosticDelivery.First;
            }

            uint delta = sequence - _lastReceivedSequence;
            if (delta == 0)
                return VoiceDiagnosticDelivery.Duplicate;

            if (delta < 0x80000000u)
            {
                _lastReceivedSequence = sequence;
                missingBefore = (int)Math.Min(delta - 1, int.MaxValue);
                if (missingBefore > 0 && missingBefore <= MAX_COUNTED_LOSS_GAP)
                    _lostPackets += missingBefore;
                return missingBefore > 0 ? VoiceDiagnosticDelivery.Gap : VoiceDiagnosticDelivery.InOrder;
            }

            if (_lastReceivedSequence - sequence <= LATE_WINDOW_FRAMES)
                return VoiceDiagnosticDelivery.OutOfOrder;

            // Far behind: the sender started counting again (a new owner or a respawn). Follow the new stream.
            _lastReceivedSequence = sequence;
            return VoiceDiagnosticDelivery.First;
        }

        public StartDeviceResult Start()
        {
            isRecording = true;
            return StartDeviceResult.Success;
        }

        public void Stop()
        {
            isRecording = false;
            _silenceSuppressor.Reset();
        }

        public void DisposeCodec()
        {
            ReleaseCodec(_codec);
            _codec = null;
        }

        /// <summary>
        /// Disposes a codec the worker thread may still be encoding with, once the work queued so far is done.
        /// </summary>
        private static void ReleaseCodec(IAudioCodec codec)
        {
            if (codec == null)
                return;

            VoiceThreading.RunAfterQueuedWork(codec.Dispose);
        }

        /// <summary>
        /// Forgets the incoming stream: the next packet starts a new one. Call when the stream's owner changes.
        /// </summary>
        internal void ResetReceiveState()
        {
            _hasReceivedSequence = false;
            try
            {
                _codec?.ResetDecoderState();
            }
            catch (Exception e)
            {
                Debug.LogException(e, parent);
            }
        }
    }
}
