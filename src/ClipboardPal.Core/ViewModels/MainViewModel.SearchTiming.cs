using System.Diagnostics;

namespace ClipboardPal.Core.ViewModels;

public sealed partial class MainViewModel
{
    /// <summary>Observes the timing of completed search requests in the synthetic panel fixture.</summary>
    internal Action<SearchTiming>? SearchTimingObserver { get; set; }

    /// <summary>Records elapsed durations and aggregate runtime counters for an opted-in search.</summary>
    /// <param name="observe">Callback that receives the aggregate sample after publication</param>
    internal sealed class SearchTiming(Action<SearchTiming> observe)
    {
        private long _delayStart;
        private long _delayEnd;
        private long _workerStart;
        private TimeSpan _pauseBeforeQueue;
        private long _completedBeforeQueue;
        private long _captureStart;
        private long _captureQueue;
        private long _captureTurn;
        private long _captureAllocatedBeforeTurn;
        private long _matchStart;
        private long _applyQueue;
        private long _applyStart;

        public double RequestedDelayMs { get; private set; }
        public double DelayMs { get; private set; }
        public double WorkerQueueMs { get; private set; }
        public double EnqueueMs { get; private set; }
        public double WorkerPauseMs { get; private set; }
        public int ThreadsAtQueue { get; private set; }
        public long PendingAtQueue { get; private set; }
        public long CompletedWhileQueued { get; private set; }
        public TimeSpan PauseAtPublication { get; private set; }
        public double PrepareMs { get; private set; }
        public double CaptureMs { get; private set; }
        public double CaptureQueueMs { get; private set; }
        public double CaptureReadMs { get; private set; }
        public long CaptureAllocatedBytes { get; private set; }
        public int CaptureTurns { get; private set; }
        public double MatchMs { get; private set; }
        public double ApplyQueueMs { get; private set; }
        public double ApplyMs { get; private set; }
        public long PublishedAt { get; private set; }

        /// <summary>Records the requested typing delay and starts measuring actual timer wait.</summary>
        /// <param name="requested">Requested typing debounce interval before worker startup</param>
        internal void BeginDelay(TimeSpan requested)
        {
            RequestedDelayMs = Math.Max(0, requested.TotalMilliseconds);
            _delayStart = Stopwatch.GetTimestamp();
        }

        /// <summary>Finishes measuring the debounce wait before work is queued.</summary>
        internal void EndDelay()
        {
            ThreadsAtQueue = ThreadPool.ThreadCount;
            PendingAtQueue = ThreadPool.PendingWorkItemCount;
            _completedBeforeQueue = ThreadPool.CompletedWorkItemCount;
            _pauseBeforeQueue = GC.GetTotalPauseDuration();
            _delayEnd = Stopwatch.GetTimestamp();
            DelayMs = Elapsed(_delayStart, _delayEnd);
        }

        /// <summary>Measures the caller's time inside Task.Run independently of worker startup.</summary>
        internal void EndEnqueue() => EnqueueMs = Elapsed(_delayEnd, Stopwatch.GetTimestamp());

        /// <summary>Records pool wait before query preparation starts.</summary>
        internal void StartWorker()
        {
            _workerStart = Stopwatch.GetTimestamp();
            WorkerPauseMs = (GC.GetTotalPauseDuration() - _pauseBeforeQueue).TotalMilliseconds;
            CompletedWhileQueued = ThreadPool.CompletedWorkItemCount - _completedBeforeQueue;
            WorkerQueueMs = Elapsed(_delayEnd, _workerStart);
        }

        /// <summary>Finishes measuring query preparation, then starts the snapshot interval.</summary>
        internal void BeginCapture()
        {
            _captureStart = Stopwatch.GetTimestamp();
            PrepareMs = Elapsed(_workerStart, _captureStart);
        }

        /// <summary>Starts timing a background-priority dispatcher request.</summary>
        internal void QueueCaptureTurn() => _captureQueue = Stopwatch.GetTimestamp();

        /// <summary>Accounts for dispatcher wait and starts measuring the UI read and its allocations.</summary>
        internal void BeginCaptureTurn()
        {
            _captureTurn = Stopwatch.GetTimestamp();
            CaptureQueueMs += Elapsed(_captureQueue, _captureTurn);
            CaptureTurns++;
            _captureAllocatedBeforeTurn = GC.GetAllocatedBytesForCurrentThread();
        }

        /// <summary>Accumulates elapsed time and bytes allocated within this synchronous dispatcher turn.</summary>
        internal void EndCaptureTurn()
        {
            CaptureAllocatedBytes += GC.GetAllocatedBytesForCurrentThread() - _captureAllocatedBeforeTurn;
            CaptureReadMs += Elapsed(_captureTurn, Stopwatch.GetTimestamp());
        }

        /// <summary>Ends snapshot acquisition and starts timing the matching loop.</summary>
        internal void BeginMatch()
        {
            _matchStart = Stopwatch.GetTimestamp();
            CaptureMs = Elapsed(_captureStart, _matchStart);
        }

        /// <summary>Finishes measuring the background matching loop.</summary>
        internal void EndMatch() => MatchMs = Elapsed(_matchStart, Stopwatch.GetTimestamp());

        /// <summary>Starts timing the wait between completing worker output and applying it on the UI.</summary>
        internal void QueueApply() => _applyQueue = Stopwatch.GetTimestamp();

        /// <summary>Finishes dispatcher wait timing and starts timing synchronous result publication.</summary>
        internal void BeginApply()
        {
            _applyStart = Stopwatch.GetTimestamp();
            ApplyQueueMs = _applyQueue == 0 ? 0 : Elapsed(_applyQueue, _applyStart);
        }

        /// <summary>Reports the completed request timings on the UI thread.</summary>
        internal void EndApply()
        {
            PauseAtPublication = GC.GetTotalPauseDuration();
            PublishedAt = Stopwatch.GetTimestamp();
            ApplyMs = Elapsed(_applyStart, PublishedAt);
            observe(this);
        }

        /// <summary>Converts Stopwatch timestamps to milliseconds.</summary>
        /// <param name="start">Starting Stopwatch timestamp</param>
        /// <param name="end">Ending Stopwatch timestamp</param>
        /// <returns>Elapsed milliseconds between the timestamps</returns>
        private static double Elapsed(long start, long end) => Stopwatch.GetElapsedTime(start, end).TotalMilliseconds;
    }
}
