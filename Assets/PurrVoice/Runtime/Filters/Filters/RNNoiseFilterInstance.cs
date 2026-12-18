using System;
using System.Buffers;
using UnityEngine;

namespace PurrNet.Voice
{
    public class RNNoiseFilterInstance : FilterInstance
    {
        private readonly RNNoiseFilter _def;
        private readonly object _stateLock = new object();
        private IntPtr _state;

        private readonly float[] _inFrame = new float[RNNoiseNative.FRAME_SIZE];
        private readonly float[] _readyFrame = new float[RNNoiseNative.FRAME_SIZE];

        private int _inPos;
        private float _lastVad;

        private const float SCALE_UP = 32768f;
        private const float SCALE_DOWN = 1f / 32768f;

        /// <summary>
        /// Voice activity probability from the last processed frame (0.0 to 1.0).
        /// Useful for UI indicators or adaptive behavior.
        /// </summary>
        public float lastVad => _lastVad;

        public RNNoiseFilterInstance(RNNoiseFilter def)
        {
            _def = def;
            _state = RNNoiseNative.Create();

            if (_state == IntPtr.Zero)
                Debug.LogWarning("[PurrVoice] Failed to create RNNoise state. Noise suppression will be disabled.");
        }

        ~RNNoiseFilterInstance()
        {
            RNNoiseNative.Destroy(_state);
        }

        public override void Dispose()
        {
            lock (_stateLock)
            {
                RNNoiseNative.Destroy(_state);
                _state = IntPtr.Zero;
            }

            GC.SuppressFinalize(this);
        }

        public override void Process(ArraySegment<float> inputSamples, int frequency, float strength)
        {
            if (strength <= 0f)
                return;

            lock (_stateLock)
            {
                if (_state == IntPtr.Zero)
                    return;

                if (frequency == RNNoiseNative.SAMPLE_RATE)
                    ProcessDirect(inputSamples, strength);
                else
                    ProcessResampled(inputSamples, frequency, strength);
            }
        }

        private void ProcessDirect(ArraySegment<float> samples, float strength)
        {
            float[] arr = samples.Array;
            int off = samples.Offset;
            int count = samples.Count;

            for (int i = 0; i < count; i++)
            {
                float output = _readyFrame[_inPos];
                _inFrame[_inPos] = arr[off + i] * SCALE_UP;
                _inPos++;

                if (_inPos >= RNNoiseNative.FRAME_SIZE)
                {
                    _lastVad = RNNoiseNative.ProcessFrame(_state, _readyFrame, _inFrame);

                    if (_lastVad < _def.vadThreshold)
                        Array.Clear(_readyFrame, 0, RNNoiseNative.FRAME_SIZE);
                    else
                    {
                        for (int j = 0; j < RNNoiseNative.FRAME_SIZE; j++)
                            _readyFrame[j] *= SCALE_DOWN;
                    }

                    _inPos = 0;
                    output = _readyFrame[_inPos];
                }

                arr[off + i] = strength >= 1f
                    ? output
                    : Mathf.Lerp(arr[off + i], output, strength);
            }
        }

        // Resampling to RNNoise's 48 kHz and back, kept across chunks so chunk edges don't click. The way back
        // can give a sample more or less than the chunk holds, so it goes through a short FIFO that starts with
        // a little silence to absorb that.
        private readonly LinearResampler _toNetwork = new LinearResampler();
        private readonly LinearResampler _fromNetwork = new LinearResampler();
        private float[] _fifo = new float[4096];
        private int _fifoStart;
        private int _fifoCount;
        private int _resampledFrequency;
        private const int FIFO_PRIME = 8;

        private void ResetResampling(int frequency)
        {
            _resampledFrequency = frequency;
            _toNetwork.Reset();
            _fromNetwork.Reset();
            Array.Clear(_fifo, 0, _fifo.Length);
            _fifoStart = 0;
            _fifoCount = FIFO_PRIME;
        }

        private void PushFifo(float[] samples, int count)
        {
            if (_fifoCount + count > _fifo.Length)
            {
                var bigger = new float[Math.Max(_fifo.Length * 2, _fifoCount + count)];
                for (int i = 0; i < _fifoCount; i++)
                    bigger[i] = _fifo[(_fifoStart + i) % _fifo.Length];
                _fifo = bigger;
                _fifoStart = 0;
            }

            for (int i = 0; i < count; i++)
                _fifo[(_fifoStart + _fifoCount + i) % _fifo.Length] = samples[i];
            _fifoCount += count;
        }

        private float PopFifo()
        {
            if (_fifoCount == 0)
                return 0f;

            float value = _fifo[_fifoStart];
            _fifoStart = (_fifoStart + 1) % _fifo.Length;
            _fifoCount--;
            return value;
        }

        private void ProcessResampled(ArraySegment<float> inputSamples, int frequency, float strength)
        {
            float[] arr = inputSamples.Array;
            int off = inputSamples.Offset;
            int inCount = inputSamples.Count;
            if (inCount <= 0 || frequency <= 0)
                return;

            if (frequency != _resampledFrequency)
                ResetResampling(frequency);

            var resampled = ArrayPool<float>.Shared.Rent(LinearResampler.MaxOutputCount(inCount, frequency, RNNoiseNative.SAMPLE_RATE));
            float[] processed = null;
            float[] back = null;

            try
            {
                int resampledCount = _toNetwork.Process(arr, off, inCount, frequency, RNNoiseNative.SAMPLE_RATE, resampled);
                processed = ArrayPool<float>.Shared.Rent(Math.Max(1, resampledCount));

                for (int i = 0; i < resampledCount; i++)
                {
                    processed[i] = _readyFrame[_inPos];
                    _inFrame[_inPos] = resampled[i] * SCALE_UP;
                    _inPos++;

                    if (_inPos >= RNNoiseNative.FRAME_SIZE)
                    {
                        _lastVad = RNNoiseNative.ProcessFrame(_state, _readyFrame, _inFrame);

                        if (_lastVad < _def.vadThreshold)
                            Array.Clear(_readyFrame, 0, RNNoiseNative.FRAME_SIZE);
                        else
                        {
                            for (int j = 0; j < RNNoiseNative.FRAME_SIZE; j++)
                                _readyFrame[j] *= SCALE_DOWN;
                        }

                        _inPos = 0;
                        processed[i] = _readyFrame[_inPos];
                    }
                }

                back = ArrayPool<float>.Shared.Rent(Math.Max(1, LinearResampler.MaxOutputCount(resampledCount, RNNoiseNative.SAMPLE_RATE, frequency)));
                int backCount = _fromNetwork.Process(processed, 0, resampledCount, RNNoiseNative.SAMPLE_RATE, frequency, back);
                PushFifo(back, backCount);

                for (int i = 0; i < inCount; i++)
                    arr[off + i] = Mathf.Lerp(arr[off + i], PopFifo(), strength);

                // Rates are exact, so this only trims what rounding piled up over a long time.
                while (_fifoCount > FIFO_PRIME * 4)
                    PopFifo();
            }
            finally
            {
                ArrayPool<float>.Shared.Return(resampled);
                if (processed != null) ArrayPool<float>.Shared.Return(processed);
                if (back != null) ArrayPool<float>.Shared.Return(back);
            }
        }
    }
}
