using PotatoLauncher.LauncherEngine.Install;
using Xunit;

namespace PotatoLauncher.Tests.Engine;

public sealed class InstallProgressAggregatorTests
{
    [Fact]
    public void Aggregator_CombinesConcurrentFileProgressAndCompletion()
    {
        var sink = new RecordingProgress();
        var aggregate = new InstallProgressAggregator(sink);
        var first = aggregate.BeginFile("first", 100);
        var second = aggregate.BeginFile("second", 200);

        aggregate.CreateFileProgress(first).Report(new InstallProgress("first", 50, 100));
        aggregate.CreateFileProgress(second).Report(new InstallProgress("second", 100, 200));

        Assert.Equal(150, sink.Last!.BytesReceived);
        Assert.Equal(300, sink.Last.TotalBytes);
        Assert.Equal(0, sink.Last.CompletedFiles);
        Assert.Equal(2, sink.Last.TotalFiles);

        aggregate.CompleteFile(first);
        Assert.Equal(200, sink.Last!.BytesReceived);
        Assert.Equal(1, sink.Last.CompletedFiles);

        aggregate.CompleteFile(second);
        Assert.Equal(300, sink.Last!.BytesReceived);
        Assert.Equal(300, sink.Last.TotalBytes);
        Assert.Equal(2, sink.Last.CompletedFiles);
    }

    [Fact]
    public void Aggregator_UsesActualLengthForFilesWithoutExpectedSize()
    {
        var sink = new RecordingProgress();
        var aggregate = new InstallProgressAggregator(sink);
        var file = aggregate.BeginFile("unknown length", null);
        aggregate.CreateFileProgress(file).Report(new InstallProgress("downloading", 42, 0));
        aggregate.CompleteFile(file);

        Assert.Equal(42, sink.Last!.BytesReceived);
        Assert.Equal(42, sink.Last.TotalBytes);
        Assert.Equal(1, sink.Last.CompletedFiles);
        Assert.Equal(1, sink.Last.TotalFiles);
    }

    private sealed class RecordingProgress : IProgress<InstallProgress>
    {
        public InstallProgress? Last { get; private set; }
        public void Report(InstallProgress value) => Last = value;
    }
}
