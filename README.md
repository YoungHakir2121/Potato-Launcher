# Potato Launcher 0.60.0

**Mojang metadata validation and installation reliability update.**

## What's new in 0.60.0

- Validate the official Mojang version manifest v2 before using or caching it: unique safe version IDs, official metadata hosts, and valid SHA-1 fingerprints.
- Verify that downloaded per-version JSON matches the selected version ID and the SHA-1 advertised by the manifest.
- Validate client and asset-index descriptors before installation.
- Cancel installations from the UI; active HTTP requests are aborted and temporary downloads are cleaned.
- Display per-file download progress, transfer speed and estimated remaining time when the server reports a content length.
- Retry transient network failures up to three times with increasing delays; permanent HTTP errors and checksum mismatches are not silently retried.
- Reuse already downloaded files only after SHA-1 verification; invalid or missing files are fetched again, so running Install also repairs a damaged installation.
- Harden modern launch library paths, HTTPS redirects and native archive extraction limits.
- Check operating-system, architecture and version conditions in legacy library rules.
- Follow HTTPS redirects only; reject a redirect that downgrades a download to HTTP.
- Add a live CI smoke test against Mojang's manifest, current release and historical Beta 1.7.3 metadata, including asset-index hashes and representative library descriptors.
- Generate SHA-256 checksums for release packages and publish `SHA256SUMS.txt` with tagged releases.
- Keep the launcher lightweight and compatible with the existing WPF/.NET Framework 4.8 target.

## Features

- WPF launcher targeting .NET Framework 4.8.
- Local offline profiles (not Microsoft authentication).
- Historical version selection using Mojang's official version metadata catalog.
- Legacy client, library, native and asset installation.
- Local Java runtime slots for Java 8, 17, 21 and 25.
- Separate game instances and modpack import.
- Portable mode.

## Mojang API and download sources

The launcher uses Mojang's official Java Edition version manifest:

- `https://piston-meta.mojang.com/mc/game/version_manifest_v2.json`
- The manifest provides per-version JSON URLs and SHA-1 checksums.
- Version JSON provides client, library and asset-index descriptors.
- Asset objects are downloaded from `https://resources.download.minecraft.net/<first-two-sha1>/<sha1>`.

The CI smoke test checks the live manifest, verifies metadata SHA-1 values, checks the current release and Beta 1.7.3 descriptors, and fails the build if the expected API structure changes. This test validates API availability/schema, not a complete in-game launch.

## Build on Windows

Requirements:
- Windows with .NET Framework 4.8 targeting pack.
- Visual Studio Build Tools with .NET desktop build tools.
- Inno Setup 6 for the installer.

Run `build-installer.bat` to build the application and installer, or `build-portable.bat` for a portable folder.

## GitHub Actions

Push a tag named `v0.60.0` to build and publish:
- `PotatoLauncher-0.60.0-Portable.zip`
- `PotatoLauncher-Setup-0.60.0.exe`
- `SHA256SUMS.txt`

Branch builds upload Windows packages and checksums as workflow artifacts. The CI job checks Mojang's live metadata API before compiling.

## Compatibility notes

- Offline profiles are local-only. They do not authenticate with Microsoft and cannot join servers that require online-mode authentication.
- Java 8 is commonly required by older Minecraft versions; newer versions may require Java 17, 21 or 25 (Minecraft 26.1+).
- The installer checks for .NET Framework 4.8 but does not bundle it.
- Some very early Classic/Indev/Infdev builds do not provide modern Mojang version metadata and are not guaranteed to install.
- Modern launch argument expansion and mod-loader launch compatibility remain incomplete.
- CurseForge export manifests are imported, but downloading every referenced CurseForge mod is not implemented without the required API integration.
- Third-party mods and modpacks are executable code. Only install content from sources you trust.

## Security

- Network downloads use HTTPS and reject HTTPS-to-HTTP redirects.
- Version metadata is checked against Mojang's manifest SHA-1.
- Downloaded files are checked against metadata hashes when supplied.
- Hash verification confirms integrity against supplied metadata; it is not antivirus scanning.
- Modpack ZIP imports enforce entry-count and expanded-size limits and validate extraction paths.

## Current limitations

- Microsoft account authentication is not implemented.
- NeoForge and Quilt installation are not included.
- Installation cancellation, granular byte-level progress, safe resume and automated installer unit tests are still planned.
- The launcher has not been validated on every Windows version or every historical Minecraft build. CI API and build checks do not replace real launch testing on target PCs.
