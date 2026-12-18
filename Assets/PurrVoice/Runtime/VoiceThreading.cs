using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace PurrNet.Voice
{
    /// <summary>
    /// Platform-aware threading utilities for voice filter processing.
    /// Uses multithreading where supported (Windows, Mac, mobile, consoles);
    /// falls back to main-thread processing on WebGL where System.Threading is unavailable.
    /// </summary>
    /// <summary>
    /// Queues a drain on the voice worker at most once at a time. A drain empties its whole queue, so one
    /// pending drain per stream is enough however many chunks arrive before it runs.
    /// </summary>
    internal sealed class CoalescedWork
    {
        private readonly Action _work;
        private readonly Action _run;
        private int _scheduled;

        public CoalescedWork(Action work)
        {
            _work = work;
            _run = Run;
        }

        public void Schedule()
        {
            if (Interlocked.CompareExchange(ref _scheduled, 1, 0) == 0)
                VoiceThreading.QueueWork(_run);
        }

        private void Run()
        {
            // Cleared first: an item queued while the drain runs schedules another drain.
            Volatile.Write(ref _scheduled, 0);
            _work();
        }
    }

    public static class VoiceThreading
    {
#if UNITY_WEBGL && !UNITY_EDITOR
        private const bool MultithreadingSupported = false;
#else
        private const bool MultithreadingSupported = true;
#endif

        /// <summary>
        /// True if the current platform supports managed multithreading (Parallel.For, Task.Run, etc.).
        /// False on WebGL; true on standalone, mobile, and consoles.
        /// </summary>
        public static bool IsMultithreadingSupported => MultithreadingSupported;

        /// <summary>
        /// Minimum sample count to consider using parallel processing.
        /// Below this, the overhead of Parallel.For outweighs benefits.
        /// </summary>
        public const int ParallelThreshold = 256;

#if !(UNITY_WEBGL && !UNITY_EDITOR)
        private static readonly ConcurrentQueue<Action> _workQueue = new ConcurrentQueue<Action>();
        private static readonly ManualResetEventSlim _workReady = new ManualResetEventSlim(false);
        private static readonly object _startLock = new object();
        private static Worker _worker;

        /// <summary>
        /// One worker thread and its stop request. There is never more than one live worker: work, and the
        /// disposals queued behind it with <see cref="RunAfterQueuedWork"/>, rely on running one at a time, in order.
        /// </summary>
        private sealed class Worker
        {
            public Thread thread;
            public volatile bool stopRequested;
            public bool exited; // set under _startLock, once the thread will take no more work
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Init()
        {
            // The worker starts on first use, so dedicated servers and scenes without voice never create it.
            Shutdown();
            Application.quitting -= OnQuitting;
            Application.quitting += OnQuitting;
        }

        private static void EnsureWorker()
        {
            var current = _worker;
            if (current != null && !current.stopRequested)
                return;

            lock (_startLock)
            {
                current = _worker;
                if (current != null && !current.exited)
                {
                    // Running, or asked to stop but still busy (a Shutdown that timed out): keep using it instead
                    // of starting a second worker next to it.
                    current.stopRequested = false;
                    return;
                }

                var worker = new Worker();
                worker.thread = new Thread(() => WorkerLoop(worker))
                {
                    IsBackground = true,
                    Name = "PurrVoice.FilterWorker"
                };
                _worker = worker;
                worker.thread.Start();
            }
        }

        private static void OnQuitting()
        {
            Shutdown();
        }

        private static void Shutdown()
        {
            Worker worker;
            lock (_startLock)
            {
                worker = _worker;
                if (worker != null)
                    worker.stopRequested = true;
            }

            _workReady.Set();

            bool stopped = worker == null || !worker.thread.IsAlive || worker.thread.Join(500);
            if (!stopped)
            {
                // Still busy: it runs what is left itself before exiting. Draining here as well would run
                // queued work (such as a disposal) at the same time as the item it is still working on.
                return;
            }

            // Run what is left (disposals queued behind audio work) instead of dropping it.
            while (_workQueue.TryDequeue(out var work))
                RunSafely(work);
        }

        private static void WorkerLoop(Worker self)
        {
            while (true)
            {
                _workReady.Wait();
                _workReady.Reset();

                while (_workQueue.TryDequeue(out var work))
                    RunSafely(work);

                if (!self.stopRequested)
                    continue;

                lock (_startLock)
                {
                    // Queued after the drain above, or revived by EnsureWorker: keep going.
                    if (!self.stopRequested || !_workQueue.IsEmpty)
                        continue;

                    self.exited = true;
                    if (_worker == self)
                        _worker = null;
                    return;
                }
            }
        }

        private static void RunSafely(Action work)
        {
            try
            {
                work();
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }
        }
#endif

        /// <summary>
        /// Runs <paramref name="action"/> once all work queued so far is done: on the worker thread after the work
        /// already queued, or right away where there is no worker (WebGL). Use it to free something that queued
        /// work may still be using, such as a filter instance or a codec.
        /// </summary>
        public static void RunAfterQueuedWork(Action action)
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            action();
#else
            // The single worker runs work in order, so this runs after anything already queued or running.
            QueueWork(action);
#endif
        }

        /// <summary>
        /// Executes a for loop where each iteration is independent. Uses parallel processing
        /// on supported platforms when count >= ParallelThreshold; otherwise runs sequentially.
        /// </summary>
        public static void For(int fromInclusive, int toExclusive, Action<int> body)
        {
            if (toExclusive <= fromInclusive) return;

            int count = toExclusive - fromInclusive;
            if (!MultithreadingSupported || count < ParallelThreshold)
            {
                for (int i = fromInclusive; i < toExclusive; i++)
                    body(i);
                return;
            }

            Parallel.For(fromInclusive, toExclusive, body);
        }

        /// <summary>
        /// Queues work to the dedicated worker thread. Returns immediately without blocking the caller.
        /// On WebGL, runs synchronously on the calling thread.
        /// </summary>
        public static void QueueWork(Action action)
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            action();
#else
            _workQueue.Enqueue(action);
            EnsureWorker();
            _workReady.Set();
#endif
        }
    }
}
