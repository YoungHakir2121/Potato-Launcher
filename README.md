# Potato Launcher 0.40.0

**Installation Engine update** focused on safer, repeatable Minecraft installs.

## What's new in 0.40.0

- Cache Mojang's official version manifest for six hours instead of fetching it on every installation.
- Validate version IDs and keep metadata-provided library paths inside the selected game directory.
- Use unique temporary download files to avoid collisions between interrupted or concurrent downloads.
- Re-check cached asset objects against their SHA-1 instead of trusting file existence.
- Remove the install-complete marker before a repair/install attempt and write a fresh marker atomically only after the required stages finish.
- Keep HTTPS-only downloads and verify supplied SHA-1 hashes before replacing destination files.
- Update Windows installer, portable package and assembly version to 0.40.0.

## Features

- WPF launcher targeting .NET Framework 4.8.
- Local offline profiles (not Microsoft authentication).
- Historical version selection using Mojang's official metadata catalog.
- Legacy client, library, native and asset installation.
- Local Java runtime slots for Java 8, 17 and 21.
- Separate game instances and modpack import.
- Portable mode.

## Build on Windows

Requirements:
- Windows with .NET Framework 4.8 targeting pack.
- Visual Studio Build Tools with .NET desktop build tools.
- Inno Setup 6 for the installer.

Run `build-installer.bat` to build the application and installer, or `build-portable.bat` for a portable folder.

## GitHub Actions

Push a tag named `v0.40.0` to build and publish:
- `PotatoLauncher-0.40.0-Portable.zip`
- `PotatoLauncher-Setup-0.40.0.exe`

Branch builds upload Windows packages as workflow artifacts.

## Compatibility notes

- Offline profiles are local-only. They do not authenticate with Microsoft and cannot join servers that require online-mode authentication.
- Java 8 is commonly required by older Minecraft versions; newer versions may require Java 17 or 21.
- The installer checks for .NET Framework 4.8 but does not bundle it.
- Some very early Classic/Indev/Infdev builds do not provide modern Mojang version metadata and are not guaranteed to install.
- Modern launch argument expansion and mod-loader launch compatibility remain incomplete.
- CurseForge export manifests are imported, but downloading every referenced CurseForge mod is not implemented without the required API integration.
- Third-party mods and modpacks are executable code. Only install content from sources you trust.

## Security

- Network downloads use HTTPS.
- Files are checked against metadata hashes when supplied.
- Hash verification confirms integrity against the supplied metadata; it is not antivirus scanning.
- Modpack ZIP imports enforce entry-count and expanded-size limits and validate extraction paths.

## Current limitations

- Microsoft account authentication is not implemented.
- NeoForge and Quilt installation are not included.
- Cancellation, granular byte-level progress and automated installer tests are still planned.
- The launcher has not been validated on every Windows version or every historical Minecraft build. CI build success does not replace real launch testing on target PCs.
