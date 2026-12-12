# Potato Launcher 0.61.0

**Launch compatibility, instance management and diagnostics update.**

## What's new in 0.61.0

- Evaluate Mojang OS, architecture, version and feature rules in order; the last matching rule wins and malformed rule metadata fails closed.
- Merge launch arguments from the inherited Minecraft profile and its Fabric/Forge overlay so loader-specific JVM options do not discard base game arguments.
- Detect an existing classpath option before adding a fallback classpath, avoiding duplicate `-cp` arguments.
- Quote Windows process arguments correctly, including spaces, embedded quotes and paths ending in a backslash.
- Validate a selected profile ID and instance directory before using them in file-system paths.
- Add an instance manager with one-click folder access and guarded instance deletion; deletion is blocked while the tracked game process is running from that instance.
- Add a local rotating launcher log and an interface action to open its folder. Logs remain on the device; there is no telemetry upload.
- Automatically persist the Java runtime chosen to satisfy a version's declared requirement.
- Add 1536 MB and 2048 MB memory presets for systems that can spare the memory.
- Add CI regression tests for Mojang launch rules and Windows argument quoting.
- Retain Java 25 support, legacy asset layout restoration, path validation and PR build checks from the 0.60.x reliability work.

## Features

- WPF launcher targeting .NET Framework 4.8.
- Local offline profiles (not Microsoft authentication).
- Official Mojang version catalog, including releases, snapshots, Beta and Alpha metadata.
- Legacy client, library, native and asset installation, with repair by verifying existing files during installation.
- Local Java runtime slots for Java 8, 17, 21 and 25.
- Separate game instances and Modrinth/CurseForge export import.
- Fabric and Forge client installer integration.
- Per-instance folder access and safe deletion.
- Portable mode.
- Local launcher diagnostics with log rotation.

## Launch behavior and compatibility

- Modern profiles use inherited version metadata and the Mojang JVM/game argument model, including Windows rule evaluation and offline feature defaults.
- Fabric/Forge profiles inherit base Minecraft arguments and add their own loader arguments.
- Older versions that provide `minecraftArguments` continue to use the legacy argument path.
- Java selection is checked against the selected profile's declared Java major version. The bundled installer supports Java 8, 17, 21 and 25 on 64-bit Windows (Java 8 is also available on 32-bit Windows).
- Offline profiles are local-only. They do not authenticate with Microsoft and cannot join servers that require online-mode authentication.
- Very early Classic/Indev/Infdev versions without modern Mojang version metadata are not guaranteed to install or launch.

## Modpack import notes

- Modrinth `.mrpack` imports download client-side files when the archive provides HTTPS URLs and SHA-1/SHA-512 checksums, and extract the package overrides.
- CurseForge export ZIPs import the manifest and overrides. Downloading every CurseForge file is not implemented because that workflow requires provider API integration.
- NeoForge and Quilt installers are not included in this release.
- Third-party mods and modpacks are executable code. Only install content from sources you trust.

## Mojang API and download sources

The launcher uses Mojang's official Java Edition version manifest:

- `https://piston-meta.mojang.com/mc/game/version_manifest_v2.json`
- The manifest provides per-version JSON URLs and SHA-1 checksums.
- Version JSON provides client, library and asset-index descriptors.
- Asset objects are downloaded from `https://resources.download.minecraft.net/<first-two-sha1>/<sha1>`.

The CI smoke test checks the live manifest, verifies metadata SHA-1 values, checks the current release and historical Beta 1.7.3 metadata, including asset-index hashes and representative library descriptors. A separate core test checks launch-rule evaluation and Windows argument quoting. These are regression and metadata checks, not a complete in-game test matrix.

## Build on Windows

Requirements:
- Windows with .NET Framework 4.8 targeting pack.
- Visual Studio Build Tools with .NET desktop build tools.
- Inno Setup 6 for the installer.

Run `build-installer.bat` to build the application and installer, or `build-portable.bat` for a portable folder.

## GitHub Actions

Push a tag named `v0.61.0` to build and publish:
- `PotatoLauncher-0.61.0-Portable.zip`
- `PotatoLauncher-Setup-0.61.0.exe`
- `SHA256SUMS.txt`

Pull requests and branch builds run the Mojang API smoke test, launch-core regression tests, Windows Release build and installer/package preparation. The artifacts include the portable archive, installer and SHA-256 checksums.

## Security and diagnostics

- Network downloads use HTTPS and reject HTTPS-to-HTTP redirects.
- Version metadata and downloadable files are checked against supplied hashes when available.
- ZIP imports enforce entry-count and expanded-size limits and validate extraction paths.
- Modern logging-config paths, selected profile IDs and instance directories are validated before use.
- Launcher logs are stored locally in the configured data directory under `logs/launcher.log`; one previous log is retained when the 2 MB rotation threshold is reached.
- Hash verification confirms integrity against supplied metadata; it is not antivirus scanning.

## Current limitations

- Microsoft account authentication is not implemented.
- CurseForge file downloads, NeoForge and Quilt installation are not included.
- The CI workflow does not launch Minecraft itself. Actual launch behavior still needs testing with different Windows versions, Java distributions, GPU drivers, Minecraft releases and modpacks.
- Offline mode is not suitable for servers that require Microsoft authentication.
- Loader compatibility can vary by Minecraft/Forge/Fabric release. A successful installer exit does not guarantee every third-party modpack is launchable.
