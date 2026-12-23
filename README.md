# Potato Launcher 2.0

Potato Launcher 2.0 is a Windows WPF Minecraft launcher built on .NET 10. The authoritative application is the solution rooted at `src/`; the historic `PotatoLauncher/` folder is not part of the current solution or release.

## Current release architecture

- **Desktop app:** `src/PotatoLauncher.App`, WPF, `net10.0-windows`.
- **Core:** `src/PotatoLauncher.Core`, accounts, instances, catalog models and abstractions.
- **Infrastructure:** `src/PotatoLauncher.Infrastructure`, local JSON storage, catalog providers and runtime discovery.
- **Launcher engine:** `src/PotatoLauncher.LauncherEngine`, Minecraft install/launch and Fabric/Quilt profile resolution.
- **Tests:** `tests/PotatoLauncher.Tests`, xUnit tests for offline accounts, catalog, instance persistence, installation metadata and loader profiles.

The solution is `PotatoLauncher.sln`. Old .NET Framework/MSBuild scripts and the historical application directory are not used to build or package 2.0.

## Supported platform and prerequisites

- **Windows 11 x64** on currently supported .NET 10 Windows releases.
- **Windows 10 x64** only on editions/releases included in Microsoft's .NET 10 support matrix (LTSC/Enterprise releases; the current matrix lists 1607, 1809 and 21H2). Consumer Windows 10 Home/Pro is not listed as supported by that current .NET 10 policy.
- .NET 10 WPF target (`net10.0-windows`).
- The release pipeline currently publishes only `win-x64`; Windows ARM64 and x86 packages are not produced.
- The installer and portable ZIP are published **self-contained** for `win-x64`; end users do not need to install .NET or the .NET Desktop Runtime.
- No administrator rights are needed for a normal per-user install.
- Building from source requires the .NET 10 SDK. Building the installer additionally requires Inno Setup 6.

The self-contained publish is framework-dependent neither on .NET Desktop Runtime nor on a system-wide .NET installation. It is not single-file and trimming is disabled so WPF and its runtime dependencies remain deployed as ordinary files.

## Installation and data locations

Run the installer and accept the default per-user destination:

`%LOCALAPPDATA%\Programs\PotatoLauncher`

The installer creates a Start Menu shortcut and offers an optional desktop shortcut. It runs with user privileges and does not install services or background agents.

By default, launcher data is stored separately from the program under:

`%LOCALAPPDATA%\PotatoLauncher2`

This contains the cached version catalog, offline accounts, instances, game files, logs and managed runtime data. Upgrading or uninstalling the application does not intentionally delete this data. Back it up before manually removing it.

### Portable mode

The portable ZIP contains `portable.flag` and a writable `data` folder. Extract the complete ZIP to a writable folder or USB drive and start `PotatoLauncher.exe`. The launcher stores its data beside the executable.

The installer also offers an optional portable-mode task. If portable mode was already enabled in an existing installation, an upgrade keeps the marker and existing data even when the task is not selected. The launcher falls back to the normal LocalAppData location if the portable data directory is not writable.

### Upgrading from the legacy 0.61 launcher

On first startup, the 2.0 application performs a local, non-destructive import from the old `%LOCALAPPDATA%\\PotatoLauncher` data folder and the previous portable `data` folder. It imports a legacy offline profile only when its saved UUID matches the Java `OfflinePlayer:<name>` algorithm. It also imports the old selected Java path for the shared legacy game when the executable still exists, carries the saved memory allocation into the migrated instance, and registers old shared-game folders and supported Vanilla, Fabric and Quilt instances.

Existing game directories are referenced in place rather than copied or moved. This avoids duplicating large asset/library caches and keeps existing `saves`, `options.txt`, resource packs, mods and instance files in their original locations. The old `settings.json` and every source game folder are left untouched. Locally cached version metadata in those directories is indexed so installed profiles can be selected without a fresh Mojang catalog download.

Legacy Forge/NeoForge instances are intentionally left untouched but are not imported as launchable 2.0 instances because the current engine does not implement their installer/profile processors. Old graphics-patch preferences and legacy-only UI settings are retained in the original settings file; the current UI does not claim to apply those settings. Back up the old data directory before manually removing it.

## Offline accounts and offline startup

- Local account creation uses the Java-compatible `OfflinePlayer:<name>` UUID algorithm.
- Account records are stored in the user's local data directory (or portable `data` directory) and saved through an atomic file replacement.
- Offline profiles are local identities only. They are not Microsoft accounts, do not authenticate with Microsoft, and are not sent to any server by the launcher.
- On startup the launcher loads the saved catalog, accounts and instances before it attempts a Mojang catalog refresh.
- A failed refresh leaves the cached catalog intact and must not prevent the window from opening.
- Previously installed versions can launch without network access only when their required metadata, game files, assets, libraries and a compatible local Java runtime are already present.
- First-time installation or repair of missing files requires network access. Offline profiles cannot join servers configured to require Microsoft/online-mode authentication.

## Java runtimes

Minecraft version metadata declares a Java major version when it needs one. The launcher checks Java's reported major version and architecture instead of trusting the first `java.exe` found on `PATH`. Compatible runtimes are selected from local installations or downloaded to the launcher's managed data directory; a managed runtime can be reused by multiple instances.

Each instance can store an explicit Java executable path. The path is validated against the instance's Minecraft requirement before launch. Managed runtime downloads use Eclipse Adoptium metadata and the SHA-256 checksum supplied with the selected package. Runtime download is cancellable and reports progress.

The current app is a Windows x64 application and therefore requires a 64-bit Windows Java runtime. Java versions not offered by the configured Adoptium endpoint, unsupported architectures, and unrecognized or invalid vendor metadata are reported rather than silently selecting an incompatible runtime.

## Minecraft and loader compatibility

- Vanilla Minecraft versions with supported Mojang version metadata.
- Fabric and Quilt loader profiles when their metadata can be resolved and their required artifacts are available.
- Installed Vanilla and cached Fabric/Quilt profiles can be launched offline when every required local file is present.
- The current UI/engine does **not** implement Forge or NeoForge installer processors, Modrinth/CurseForge browsing, mod management, or CurseForge file downloads.
- Historical IDs may appear in the catalog; visibility does not mean installability. Pre-Classic, Classic, Indev, Infdev and other formats without a supported Mojang metadata/launch path are not guaranteed to install or launch.
- No automated end-to-end Minecraft game launch matrix is currently part of CI. Third-party mods and modpacks may introduce additional compatibility requirements.

Install game modifications only from sources you trust.

## Build and test on Windows

Install:
1. .NET 10 SDK.
2. Inno Setup 6 if you need the installer.

From a PowerShell prompt or by running the supplied batch files:

```powershell
dotnet restore PotatoLauncher.sln
dotnet build PotatoLauncher.sln --configuration Release
dotnet test tests/PotatoLauncher.Tests/PotatoLauncher.Tests.csproj --configuration Release
./scripts/Build-Release.ps1 -Package Both
```

The build script restores and builds the solution, runs the actual xUnit test project, restores the Windows x64 runtime pack, and publishes the WPF app self-contained. It writes one publish directory:

`artifacts/publish/win-x64`

It then creates the requested packages:
- `artifacts/PotatoLauncher-<version>-Portable-win-x64.zip`
- `artifacts/installer/PotatoLauncher-<version>-Setup-win-x64.exe`
- `artifacts/SHA256SUMS.txt`

The portable package and installer use the same publish output. The installer does not require the .NET Framework 4.8 registry prerequisite.

For convenience:
- `build-portable.bat` builds and tests the solution, then creates the portable ZIP.
- `build-installer.bat` builds and tests the solution, then creates the installer.

## Releases

A push of a `v*` tag builds the self-contained Windows x64 packages and publishes them to the corresponding GitHub Release. A manual workflow dispatch can also target an existing or new release tag. CI runs restore, Release build and the actual xUnit tests before packaging.

Checksums in `SHA256SUMS.txt` are generated from the exact ZIP/installer files produced in that run. They are SHA-256 integrity hashes; they are not a malware scan or a code-signing certificate.

## Verification status and known limitations

The Windows CI pipeline is the authoritative build environment for WPF and Inno Setup. A successful compile and unit-test run does not by itself prove that the installer behaves correctly on every clean Windows image or that all Minecraft versions/modpacks launch successfully. The release acceptance matrix still requires real Windows VM checks for:
- fresh per-user installation without .NET Desktop Runtime;
- upgrade and uninstall while preserving LocalAppData and portable saves;
- launch of cached Vanilla and loader instances while disconnected;
- USB/folder portable mode on a writable drive;
- Java runtime download, checksum rejection, cancellation and reuse.

These checks must be recorded against an actual Windows VM before claiming the release is fully certified.
