using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading;
using PurrNet.Logging;
using UnityEngine;

namespace PurrNet.Voice
{
    [System.Serializable]
    public class SyncFilters : NetworkModule, IEnumerable<SyncFilters.Filter>
    {
        [SerializeField] private bool _ownerAuth = false;

        [SerializeField] private List<Filter> _filters = new();

        [NonSerialized][DontPack] private object _filtersLock;
        [NonSerialized][DontPack] private Filter[] _processingSnapshot = Array.Empty<Filter>();
        [NonSerialized][DontPack] private bool _processingSnapshotDirty = true;
        [NonSerialized][DontPack] private bool _skipSenderInstances;

        private object filtersLock
        {
            get
            {
                if (_filtersLock != null)
                    return _filtersLock;

                var newLock = new object();
                return Interlocked.CompareExchange(ref _filtersLock, newLock, null) ?? newLock;
            }
        }

        public int Count
        {
            get
            {
                lock (filtersLock)
                    return _filters.Count;
            }
        }

        public List<Filter> ToList()
        {
            lock (filtersLock)
                return new List<Filter>(_filters);
        }

        public List<Filter> list => _filters;

        public Filter this[int index]
        {
            get
            {
                lock (filtersLock)
                    return _filters[index];
            }
            set
            {
                lock (filtersLock)
                {
                    _filters[index] = value;
                    _processingSnapshotDirty = true;
                }
            }
        }

        public SyncFilters(bool ownerAuth = false)
        {
            _ownerAuth = ownerAuth;
        }

        public SyncFilters(SyncFilters filters)
        {
            _ownerAuth = filters._ownerAuth;
            _skipSenderInstances = filters._skipSenderInstances;
            _filters = new List<Filter>();

            var sourceFilters = filters.ToList();
            for (var i = 0; i < sourceFilters.Count; i++)
            {
                var filter = sourceFilters[i];
                var newFilter = new Filter(filter.audioFilter, filter.filterLevel, filter.strength);
                InitFilter(ref newFilter);
                _filters.Add(newFilter);
            }
        }

        public override void OnObserverAdded(PlayerID player)
        {
            base.OnObserverAdded(player);

            if (player == localPlayer)
                return;

            if (TryGetObserverSnapshot(out var receiverFilters))
                BufferPlayer(player, receiverFilters);
        }

        /// <summary>
        /// The receiver filters a new observer gets, and whether to send them.
        /// </summary>
        internal bool TryGetObserverSnapshot(out List<Filter> receiverFilters)
        {
            lock (filtersLock)
                receiverFilters = _filters.FindAll(f => f.filterLevel != FilterLevel.Sender);

            // Sent even when empty: the observer starts from the prefab's filters, which the controller may have
            // removed since, and an empty list is how it learns to drop them.
            return true;
        }

        [TargetRpc]
        private void BufferPlayer(PlayerID player, List<Filter> filters)
        {
            lock (filtersLock)
            {
                for (var i = _filters.Count - 1; i >= 0; i--)
                {
                    if (_filters[i].filterLevel == FilterLevel.Sender)
                        continue;

                    var removed = _filters[i];
                    removed.DisposeInstance();
                    _filters.RemoveAt(i);
                }

                for (var i = 0; i < filters.Count; i++)
                {
                    var filter = filters[i];
                    var newFilter = new Filter(filter.audioFilter, filter.filterLevel, filter.strength);
                    InitFilter(ref newFilter);
                    _filters.Add(newFilter);
                }

                _processingSnapshotDirty = true;
            }
        }

        /// <summary>
        /// Adds a filter. Sender filters stay local; receiver filters are sent to every listener.
        /// </summary>
        /// <returns>False when the filter was refused (not the controller, or not acceptable to the server).</returns>
        public bool AddFilter(PurrAudioFilter filter, FilterLevel level, float initialStrength = 1)
        {
            if (level == FilterLevel.Sender)
            {
                AddFilter_Internal(filter, level, initialStrength);
                return true;
            }

            if (!IsController(_ownerAuth))
            {
                PurrLogger.LogError($"Only the controller can add filters | Owner auth: {_ownerAuth} | Is Owner: {isOwner} | IsServer: {isServer}", parent);
                return false;
            }

            // Same check the server makes, so a filter it would drop is never applied here only.
            if (!VoiceServerChecks.IsAcceptableRemoteFilter(filter, level, initialStrength, CountNonSenderFilters()))
            {
                PurrLogger.LogError($"Can't add this filter: it needs a filter asset, a strength from " +
                                    $"{VoiceServerChecks.MinFilterStrength} to {VoiceServerChecks.MaxFilterStrength} and at most " +
                                    $"{VoiceServerChecks.MaxRemoteFilters} receiver filters per voice player.", parent);
                return false;
            }

            AddFilter_Internal(filter, level, initialStrength);
            AddFilterServerRpc(filter, level, initialStrength);
            return true;
        }

        [ServerRpc]
        private void AddFilterServerRpc(PurrAudioFilter filter, FilterLevel level, float initialStrength, RPCInfo info = default)
        {
            if (!VoiceServerChecks.ShouldApplyFilterAdd(_ownerAuth, info.sender, owner, localPlayer,
                    filter, level, initialStrength, CountNonSenderFilters()))
            {
                LogRejectedFilterChange(info.sender);
                return;
            }

            AddFilterObservers(filter, level, initialStrength);
            if (!IsController(_ownerAuth))
                AddFilter_Internal(filter, level, initialStrength);
        }

        [NonSerialized][DontPack] private bool _loggedRejectedFilterChange;

        private void LogRejectedFilterChange(PlayerID sender)
        {
            if (_loggedRejectedFilterChange)
                return;

            _loggedRejectedFilterChange = true;
            PurrLogger.LogWarning($"[PurrVoice] Rejected a filter change from {sender} | Owner auth: {_ownerAuth}", parent);
        }

        private int CountNonSenderFilters()
        {
            lock (filtersLock)
            {
                int count = 0;
                for (var i = 0; i < _filters.Count; i++)
                {
                    if (_filters[i].filterLevel != FilterLevel.Sender)
                        count++;
                }

                return count;
            }
        }

        [ObserversRpc(excludeSender:true)]
        private void AddFilterObservers(PurrAudioFilter filter, FilterLevel level, float initialStrength)
        {
            if (!IsController(_ownerAuth))
                AddFilter_Internal(filter,  level, initialStrength);
        }

        public void AddFilterLocal(PurrAudioFilter filter, FilterLevel level, float initialStrength = 1)
        {
            AddFilter_Internal(filter, level, initialStrength);
        }

        public void RemoveFilterLocal(int filterIndex)
        {
            RemoveFilter_Internal(filterIndex);
        }

        private void AddFilter_Internal(PurrAudioFilter filter, FilterLevel level, float initialStrength)
        {
            lock (filtersLock)
            {
                var newFilter = new Filter(filter, level, initialStrength);
                InitFilter(ref newFilter);
                _filters.Add(newFilter);
                _processingSnapshotDirty = true;
            }
        }

        private void InitFilter(ref Filter filter)
        {
            if (_skipSenderInstances && filter.filterLevel == FilterLevel.Sender)
                filter.DisposeInstance();
            else
                filter.Init();
        }

        internal void InitInstances()
        {
            lock (filtersLock)
            {
                for (var i = 0; i < _filters.Count; i++)
                {
                    var filter = _filters[i];
                    if (filter.hasInstance)
                        continue;

                    InitFilter(ref filter);
                    _filters[i] = filter;
                }

                _processingSnapshotDirty = true;
            }
        }

        internal void SetSenderInstancesEnabled(bool enabled)
        {
            lock (filtersLock)
            {
                _skipSenderInstances = !enabled;

                for (var i = 0; i < _filters.Count; i++)
                {
                    var filter = _filters[i];
                    if (filter.filterLevel != FilterLevel.Sender)
                        continue;

                    if (!enabled)
                        filter.DisposeInstance();
                    else if (!filter.hasInstance)
                        filter.Init();

                    _filters[i] = filter;
                }

                _processingSnapshotDirty = true;
            }
        }

        internal void DisposeInstances()
        {
            lock (filtersLock)
            {
                for (var i = 0; i < _filters.Count; i++)
                {
                    var filter = _filters[i];
                    filter.DisposeInstance();
                    _filters[i] = filter;
                }

                _processingSnapshotDirty = true;
            }
        }

        /// <summary>
        /// Removes the filter at <paramref name="filterIndex"/>. Removing a receiver filter is sent to every listener.
        /// </summary>
        /// <returns>False when nothing was removed (bad index, or a receiver filter and not the controller).</returns>
        public bool RemoveFilter(int filterIndex)
        {
            var filters = ToList();
            if (filterIndex < 0 || filterIndex >= filters.Count)
            {
                PurrLogger.LogError($"Invalid filter index: {filterIndex}. Cannot remove filter.");
                return false;
            }

            bool isSender = filters[filterIndex].filterLevel == FilterLevel.Sender;

            if (isSender)
            {
                RemoveFilter_Internal(filterIndex);
                return true;
            }

            if (!IsController(_ownerAuth))
            {
                PurrLogger.LogError($"Only the controller can remove filters | Owner auth: {_ownerAuth}", parent);
                return false;
            }

            int remoteIndex = 0;
            for (int i = 0; i < filterIndex; i++)
            {
                if (filters[i].filterLevel != FilterLevel.Sender)
                    remoteIndex++;
            }
            RemoveFilter_Internal(filterIndex);
            RemoveFilterServerRpc(remoteIndex);
            return true;
        }
        
        [ServerRpc]
        private void RemoveFilterServerRpc(int filterIndex, RPCInfo info = default)
        {
            if (!VoiceServerChecks.ShouldApplyFilterRemove(_ownerAuth, info.sender, owner, localPlayer,
                    filterIndex, CountNonSenderFilters()))
            {
                LogRejectedFilterChange(info.sender);
                return;
            }

            RemoveFilterObservers(filterIndex);
            if (!IsController(_ownerAuth))
                ApplyRemoteFilterRemoval(filterIndex);
        }

        [ObserversRpc(excludeSender:true)]
        private void RemoveFilterObservers(int filterIndex)
        {
            if (!IsController(_ownerAuth))
                ApplyRemoteFilterRemoval(filterIndex);
        }

        /// <summary>
        /// Applies a filter removal the controller sent. <paramref name="receiverIndex"/> counts receiver filters
        /// only (see <see cref="RemoveFilter"/>), while this list also holds the prefab's sender filters, so it is
        /// mapped to the matching receiver filter here.
        /// </summary>
        internal void ApplyRemoteFilterRemoval(int receiverIndex)
        {
            int listIndex = -1;
            lock (filtersLock)
            {
                int seen = 0;
                for (var i = 0; i < _filters.Count; i++)
                {
                    if (_filters[i].filterLevel == FilterLevel.Sender)
                        continue;

                    if (seen == receiverIndex)
                    {
                        listIndex = i;
                        break;
                    }

                    seen++;
                }
            }

            if (listIndex < 0)
            {
                PurrLogger.LogError($"Invalid receiver filter index: {receiverIndex}. Cannot remove filter.", parent);
                return;
            }

            RemoveFilter_Internal(listIndex);
        }
        
        private void RemoveFilter_Internal(int filterIndex)
        {
            lock (filtersLock)
            {
                if (filterIndex < 0 || filterIndex >= _filters.Count)
                {
                    PurrLogger.LogError($"Invalid filter index: {filterIndex}. Cannot remove filter.");
                    return;
                }

                var removed = _filters[filterIndex];
                removed.DisposeInstance();
                _filters.RemoveAt(filterIndex);
                _processingSnapshotDirty = true;
            }
        }

        internal Filter[] GetProcessingSnapshot()
        {
            lock (filtersLock)
            {
                if (_processingSnapshotDirty || _processingSnapshot == null)
                {
                    _processingSnapshot = _filters.Count == 0 ? Array.Empty<Filter>() : _filters.ToArray();
                    _processingSnapshotDirty = false;
                }

                return _processingSnapshot;
            }
        }

        public IEnumerator<Filter> GetEnumerator() => ToList().GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        
        [System.Serializable]
        public struct Filter
        {
            [SerializeField] private PurrAudioFilter _filter;
            [SerializeField] private FilterLevel _filterLevel;
            public float strength;

            [NonSerialized][DontPack] private FilterInstance _instance;
            [NonSerialized][DontPack] private string _filterName;
            [NonSerialized][DontPack] private bool _instanceReleased;

            public PurrAudioFilter audioFilter => _filter;
            public FilterLevel filterLevel => _filterLevel;
            internal bool hasInstance => _instance != null;

            public Filter(PurrAudioFilter filter, FilterLevel level, float initialStrength)
            {
                _filter = filter;
                _filterLevel = level;
                strength = initialStrength;
                _instance = null;
                _filterName = null;
                _instanceReleased = false;
            }

            public void Init()
            {
                _instanceReleased = false;
                if (_filter != null)
                {
                    _filterName = _filter.name;
                    _instance = _filter.CreateInstance();
                }
            }

            internal void DisposeInstance()
            {
                var instance = _instance;
                _instance = null;
                _instanceReleased = true;

                if (instance == null)
                    return;

                // The worker may still be running this instance from a snapshot it took earlier, so dispose it
                // once the work queued so far is done.
                VoiceThreading.RunAfterQueuedWork(() =>
                {
                    try
                    {
                        instance.Dispose();
                    }
                    catch (Exception e)
                    {
                        Debug.LogException(e);
                    }
                });
            }

            public void Process(ArraySegment<float> inputSamples, int frequency, FilterLevel level)
            {
                if (level != _filterLevel)
                    return;

                // Read once: the main thread may release it while this runs on the worker.
                var instance = _instance;
                if (instance == null)
                {
                    if (!_instanceReleased)
                        PurrLogger.LogError($"Attempting to process filter without instance: {_filterName ?? "null"}");
                    return;
                }

                instance.Process(inputSamples, frequency, strength);

                if (instance.SupportsPerSampleProcessing)
                {
                    float[] arr = inputSamples.Array;
                    int off = inputSamples.Offset;
                    int count = inputSamples.Count;
                    for (int i = 0; i < count; i++)
                    {
                        float sample = arr[off + i];
                        instance.Process(ref sample, frequency, strength);
                        arr[off + i] = sample;
                    }
                }
            }
        }

        public void Clear()
        {
            lock (filtersLock)
            {
                for (var i = 0; i < _filters.Count; i++)
                {
                    var filter = _filters[i];
                    filter.DisposeInstance();
                }

                _filters.Clear();
                _processingSnapshot = Array.Empty<Filter>();
                _processingSnapshotDirty = false;
            }
        }

        public void AddRange(SyncFilters audioFilters)
        {
            var filters = audioFilters.ToList();

            lock (filtersLock)
            {
                for (var i = 0; i < filters.Count; i++)
                {
                    var filter = filters[i];
                    var newFilter = new Filter(filter.audioFilter, filter.filterLevel, filter.strength);
                    InitFilter(ref newFilter);
                    _filters.Add(newFilter);
                }

                _processingSnapshotDirty = true;
            }
        }
    }
    
    public enum FilterLevel
    {
        Sender,
        Receiver,
    }
}
