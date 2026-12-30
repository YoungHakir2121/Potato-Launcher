namespace PotatoLauncher.LauncherEngine.Install;

/// <summary>
/// A shared, dynamically adjustable concurrency gate. Each install may queue work
/// independently, while this scheduler limits aggregate disk/network pressure.
/// </summary>
// AI_AGENT_DOWNLOADS: Concurrency and queued operation behavior start here.
// The UI setting is applied through MaximumConcurrency in MainViewModel.
public sealed class DownloadScheduler
{
    private readonly object _sync = new();
    private int _active;
    private int _maximumConcurrency;
    private TaskCompletionSource _changed = NewSignal();

    public int MaximumConcurrency
    {
        get { lock (_sync) return _maximumConcurrency; }
        set
        {
            if (value is < 1 or > 8)
                throw new ArgumentOutOfRangeException(nameof(value), "Download concurrency must be between 1 and 8.");
            lock (_sync)
            {
                if (_maximumConcurrency == value)
                    return;
                _maximumConcurrency = value;
                PulseLocked();
            }
        }
    }

    public DownloadScheduler(int maximumConcurrency = 3) =>
        MaximumConcurrency = maximumConcurrency;

    public async Task RunAsync(Func<CancellationToken, Task> operation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(operation);
        await AcquireAsync(cancellationToken);
        try
        {
            await operation(cancellationToken);
        }
        finally
        {
            Release();
        }
    }

    public async Task<T> RunAsync<T>(
        Func<CancellationToken, Task<T>> operation,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(operation);
        await AcquireAsync(cancellationToken);
        try
        {
            return await operation(cancellationToken);
        }
        finally
        {
            Release();
        }
    }

    /// <summary>
    /// Processes an arbitrary sequence with a small fixed worker pool. The shared
    /// concurrency gate still limits aggregate work across multiple game instances.
    /// </summary>
    public Task RunBoundedAsync<T>(
        IEnumerable<T> items,
        Func<T, CancellationToken, ValueTask> operation,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(operation);

        return Parallel.ForEachAsync(
            items,
            new ParallelOptions
            {
                CancellationToken = cancellationToken,
                MaxDegreeOfParallelism = Math.Min(8, MaximumConcurrency)
            },
            operation);
    }

    private async Task AcquireAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            Task waitTask;
            lock (_sync)
            {
                if (_active < _maximumConcurrency)
                {
                    _active++;
                    return;
                }

                waitTask = _changed.Task;
            }

            await waitTask.WaitAsync(cancellationToken);
        }
    }

    private void Release()
    {
        lock (_sync)
        {
            _active--;
            PulseLocked();
        }
    }

    private void PulseLocked()
    {
        var previous = _changed;
        _changed = NewSignal();
        previous.TrySetResult();
    }

    private static TaskCompletionSource NewSignal() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);
}
