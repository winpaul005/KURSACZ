using PurrNet.Voice;
using System;
using System.Collections.Generic;

namespace PurrVoice
{
    /// <summary>
    /// Composite <see cref="IVoiceOutput"/> that plays one voice stream on several
    /// <see cref="StreamedAudioClip"/> targets.
    /// ▸ The *first* clip (the primary) receives the stream, runs the filters and resamples it once.
    /// ▸ All other clips mirror what the primary writes, so the work isn't repeated per speaker.
    /// </summary>
    public class MultiVoiceOutput : IVoiceOutput
    {
        /// <summary>All destination clips that play the audio.</summary>
        private readonly List<StreamedAudioClip> _targets;

        /// <summary>Whether the clips are attached to the input.</summary>
        private bool _isPlaying;

        /// <summary>Whether <see cref="Start"/> started the input, so <see cref="Stop"/> stops it.</summary>
        private bool _startedInput;

        private IAudioInputSource _input;
        private ProcessSamplesDelegate _dsp;
        private FilterLevel[] _levels;

        // The clip whose events are forwarded (only the primary raises them).
        private StreamedAudioClip _eventSource;

        /// <summary>
        /// Gets the sample rate from the first clip (or –1 if there are none).
        /// </summary>
        public int frequency => _targets.Count > 0 ? _targets[0].frequency : _input?.frequency ?? -1;

        /// <summary>Raised just before a sample block starts playing.</summary>
        public event Action<ArraySegment<float>> onStartPlayingSample;

        /// <summary>Raised right after a sample block finishes playing.</summary>
        public event Action<ArraySegment<float>> onEndPlayingSample;

        internal int targetCount => _targets.Count;

        private bool _reportsPlayback = true;

        /// <summary>
        /// Whether this output's audio counts as remote voice for <see cref="VoicePlaybackMonitor"/> (ducking).
        /// </summary>
        public bool reportsPlayback
        {
            get => _reportsPlayback;
            set
            {
                _reportsPlayback = value;
                for (int i = 0; i < _targets.Count; i++)
                    _targets[i].reportsPlayback = value;
            }
        }

        /// <param name="targets">
        /// Clips that should all play the same voice stream.
        /// Their order matters: element 0 is the “primary” clip.
        /// </param>
        public MultiVoiceOutput(List<StreamedAudioClip> targets)
        {
            _targets = new List<StreamedAudioClip>(targets ?? new List<StreamedAudioClip>());
            if (_targets.Count > 0)
                _input = _targets[0].inputSource;
            RewireEvents();
        }

        /// <summary>
        /// Passes the input source and optional DSP chain to every underlying clip.
        /// </summary>
        public void Init(IAudioInputSource input,
                         ProcessSamplesDelegate dsp = null,
                         params FilterLevel[] lvls)
        {
            _input = input;
            _dsp = dsp;
            _levels = lvls;
            for (int i = 0; i < _targets.Count; i++)
                _targets[i].Init(input, dsp, lvls);
        }

        /// <summary>
        /// Starts the input if it isn't running and plays it on every clip.
        /// </summary>
        public void Start()
        {
            if (_input != null && !_input.isRecording)
            {
                if (_input.Start() != StartDeviceResult.Success)
                    return;
                _startedInput = true;
            }

            AttachInput();
        }

        /// <summary>
        /// Stops playback, and the input if <see cref="Start"/> started it.
        /// </summary>
        public void Stop()
        {
            DetachInput();

            if (_startedInput && _input != null && _input.isRecording)
                _input.Stop();
            _startedInput = false;
        }

        /// <summary>
        /// Attaches all underlying clips to their input stream without starting the input device.
        /// </summary>
        public void AttachInput()
        {
            _isPlaying = true;
            if (_targets.Count == 0) return;

            var primary = _targets[0];
            primary.AttachInput();
            for (int i = 1; i < _targets.Count; i++)
                _targets[i].AttachAsMirrorOf(primary);
        }

        /// <summary>
        /// Detaches all underlying clips from their input stream without stopping the input device.
        /// </summary>
        public void DetachInput()
        {
            _isPlaying = false;
            if (_targets.Count == 0) return;

            for (int i = 1; i < _targets.Count; i++)
                _targets[i].DetachMirror();
            _targets[0].DetachInput();
        }

        /// <summary>
        /// Switches every clip to another input. Playback continues from it if it was running.
        /// </summary>
        public void SetInput(IAudioInputSource input)
        {
            if (input == null || input == _input)
                return;

            bool wasPlaying = _isPlaying;
            if (wasPlaying)
                DetachInput();

            if (_startedInput && _input != null && _input.isRecording)
                _input.Stop();
            _startedInput = false;

            _input = input;
            for (int i = 0; i < _targets.Count; i++)
                _targets[i].SetInput(input);

            if (wasPlaying)
                AttachInput();
        }

        /// <summary>
        /// Adds a clip at runtime. If playback is active, it starts mirroring the primary clip.
        /// </summary>
        public void AddClip(StreamedAudioClip clip)
        {
            if (clip == null || _targets.Contains(clip))
                return;

            clip.reportsPlayback = _reportsPlayback;
            bool wasPlaying = _isPlaying;
            if (_targets.Count == 0 && wasPlaying)
            {
                _targets.Add(clip);
                RewireEvents();
                clip.AttachInput();
                return;
            }

            _targets.Add(clip);
            RewireEvents();
            if (wasPlaying)
                clip.AttachAsMirrorOf(_targets[0]);
        }

        /// <summary>
        /// Removes a clip at runtime, stops and disposes it. Removing the primary clip promotes the next one.
        /// </summary>
        public void RemoveClip(StreamedAudioClip clip)
        {
            int index = _targets.IndexOf(clip);
            if (index < 0)
                return;

            bool wasPlaying = _isPlaying;
            if (index == 0 && wasPlaying)
                DetachInput();
            else
                clip.DetachMirror();

            _targets.RemoveAt(index);
            clip.Dispose();
            RewireEvents();

            if (index == 0 && wasPlaying)
                AttachInput();
        }

        /// <summary>
        /// Replaces every clip, disposing the old ones. The input and the listeners stay, and playback
        /// continues on the new clips if it was running.
        /// </summary>
        public void ReplaceClips(List<StreamedAudioClip> clips)
        {
            bool wasPlaying = _isPlaying;
            DetachInput();

            for (int i = 0; i < _targets.Count; i++)
            {
                if (clips == null || !clips.Contains(_targets[i]))
                    _targets[i].Dispose();
            }

            _targets.Clear();
            if (clips != null)
                _targets.AddRange(clips);
            for (int i = 0; i < _targets.Count; i++)
            {
                _targets[i].Init(_input, _dsp, _levels);
                _targets[i].reportsPlayback = _reportsPlayback;
            }
            RewireEvents();

            if (wasPlaying)
                AttachInput();
        }

        /// <summary>
        /// Stops playback and disposes every clip.
        /// </summary>
        public void Dispose()
        {
            Stop();
            for (int i = 0; i < _targets.Count; i++)
                _targets[i].Dispose();
            _targets.Clear();
            RewireEvents();
        }

        private void RewireEvents()
        {
            var primary = _targets.Count > 0 ? _targets[0] : null;
            if (primary == _eventSource)
                return;

            if (_eventSource != null)
            {
                _eventSource.onStartPlayingSample -= ForwardStart;
                _eventSource.onEndPlayingSample -= ForwardEnd;
            }

            _eventSource = primary;

            if (_eventSource != null)
            {
                _eventSource.onStartPlayingSample += ForwardStart;
                _eventSource.onEndPlayingSample += ForwardEnd;
            }
        }

        private void ForwardStart(ArraySegment<float> segment) => onStartPlayingSample?.Invoke(segment);

        private void ForwardEnd(ArraySegment<float> segment) => onEndPlayingSample?.Invoke(segment);

        /// <summary>
        /// Kept for <see cref="IVoiceOutput"/>; the clips are fed by the primary clip, not by the audio thread.
        /// </summary>
        public void HandleAudioFilterRead(float[] data, int channels)
        {
        }
    }
}
