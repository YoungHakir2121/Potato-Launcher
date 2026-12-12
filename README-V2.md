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
- WPF preview UI with version selection, offline account selector and "Install and launch".
- Windows GitHub Actions build and unit/integration tests.

### Not implemented yet

- Full Java download/management and selectable runtime settings.
- Launching already-installed custom/local profiles through the local-profile provider.
- A distinct legacy installer for Pre-Classic, Classic, Indev and Infdev profiles.
- Loader installers (Fabric, Forge, NeoForge, Quilt) and loader overlay-specific compatibility.
- Modrinth/CurseForge browsing, mod management and modpack import/export in the new UI.
- Isolated instance lifecycle and per-instance game directories.
- Shared content-addressed cache and hardlink reuse.
- Migration of all 0.61.x settings/instances.

Historical IDs are intentionally visible but non-installable until their metadata and installation strategy are independently verified. A version appearing in the list does not imply it can be installed.

## Build and test

Requires the .NET 10 SDK. The desktop app targets Windows.

~~~powershell
dotnet restore PotatoLauncher.sln
dotnet build PotatoLauncher.sln --configuration Release
dotnet test tests/PotatoLauncher.Tests/PotatoLauncher.Tests.csproj --configuration Release
~~~

Latest verified Windows CI: **build succeeded, 19 tests passed, 0 failed**.

[Open GitHub Actions run](https://github.com/YoungHakir2121/Potato-Launcher/actions/runs/48968163395)

## Mojang catalog behavior

At startup the app loads the last saved catalog, refreshes the historical and local sources, then requests the official Mojang manifest. A valid Mojang refresh replaces only Mojang records. Invalid JSON, an empty catalog, or a broken latest.release/latest.snapshot pointer never overwrites the last known-good snapshot.

## Current install/launch limits

The initial engine path is for official Mojang metadata on Windows. It handles modern arguments and legacy minecraftArguments when present in official metadata, but very old historical launch formats remain a separate task. Java must already be installed and discoverable through JAVA_HOME, PATH, or the standard Program Files locations. The launch button currently installs/repairs the selected Mojang profile into the shared game directory and launches it with the selected offline account.
