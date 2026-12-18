namespace PurrNet.Voice
{
    /// <summary>
    /// Where the writer and the player are in a looping playback clip. Counts samples written and played instead
    /// of comparing positions in the loop, so playback that runs past the writer (a frame hitch, a slow tick)
    /// shows as an underrun rather than as an almost full buffer.
    /// Assumes it is asked at least once per clip length of playback.
    /// </summary>
    internal sealed class PlaybackPosition
    {
        private long _written;
        private long _played;
        private int _lastPlayhead;

        public int clipLength { get; private set; }
        public int writeHead { get; private set; }

        public void Reset(int length)
        {
            clipLength = length;
            writeHead = 0;
            _written = 0;
            _played = 0;
            _lastPlayhead = 0;
        }

        /// <summary>
        /// The writer wrote <paramref name="count"/> samples at <see cref="writeHead"/>.
        /// </summary>
        public void Wrote(int count)
        {
            writeHead = (writeHead + count) % clipLength;
            _written += count;
        }

        /// <summary>
        /// Where playback should start (or jump to) to be <paramref name="lag"/> samples behind the writer.
        /// </summary>
        public int PositionBehindWriter(int lag)
        {
            return ((writeHead - lag) % clipLength + clipLength) % clipLength;
        }

        /// <summary>
        /// Playback was started or moved to <paramref name="playhead"/>, behind the writer.
        /// </summary>
        public void PlayheadMovedTo(int playhead)
        {
            _lastPlayhead = playhead;
            _played = _written - (writeHead - playhead + clipLength) % clipLength;
        }

        /// <summary>
        /// Playback ran past the writer: continue writing from <paramref name="playhead"/>.
        /// </summary>
        public void MoveWriterTo(int playhead)
        {
            writeHead = playhead;
            _lastPlayhead = playhead;
            _written = _played;
        }

        /// <summary>
        /// Samples written but not played yet, given the clip's current <paramref name="playhead"/>.
        /// Zero or less means playback has caught up with the writer.
        /// </summary>
        public int Ahead(int playhead)
        {
            int moved = (playhead - _lastPlayhead + clipLength) % clipLength;
            _played += moved;
            _lastPlayhead = playhead;
            return (int)(_written - _played);
        }
    }
}
