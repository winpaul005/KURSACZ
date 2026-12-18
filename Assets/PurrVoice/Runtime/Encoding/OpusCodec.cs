using Concentus.Enums;
using System;
using System.Buffers;
using Concentus;

namespace PurrNet.Voice
{
    /// <summary>
    /// Opus encoder and decoder for one voice stream. Safe to call from the voice worker thread and the main
    /// thread: calls are serialized, and calls after <see cref="Dispose"/> do nothing (Encode and Decode return 0)
    /// instead of touching freed native state.
    /// </summary>
    public class OpusCodec : IAudioCodec, IAudioLossConcealment
    {
        public const int MaxEncodedBytes = 4000;

        /// <summary>
        /// Packet loss Opus is told to expect when in-band FEC is on. Opus only spends bits on FEC data when it
        /// expects loss, so with the default 0% the FEC setting has no effect.
        /// </summary>
        public const int FecExpectedPacketLossPercent = 10;

        private readonly IOpusEncoder _encoder;
        private readonly IOpusDecoder _decoder;
        private readonly int _sampleRate;
        private readonly int _channels;
        private readonly int _frameSize;
        private readonly int _decodeDecimation;

        private readonly object _sync = new object();
        private bool _disposed;
        private short[] _encodeScratch;
        private short[] _decodeScratch;

        public int SampleRate => _sampleRate;
        public int TargetSampleRate => _sampleRate;
        public int FrameSize => _frameSize;
        internal string encoderBackend => _encoder?.GetType().FullName ?? string.Empty;
        internal string decoderBackend => _decoder?.GetType().FullName ?? string.Empty;
        internal string backendVersion => _encoder?.GetType().Assembly.GetName().Version?.ToString() ?? string.Empty;
        internal int channels => _channels;
        internal int bitrate => _encoder.Bitrate;
        internal int complexity => _encoder.Complexity;
        internal bool useInbandFec => _encoder.UseInbandFEC;
        internal bool useDtx => _encoder.UseDTX;
        internal int packetLossPercent => _encoder.PacketLossPercent;

        public OpusCodec(int sampleRate, int channels, int frameSize)
        {
            _sampleRate = sampleRate;
            _channels = channels;
            _frameSize = frameSize;
            OpusNativeLoader.Prepare();
            _encoder = OpusCodecFactory.CreateEncoder(sampleRate, channels, OpusApplication.OPUS_APPLICATION_AUDIO);
            _decoder = OpusCodecFactory.CreateDecoder(sampleRate, channels);
            _decodeDecimation = 1;

            if (sampleRate == 24000 && _decoder is Concentus.Structs.OpusDecoder)
            {
                _decodeDecimation = 2;
                _decoder = OpusCodecFactory.CreateDecoder(48000, channels);
            }
        }

        public OpusCodec(VoiceQualitySettings settings) : this(settings.sampleRate, 1, settings.FrameSize)
        {
            _encoder.Bitrate = settings.bitrate;
            _encoder.Complexity = settings.complexity;
            _encoder.UseVBR = true;
            _encoder.UseConstrainedVBR = true;
            _encoder.UseInbandFEC = settings.fec;
            if (settings.fec)
                _encoder.PacketLossPercent = FecExpectedPacketLossPercent;
            _encoder.UseDTX = settings.dtx;
        }

        /// <summary>
        /// Encode into a caller-provided buffer. Zero allocations.
        /// </summary>
        /// <param name="input">Input float samples.</param>
        /// <param name="outputBuffer">Output buffer, must be at least MaxEncodedBytes.</param>
        /// <returns>Number of bytes written to outputBuffer.</returns>
        public int Encode(float[] input, byte[] outputBuffer)
        {
            return Encode(input, 0, input.Length, outputBuffer);
        }

        /// <summary>
        /// Encode one frame (<see cref="FrameSize"/> samples per channel) into a caller-provided buffer.
        /// Returns 0 once the codec is disposed.
        /// </summary>
        public int Encode(float[] input, int offset, int count, byte[] outputBuffer)
        {
            if (count != _frameSize * _channels)
                throw new ArgumentException($"Opus encodes one frame at a time: expected {_frameSize * _channels} samples, got {count}.", nameof(count));

            lock (_sync)
            {
                if (_disposed)
                    return 0;

                _encodeScratch ??= new short[_frameSize * _channels];
                var shortInput = _encodeScratch;
                for (int i = 0; i < count; i++)
                    shortInput[i] = (short)(Math.Clamp(input[offset + i], -1f, 1f) * short.MaxValue);

                return _encoder.Encode(shortInput.AsSpan(0, count), _frameSize, outputBuffer.AsSpan(), outputBuffer.Length);
            }
        }

        /// <summary>
        /// Decode into a caller-provided buffer. Zero allocations.
        /// </summary>
        /// <param name="data">Encoded bytes.</param>
        /// <param name="outputBuffer">Output buffer for float samples, must be at least frameSize * channels.</param>
        /// <returns>Number of samples written to outputBuffer.</returns>
        public int Decode(byte[] data, float[] outputBuffer)
        {
            return Decode(data, 0, data?.Length ?? 0, outputBuffer);
        }

        /// <summary>
        /// Decode a slice into a caller-provided buffer. Returns 0 once the codec is disposed.
        /// </summary>
        public int Decode(byte[] data, int offset, int count, float[] outputBuffer)
        {
            if (data == null || count <= 0) return 0;
            return DecodeInternal(new ReadOnlySpan<byte>(data, offset, count), false, outputBuffer);
        }

        /// <inheritdoc/>
        public int DecodeMissing(byte[] next, int offset, int count, float[] output)
        {
            // With the next packet Opus recovers the lost frame from its FEC data (or conceals when it has none);
            // without one it conceals.
            if (next != null && count > 0)
                return DecodeInternal(new ReadOnlySpan<byte>(next, offset, count), true, output);

            return DecodeInternal(ReadOnlySpan<byte>.Empty, false, output);
        }

        private int DecodeInternal(ReadOnlySpan<byte> packet, bool fec, float[] outputBuffer)
        {
            lock (_sync)
            {
                if (_disposed)
                    return 0;

                int decodeFrameSize = _frameSize * _decodeDecimation;
                if (_decodeScratch == null || _decodeScratch.Length < decodeFrameSize * _channels)
                    _decodeScratch = new short[decodeFrameSize * _channels];
                var shortOutput = _decodeScratch;

                // A packet of one byte or less holds no audio: with DTX, Opus sends one for silence. libopus
                // conceals it, but Concentus's managed decoder (used wherever native libopus doesn't load, such as
                // Mac, Linux and WebGL builds) throws, so conceal it here on every implementation.
                if (packet.Length <= 1)
                {
                    packet = ReadOnlySpan<byte>.Empty;
                    fec = false;
                }

                int frames = _decoder.Decode(packet, shortOutput.AsSpan(), decodeFrameSize, fec);

                if (_decodeDecimation == 1)
                {
                    int len = frames * _channels;
                    for (int i = 0; i < len; i++)
                        outputBuffer[i] = shortOutput[i] / (float)short.MaxValue;
                    return len;
                }

                int outFrames = frames / _decodeDecimation;
                for (int f = 0; f < outFrames; f++)
                {
                    int src = f * _decodeDecimation * _channels;
                    int dst = f * _channels;
                    for (int c = 0; c < _channels; c++)
                        outputBuffer[dst + c] = shortOutput[src + c] / (float)short.MaxValue;
                }

                return outFrames * _channels;
            }
        }

        /// <summary>
        /// Allocating Encode overload for callers that need a new byte[]. Prefer Encode(input, outputBuffer) for GC-free path.
        /// </summary>
        public byte[] Encode(float[] input)
        {
            var outputBuffer = ArrayPool<byte>.Shared.Rent(MaxEncodedBytes);
            try
            {
                int len = Encode(input, outputBuffer);
                var result = new byte[len];
                Array.Copy(outputBuffer, 0, result, 0, len);
                return result;
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(outputBuffer);
            }
        }

        /// <summary>
        /// Allocating Decode overload for callers that need a new float[]. Prefer Decode(data, outputBuffer) for GC-free path.
        /// </summary>
        public float[] Decode(byte[] data)
        {
            var tmp = ArrayPool<float>.Shared.Rent(_frameSize * _channels);
            try
            {
                int len = Decode(data, tmp);
                var result = new float[len];
                Array.Copy(tmp, 0, result, 0, len);
                return result;
            }
            finally
            {
                ArrayPool<float>.Shared.Return(tmp);
            }
        }

        public void ResetEncoderState()
        {
            lock (_sync)
            {
                if (!_disposed)
                    _encoder?.ResetState();
            }
        }

        public void ResetDecoderState()
        {
            lock (_sync)
            {
                if (!_disposed)
                    _decoder?.ResetState();
            }
        }

        public void Dispose()
        {
            lock (_sync)
            {
                if (_disposed)
                    return;

                _disposed = true;
                (_encoder as IDisposable)?.Dispose();
                (_decoder as IDisposable)?.Dispose();
            }
        }
    }
}
