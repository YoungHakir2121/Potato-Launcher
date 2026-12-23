using System.Runtime.InteropServices;

namespace PotatoLauncher.Infrastructure.Storage;

public readonly record struct PhysicalMemoryInfo(long TotalBytes, long AvailableBytes);

public static class MemoryRecommendationService
{
    private const long MiB = 1024L * 1024;
    private const long GiB = 1024L * MiB;

    public static PhysicalMemoryInfo GetSystemMemory()
    {
        if (OperatingSystem.IsWindows())
        {
            var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
            if (GlobalMemoryStatusEx(ref status))
                return new PhysicalMemoryInfo(checked((long)status.TotalPhysical), checked((long)status.AvailablePhysical));
        }

        var available = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        if (available <= 0)
            available = 4 * GiB;
        return new PhysicalMemoryInfo(available, available);
    }

    public static bool IsLowResourceMachine(PhysicalMemoryInfo? memory = null)
    {
        var current = memory ?? GetSystemMemory();
        return current.TotalBytes <= 6 * GiB || Environment.ProcessorCount <= 2;
    }

    /// <summary>
    /// Leaves a conservative reserve for Windows, the launcher and other applications.
    /// The recommendation is deliberately capped for small machines; Minecraft metadata
    /// does not provide a universal minimum heap size.
    /// </summary>
    public static int RecommendMinecraftHeapMb(
        PhysicalMemoryInfo memory,
        bool lowResourceMode)
    {
        var total = Math.Max(0, memory.TotalBytes);
        var available = Math.Max(0, memory.AvailableBytes);
        var osReserve = Math.Max(2 * GiB, (long)(total * 0.45));
        var availableReserve = 768 * MiB;
        var totalBudget = Math.Max(0, total - osReserve);
        var currentBudget = Math.Max(0, available - availableReserve);
        var safeBytes = Math.Min(totalBudget, currentBudget);
        var safeMb = (int)Math.Clamp(safeBytes / MiB, 512, lowResourceMode ? 1536 : 4096);
        return Math.Max(512, safeMb / 256 * 256);
    }

    public static int ClampMinecraftHeapMb(int requestedMb, int maximumSafeMb) =>
        Math.Clamp(requestedMb, 512, Math.Clamp(maximumSafeMb, 512, 8192));

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhysical;
        public ulong AvailablePhysical;
        public ulong TotalPageFile;
        public ulong AvailablePageFile;
        public ulong TotalVirtual;
        public ulong AvailableVirtual;
        public ulong AvailableExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);
}
