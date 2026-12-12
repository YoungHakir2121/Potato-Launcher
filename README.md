# Potato Launcher 0.20.0

**Version 0.20.0** — maintenance release focused on a cleaner launcher UI, safer downloads and reliable Windows packaging.

## 0.20.0 changes

- Refreshed the main window with a compact dark layout and separate game, instances, Java and graphics sections.
- Hardened Minecraft, Java and modpack downloads with HTTPS and temporary-file/hash verification where metadata provides hashes.
- Limited parallel asset downloads and avoided duplicate downloads of identical assets.
- Added local Java runtime management for Java 8, 17 and 21 without changing the system PATH.
- Updated Windows portable and installer package versioning to 0.20.0.

Portable-first WPF Minecraft launcher for Windows. Targets .NET Framework 4.8.

## 0.20.0 changes

- Added local Java runtime slots for Java 8, 17 and 21 using Eclipse Adoptium binary API.
- Java runtimes are stored under `data/runtime/java8`, `java17` and `java21` and do not modify PATH or system Java.
- The modern launch path reads the Minecraft metadata `javaVersion.majorVersion` and switches to a suitable saved/detected runtime when the currently selected Java is too old.
- Java 17/21 installation is blocked on 32-bit Windows with a clear explanation; Java 8 x86 remains available.
- Added an Inno Setup 6 installer definition with per-user installation, Start Menu shortcut, optional desktop shortcut, .NET Framework 4.8 check and optional portable-data mode.
- Added `build-installer.bat` and refreshed `build-portable.bat`.

## Installer

1. Install Visual Studio Build Tools with the .NET desktop build tools and .NET Framework 4.8 targeting pack.
2. Install Inno Setup 6.
3. Run `build-installer.bat` on Windows.
4. The generated installer is `Installer/PotatoLauncher-Setup-0.20.0.exe`.

The installer runs per-user (`PrivilegesRequired=lowest`) and defaults to data in `%LOCALAPPDATA%\PotatoLauncher`. During setup the user can select portable mode; the installer then writes `portable.flag`, so data is stored in `data` beside the EXE if that directory is writable. If not writable, the application safely falls back to LocalAppData.

## Portable build

Run `build-portable.bat` on Windows. Copy the complete `Portable` folder to a USB drive or another directory. `portable.flag` enables local data storage.

## Runtime and compatibility

- Java 8: legacy Beta/Alpha and older releases.
- Java 17: many Minecraft releases from 1.18 through 1.20.4.
- Java 21: Minecraft 1.20.5 and later.
- Runtime downloads require internet access and are sourced from Eclipse Adoptium.
- The launcher targets .NET Framework 4.8; the installer checks for it but does not bundle the framework.
- Offline profiles are local-only and do not authenticate with Microsoft or allow joining online-mode servers.

## Current limitations

- The launcher is not yet a fully self-contained single EXE. The setup program installs the WPF app; Java and Minecraft files are downloaded on demand.
- Microsoft account authentication, NeoForge and Quilt are not included.
- CurseForge mod file resolution still requires a configured API integration.
- Mod loaders and third-party modpacks can have special JVM/game arguments or platform rules not covered by every profile.
- Real Windows build and game launch tests must be performed on a Windows machine with MSBuild and Inno Setup 6.

## Security

- Java is downloaded from the Eclipse Adoptium API over HTTPS.
- Minecraft files are downloaded according to version metadata and hashes where available.
- Do not install modpacks from untrusted sources; mods are third-party executable code.

## GitHub Releases

Pushing a version tag such as `v0.20.0` starts the Windows build and, after a successful build, publishes these files to the GitHub Release:
- `PotatoLauncher-0.20.0-Portable.zip`
- `PotatoLauncher-Setup-0.20.0.exe`

The regular branch build continues to upload downloadable workflow artifacts. A Release is created only for a pushed `v*` tag.

## Build in the cloud (without Visual Studio on your laptop)

The repository includes `.github/workflows/build.yml`. After uploading this project to a GitHub repository:

1. Open the repository on GitHub and select **Actions**.
2. Select **Build Potato Launcher** and press **Run workflow** (or push a commit to `main`/`master`).
3. Wait for the workflow to finish successfully.
4. Open the completed run and download the artifact **PotatoLauncher-0.20.0-Windows**. It contains the portable ZIP and the setup EXE.

The compilation runs on a GitHub-hosted Windows machine; Visual Studio does not need to be installed on your Packard Bell laptop. A GitHub account and a repository containing these project files are required. The workflow builds the source; it does not prove the launcher has been tested in-game.
