using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("PurrVoice.Diagnostics.Tests")]
[assembly: InternalsVisibleTo("PurrVoice.ServerChecks.Tests")]
[assembly: InternalsVisibleTo("PurrVoice.Pipeline.Tests")]
[assembly: InternalsVisibleTo("PurrVoice.PlayMode.Tests")]
// The FMOD and Wwise outputs share the voice ring buffer and the resampler.
[assembly: InternalsVisibleTo("PurrVoice.FMOD")]
[assembly: InternalsVisibleTo("PurrVoice.WWISE")]
