# Potato Launcher 0.30.0

**Maintenance release** focused on reliability, safer file handling and correct hardware detection.

## What's new in 0.30.0

- Detect the actual CPU, GPU, installed RAM and Windows version instead of showing hardware values from one developer's PC.
- Run hardware detection away from the WPF UI thread so slow WMI queries do not freeze startup.
- Read Java version output asynchronously with a bounded timeout.
- Preserve the previous local Java runtime until a replacement has been extracted and validated.
- Back up damaged settings JSON rather than silently overwriting the only copy with defaults.
- Limit modpack archive entries and expanded size to reduce zip-bomb and disk-exhaustion risks.
- Update Windows installer, portable package and assembly version to 0.30.0.

## Features

- WPF launcher targeting .NET Framework 4.8.
- Local offline profiles (not Microsoft authentication).
- Historical version selection and modern metadata-based installation.
- Local Java runtime slots for Java 8, 17 and 21.
- Separate game instances and Modrinth/CurseForge export import support.
- Portable mode.

## Build on Windows

Requirements:
- Windows with .NET Framework 4.8 targeting pack.
- Visual Studio Build Tools with .NET desktop build tools.
- Inno Setup 6 for the installer.

Run `build-installer.bat` to build the application and installer, or `build-portable.bat` for a portable folder.

## GitHub Actions

Push a tag named `v0.30.0` to build and publish:
- `PotatoLauncher-0.30.0-Portable.zip`
- `PotatoLauncher-Setup-0.30.0.exe`

Branch builds also upload the Windows packages as workflow artifacts.

## Compatibility notes

- Offline profiles are local-only. They do not authenticate with Microsoft and cannot join servers that require online-mode authentication.
- Java 8 is commonly required by older Minecraft versions; newer versions may require Java 17 or 21.
- The installer checks for .NET Framework 4.8 but does not bundle it.
- Some very early Classic/Indev/Infdev builds do not provide modern Mojang version metadata and are not guaranteed to install through the current installer.
- CurseForge export manifests are imported, but downloading every referenced CurseForge mod is not implemented without the required API integration.
- Third-party mods and modpacks are executable code. Only install content from sources you trust.

## Security

- Network downloads use HTTPS.
- Files are checked against hashes when metadata provides them.
- Hash verification confirms integrity against the supplied metadata; it is not antivirus scanning.
- Modpack ZIP imports enforce entry-count and expanded-size limits and validate extraction paths.

## Current limitations

- Microsoft account authentication is not implemented.
- NeoForge and Quilt installation are not included.
- The launcher has not been validated on every Windows version or every historical Minecraft build. Build success does not replace real launch testing on target PCs.
