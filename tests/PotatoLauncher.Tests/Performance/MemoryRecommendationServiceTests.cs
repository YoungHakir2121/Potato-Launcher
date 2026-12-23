using PotatoLauncher.Infrastructure.Storage;
using Xunit;

namespace PotatoLauncher.Tests.Performance;

public sealed class MemoryRecommendationServiceTests
{
    private const long MiB = 1024L * 1024;
    private const long GiB = 1024L * MiB;

    [Fact]
    public void FourGiBLowResourceMachine_ReceivesConservativeRecommendation()
    {
        var recommendation = MemoryRecommendationService.RecommendMinecraftHeapMb(
            new PhysicalMemoryInfo(4 * GiB, 2 * GiB), lowResourceMode: true);

        Assert.InRange(recommendation, 512, 1536);
        Assert.True(recommendation < 2048);
    }

    [Fact]
    public void Recommendation_LeavesReserveForWindowsAndOtherApplications()
    {
        var constrained = MemoryRecommendationService.RecommendMinecraftHeapMb(
            new PhysicalMemoryInfo(8 * GiB, 1024 * MiB), lowResourceMode: false);
        var available = MemoryRecommendationService.RecommendMinecraftHeapMb(
            new PhysicalMemoryInfo(8 * GiB, 6 * GiB), lowResourceMode: false);

        Assert.Equal(512, constrained);
        Assert.InRange(available, 512, 4096);
        Assert.True(available < 8 * 1024);
    }

    [Fact]
    public void LowResourceMode_CapsTheRecommendationAt1536MiB()
    {
        var recommendation = MemoryRecommendationService.RecommendMinecraftHeapMb(
            new PhysicalMemoryInfo(64 * GiB, 60 * GiB), lowResourceMode: true);

        Assert.Equal(1536, recommendation);
    }

    [Fact]
    public void ClampMinecraftHeap_RespectsSafeMaximum()
    {
        Assert.Equal(1024, MemoryRecommendationService.ClampMinecraftHeapMb(4096, 1024));
        Assert.Equal(512, MemoryRecommendationService.ClampMinecraftHeapMb(256, 1024));
    }
}
