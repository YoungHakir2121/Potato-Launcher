namespace PotatoLauncher.LauncherEngine.Install;

/// <summary>
/// Aggregates progress from concurrently executing file downloads without retaining
/// file contents or posting one UI update per network read. Totals grow as metadata
/// reveals additional artifacts; completed-file and byte counters are thread-safe.
/// </summary>
public sealed class InstallProgressAggregator
{
    private readonly object _sync = new();
    private readonly IProgress<InstallProgress>? _sink;
    private readonly Dictionary<int, FileState> _active = [];
    private int _nextId;
    private int _totalFiles;
    private int _completedFiles;
    private long _totalBytes;
    private long _completedBytes;
    private string _message = "Preparing downloads…";

    public InstallProgressAggregator(IProgress<InstallProgress>? sink) => _sink = sink;

    public DownloadScope BeginFile(string label, long? expectedBytes)
    {
        if (expectedBytes is < 0)
            throw new ArgumentOutOfRangeException(nameof(expectedBytes));

        InstallProgress snapshot;
        DownloadScope scope;
        lock (_sync)
        {
            var id = ++_nextId;
            _totalFiles++;
            if (expectedBytes.HasValue)
                _totalBytes = checked(_totalBytes + expectedBytes.Value);
            _message = $"Preparing {label}";
            _active.Add(id, new FileState(label, expectedBytes, 0));
            scope = new DownloadScope(id);
            snapshot = SnapshotLocked();
        }
        _sink?.Report(snapshot);
        return scope;
    }

    public IProgress<InstallProgress> CreateFileProgress(DownloadScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return new CallbackProgress<InstallProgress>(item => Report(scope, item));
    }

    public void CompleteFile(DownloadScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        InstallProgress snapshot;
        lock (_sync)
        {
            if (!_active.Remove(scope.Id, out var state))
                return;

            var completedBytes = state.ExpectedBytes ?? state.CurrentBytes;
            _completedBytes = checked(_completedBytes + completedBytes);
            if (!state.ExpectedBytes.HasValue)
                _totalBytes = checked(_totalBytes + completedBytes);
            _completedFiles++;
            _message = $"Verified {state.Label}";
            snapshot = SnapshotLocked();
        }
        _sink?.Report(snapshot);
    }

    private void Report(DownloadScope scope, InstallProgress progress)
    {
        InstallProgress snapshot;
        lock (_sync)
        {
            if (!_active.TryGetValue(scope.Id, out var state))
                return;

            var current = Math.Max(0, progress.BytesReceived);
            _active[scope.Id] = state with { CurrentBytes = current };
            if (!string.IsNullOrWhiteSpace(progress.Message))
                _message = progress.Message;
            snapshot = SnapshotLocked();
        }
        _sink?.Report(snapshot);
    }

    private InstallProgress SnapshotLocked()
    {
        long activeBytes = 0;
        foreach (var state in _active.Values)
            activeBytes = checked(activeBytes + state.CurrentBytes);

        return new InstallProgress(
            _message,
            checked(_completedBytes + activeBytes),
            _totalBytes,
            _completedFiles,
            _totalFiles);
    }

    public sealed class DownloadScope(int id)
    {
        internal int Id { get; } = id;
    }

    private sealed record FileState(string Label, long? ExpectedBytes, long CurrentBytes);

    private sealed class CallbackProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
