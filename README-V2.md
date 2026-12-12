# Potato Launcher 2.0 — rewrite preview

The rewrite is developed on the \`rewrite-v2\` branch. The stable \`main\` branch is unchanged.

## Current implementation slice

This is an early development foundation, not a complete launcher release.

Implemented in this branch:
- .NET 10 solution split into Core, Infrastructure, LauncherEngine, WPF App and Tests.
- Offline profile creation with Java-compatible name UUIDs and local JSON persistence.
- Version catalog sources for Mojang, the historical IDs previously shown in Potato Launcher, and installed local version profiles.
- Atomic catalog persistence and bounded Mojang manifest download with retries.
- Mojang manifest validation, type mapping, SHA-1 metadata retention and unknown future type preservation.
- Source-aware merge: refreshing Mojang replaces Mojang rows only and preserves historical/local entries.
- WPF preview UI that displays the merged catalog and offline profile selector.
- A process launch boundary using ProcessStartInfo.ArgumentList.
- Unit tests for catalog merge, invalid manifests and offline UUID compatibility.
- A Windows CI workflow building the solution and running tests.

Not implemented yet:
- Complete Minecraft installation/repair and modern/legacy argument resolution.
- End-to-end launching from a selected catalog version.
- Loader installers (Fabric, Forge, NeoForge, Quilt).
- Modrinth/CurseForge browsing and mod management.
- Instance lifecycle UI and shared content-addressed cache.
- Full migration of 0.61.x data.

## Build

Requires .NET 10 SDK and Windows for the WPF app.

\`\`\`powershell
dotnet restore PotatoLauncher.sln
dotnet build PotatoLauncher.sln -c Release
dotnet test tests/PotatoLauncher.Tests/PotatoLauncher.Tests.csproj -c Release
\`\`\`

## Mojang catalog behavior

The application first loads the previous catalog snapshot, then merges historical and local profile sources, then refreshes Mojang in the background. A valid Mojang refresh replaces only Mojang entries. Invalid JSON, an empty catalog, or an invalid latest pointer does not overwrite the previous snapshot.

Historical identifiers from the old UI are deliberately marked non-installable until a verified metadata source and installer exist. A version appearing in the list does not imply that the engine can install it yet.
