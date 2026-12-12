namespace PotatoLauncher.Core.Models;

public enum VersionSource
{
    Mojang,
    HistoricalArchive,
    LocalProfile
}

public enum VersionKind
{
    Release,
    Snapshot,
    OldBeta,
    OldAlpha,
    Historical,
    Local,
    Unknown
}

public sealed record VersionEntry(
    string Id,
    string DisplayName,
    VersionKind Kind,
    string RawType,
    VersionSource Source,
    Uri? MetadataUri,
    string? MetadataSha1,
    DateTimeOffset? ReleaseTimeUtc,
    DateTimeOffset? UpdatedTimeUtc,
    int? ComplianceLevel,
    bool IsInstalled,
    bool IsInstallable,
    string? AvailabilityMessage);
