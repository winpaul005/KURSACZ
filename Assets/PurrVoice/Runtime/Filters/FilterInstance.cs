using System;

namespace PurrNet.Voice
{
    public abstract class FilterInstance : IDisposable
    {
        /// <summary>
        /// If true, Process(ref float) will be called per-sample. Chunk-only filters (RNNoise, Ducking, NoiseGate)
        /// should keep this false to avoid 500+ redundant virtual calls per frame.
        /// </summary>
        public virtual bool SupportsPerSampleProcessing => false;

        public virtual void Process(ref float inputSample, int frequency, float strength) {}

        public virtual void Process(ArraySegment<float> inputSample, int frequency, float strength) {}

        /// <summary>
        /// Frees anything held outside the managed heap. Called when the filter leaves the chain or its voice
        /// player is destroyed. A filter thread may still be inside Process when this runs, so an instance
        /// holding native state has to guard against that itself.
        /// </summary>
        public virtual void Dispose() {}
    }
}
