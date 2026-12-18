namespace PurrNet.Voice
{
    internal enum PipeAudioVerdict
    {
        Accept,
        WrongSender,
        OverLimit
    }

    /// <summary>
    /// Decisions the server (and receivers) make about data that a remote peer controls.
    /// Kept in one place so they can be tested without a network session.
    /// </summary>
    internal static class VoiceServerChecks
    {
        /// <summary>
        /// Most receiver filters a remote peer can have applied on every listener.
        /// </summary>
        public const int MaxRemoteFilters = 16;

        /// <summary>
        /// Lowest strength a synced (receiver) filter can be added with.
        /// </summary>
        public const float MinFilterStrength = 0f;

        /// <summary>
        /// Highest strength a synced (receiver) filter can be added with.
        /// </summary>
        public const float MaxFilterStrength = 1f;

        /// <summary>
        /// Lowest stream frequency accepted from the network (Opus's lowest rate).
        /// </summary>
        public const int MinStreamFrequency = 8000;

        /// <summary>
        /// Highest stream frequency accepted from the network. Covers every real microphone rate.
        /// </summary>
        public const int MaxStreamFrequency = 192000;

        /// <summary>
        /// Whether audio sent by <paramref name="sender"/> to the server should be relayed.
        /// Only the voice player's owner may speak through it. An unowned voice player never
        /// sends audio itself, so nothing addressed to one is relayed.
        /// </summary>
        public static bool IsAcceptedAudioSender(PlayerID? owner, PlayerID sender)
        {
            return owner.HasValue && sender == owner.Value;
        }

        /// <summary>
        /// What a receiver does with audio that arrived over PurrPipes. Pipe data goes peer to peer or through the
        /// transport's relay, never through the game server, so the server's relay limit never sees it.
        /// </summary>
        public static PipeAudioVerdict CheckPipeAudio(PlayerID? owner, PlayerID sender, int wireBytes,
            VoiceRelayLimiter limiter, double now)
        {
            if (!IsAcceptedAudioSender(owner, sender))
                return PipeAudioVerdict.WrongSender;

            return limiter.TryConsume(wireBytes, now) ? PipeAudioVerdict.Accept : PipeAudioVerdict.OverLimit;
        }

        /// <summary>
        /// Whether a stream frequency received from the owner can be used to size buffers and codecs.
        /// </summary>
        public static bool IsValidStreamFrequency(int frequency)
        {
            return frequency >= MinStreamFrequency && frequency <= MaxStreamFrequency;
        }

        /// <summary>
        /// Whether the server should apply and forward a filter change that <paramref name="sender"/> asked for.
        /// The server itself (a dedicated server or the host's own player) always may. With owner auth, the owner may too.
        /// </summary>
        public static bool CanApplyRemoteFilterChange(bool ownerAuth, PlayerID sender, PlayerID? owner, PlayerID? serverLocalPlayer)
        {
            // The server is trusted. It is also the controller without owner auth, or when the owner is gone.
            if (IsServerItself(sender, serverLocalPlayer))
                return true;

            // Compare with the owner here instead of trusting the ServerRpc's requireOwnership:
            // NetworkRules.ignoreRequireOwnerAttribute can turn that check off.
            return ownerAuth && owner.HasValue && sender == owner.Value;
        }

        /// <summary>
        /// Whether <paramref name="sender"/> is the server: a dedicated server or the host's own player.
        /// </summary>
        public static bool IsServerItself(PlayerID sender, PlayerID? serverLocalPlayer)
        {
            if (sender.isServer)
                return true;

            return serverLocalPlayer.HasValue && sender == serverLocalPlayer.Value;
        }

        /// <summary>
        /// Whether the server should apply and forward a filter add that <paramref name="sender"/> asked for.
        /// <paramref name="serverFilterCount"/> is how many receiver filters the server holds right now.
        /// A change from the server itself was already applied locally (and checked in
        /// <c>SyncFilters.AddFilter</c>), so its count already includes the new filter and it is not checked again.
        /// </summary>
        public static bool ShouldApplyFilterAdd(bool ownerAuth, PlayerID sender, PlayerID? owner, PlayerID? serverLocalPlayer,
            PurrAudioFilter filter, FilterLevel level, float strength, int serverFilterCount)
        {
            if (!CanApplyRemoteFilterChange(ownerAuth, sender, owner, serverLocalPlayer))
                return false;

            if (IsServerItself(sender, serverLocalPlayer))
                return true;

            return IsAcceptableRemoteFilter(filter, level, strength, serverFilterCount);
        }

        /// <summary>
        /// Whether the server should apply and forward a filter removal that <paramref name="sender"/> asked for.
        /// <paramref name="receiverIndex"/> counts receiver filters only; <paramref name="serverFilterCount"/> is how many
        /// receiver filters the server holds right now.
        /// </summary>
        public static bool ShouldApplyFilterRemove(bool ownerAuth, PlayerID sender, PlayerID? owner, PlayerID? serverLocalPlayer,
            int receiverIndex, int serverFilterCount)
        {
            if (!CanApplyRemoteFilterChange(ownerAuth, sender, owner, serverLocalPlayer))
                return false;

            // The server's own removal already ran locally (see SyncFilters.RemoveFilter), so its count is
            // already one lower; it is trusted like its adds.
            if (IsServerItself(sender, serverLocalPlayer))
                return true;

            // Forwarding an index the server doesn't have would only make every observer log an error.
            return receiverIndex >= 0 && receiverIndex < serverFilterCount;
        }

        /// <summary>
        /// Text for the owner in a log line.
        /// </summary>
        public static string DescribeOwner(PlayerID? owner)
        {
            return owner.HasValue ? owner.Value.ToString() : "no owner";
        }

        /// <summary>
        /// Whether a filter a remote peer asked to add is acceptable: a real filter asset, at receiver
        /// level (sender filters are never sent), with a strength from 0 to 1, within the filter limit.
        /// </summary>
        public static bool IsAcceptableRemoteFilter(PurrAudioFilter filter, FilterLevel level, float strength, int currentFilterCount)
        {
            if (filter == null)
                return false;

            if (level != FilterLevel.Receiver)
                return false;

            // Every filter treats strength as a 0-1 blend. Outside that, the pitch shifter's ratio goes to infinity
            // (then NaN) and the gate and ducker turn into large gains, on every listener. NaN fails both checks.
            if (!(strength >= MinFilterStrength && strength <= MaxFilterStrength))
                return false;

            return currentFilterCount < MaxRemoteFilters;
        }
    }
}
