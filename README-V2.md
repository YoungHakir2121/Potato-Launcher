# Potato Launcher 2.0 — rewrite preview

Development happens on the rewrite-v2 branch. Stable releases remain available on main.

## Current implementation

This is an early development build, not a feature-complete launcher release.

### Implemented

- .NET 10 solution split into Core, Infrastructure, LauncherEngine, WPF App and Tests.
- Offline profile creation with Java-compatible OfflinePlayer:<name> UUIDs and local JSON persistence.
- A combined version catalog from Mojang, historical identifiers and local installed profiles.
- Source-aware refresh: updating Mojang versions cannot delete historical or local records.
- Mojang manifest validation, SHA-1 metadata retention, unknown future type preservation and atomic cache updates.
- Official Mojang version metadata download and inheritance chain resolution with cycle/depth protection.
- Client JAR and library downloads with HTTPS enforcement, bounded retries, size checks, SHA-1 verification and atomic publishing.
- Windows native library selection and safe ZIP extraction.
- Asset index and asset object installation, including legacy virtual assets and resource mapping.
- Logging configuration download and modern/legacy game argument resolution.
- Java major-version compatibility check from version metadata.
- Process launch with ProcessStartInfo.ArgumentList and selected offline username/UUID.
- Per-instance JSON manifests and isolated game roots: each instance owns its versions, libraries, assets and user files.
- Fabric and Quilt loader version discovery via their metadata APIs, with launch-profile inheritance into the selected Minecraft version.
- Maven library resolution for Fabric/Quilt profile entries that provide a repository root and Maven coordinates.
- WPF instance selector and creation flow for Vanilla, Fabric and Quilt, plus offline account selection and "Install and launch".
- Windows GitHub Actions build and unit/integration tests.

### Not implemented yet

- Full Java download/management and selectable runtime settings.
- Launching already-installed custom/local profiles through the local-profile provider.
- A distinct legacy installer for Pre-Classic, Classic, Indev and Infdev profiles.
- Forge and NeoForge installers, including their installer processors and version-specific launch overlays.
- Modrinth/CurseForge browsing, mod management and modpack import/export in the new UI.
- Instance cloning, moving, deleting and per-instance Java/RAM/account settings.
- Shared content-addressed cache and hardlink reuse between otherwise isolated instances.
- Migration of all 0.61.x settings/instances.

Historical IDs are intentionally visible but non-installable until their metadata and installation strategy are independently verified. A version appearing in the list does not imply it can be installed.

## Build and test

Requires the .NET 10 SDK. The desktop app targets Windows.

~~~powershell
dotnet restore PotatoLauncher.sln
dotnet build PotatoLauncher.sln --configuration Release
dotnet test tests/PotatoLauncher.Tests/PotatoLauncher.Tests.csproj --configuration Release
~~~

Latest verified Windows source-code CI: **build succeeded, 25 tests passed, 0 failed** (commit `0930eaa`, with no C# changes in the following CI-only commit).

[Open GitHub Actions run](https://github.com/YoungHakir2121/Potato-Launcher/actions/runs/48971068423)

## Mojang catalog behavior

At startup the app loads the last saved catalog, refreshes the historical and local sources, then requests the official Mojang manifest. A valid Mojang refresh replaces only Mojang records. Invalid JSON, an empty catalog, or a broken latest.release/latest.snapshot pointer never overwrites the last known-good snapshot.

## Current install/launch limits

The initial engine path is for official Mojang metadata on Windows. Vanilla, Fabric and Quilt instances now use separate game roots under data/instances/<guid>/game, so versions, libraries, assets and user data are not shared across instances. Fabric/Quilt metadata is retrieved from the providers' HTTPS profile APIs and passed through the standard inheritsFrom resolver. Java must already be installed and discoverable through JAVA_HOME, PATH, or the standard Program Files locations. Forge/NeoForge, historical launch formats, a shared immutable content cache, instance clone/move/delete, and full custom-profile launching remain separate tasks.


## Preview 2 fixes
- The version highlighted in the catalog is now the version installed and launched. It no longer silently falls back to the active instance's previous Release.
- Catalog refresh preserves the version selected by the user.
- Dark-mode input fields, dropdown lists, buttons and selected rows now use a consistent high-contrast palette.
- Mojang `old_alpha` metadata parsing has a regression test.
