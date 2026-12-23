# Potato Launcher 0.61.0 — Launch Compatibility & Instance Tools

> **Historical roadmap only.** This document describes the legacy 0.61.x application. It is not the current main-branch application or its release specification. See the root [README.md](../README.md) for the merged .NET 10 WPF launcher.

## Release goal
Improve modern Minecraft and Fabric/Forge profile launching, make imported instances easier to manage, and give users useful local diagnostics without replacing WPF or .NET Framework 4.8.

## Implemented in 0.61.0

### Launch compatibility
- [x] Evaluate Mojang rule lists in source order; the last matching allow/disallow action wins.
- [x] Match Windows OS name, architecture and OS-version regular expressions.
- [x] Evaluate known offline feature flags against explicit false defaults; reject unsupported true feature requirements.
- [x] Fail closed when rule metadata is malformed.
- [x] Merge JVM and game arguments from inherited base metadata and loader overlays, oldest profile first.
- [x] Preserve legacy `minecraftArguments` fallback for profiles that have not migrated to modern argument metadata.
- [x] Detect existing `-cp`, `-classpath` and `--class-path` options before adding a fallback classpath.
- [x] Add `-Djava.library.path` only when the profile has not already supplied it.
- [x] Quote every Windows process argument using the C runtime quoting rules, including embedded quotes and trailing backslashes.
- [x] Resolve `game_assets`, `auth_session`, `classpath`, version, user and logging placeholders for modern launch arguments.
- [x] Select and persist the Java runtime required by the selected profile.
- [x] Validate selected version identifiers and instance paths before file access.

### Instances and diagnostics
- [x] Open the selected instance folder from the UI.
- [x] Delete a selected instance only after confirmation and only when its tracked game process is not running from that instance.
- [x] Track the game process and log its PID and exit code.
- [x] Add local launcher logs with a 2 MB rotation threshold and one retained backup.
- [x] Add a UI action to open the logs folder.
- [x] Log catalog, install, import, loader and launch successes/failures.
- [x] Keep logging best-effort so a disk/logging failure cannot prevent game startup.

### Quality and release
- [x] Add regression tests for ordered Mojang rules, OS/architecture matching, feature flags, malformed rule data and Windows argument quoting.
- [x] Run core regression tests in GitHub Actions before building.
- [x] Bump assembly, installer and package versions to 0.61.0.
- [x] Update README and release documentation.

## Deferred beyond 0.61.0

### Instance profiles
- [ ] Per-instance Java path and memory override settings.
- [ ] Rename and duplicate instance actions.
- [ ] Display per-instance disk size and integrity status.
- [ ] Import and export a Potato Launcher instance manifest with user settings.

### Installation engine
- [ ] Aggregate byte progress across all files, rather than only per-file progress.
- [ ] Safe resume using HTTP Range plus ETag/Last-Modified validation.
- [ ] A dedicated Repair button separate from Install; the current Install action already verifies and re-fetches damaged files.
- [ ] Full asset-index validation and exhaustive validation of every library descriptor.
- [ ] Test fixtures for HTTP 404, 429, 500, timeout, interrupted download and checksum mismatch.

### Compatibility and integrations
- [ ] Verify and improve game launch support across representative Vanilla, Fabric and Forge versions on real Windows machines.
- [ ] Microsoft account device-code authentication through the official authentication flow.
- [ ] CurseForge file downloads through the provider's supported API integration.
- [ ] NeoForge and Quilt installers after isolated compatibility tests.
- [ ] Additional Java major versions when required by future Minecraft metadata.

## Acceptance checks for 0.61.0
- [x] Windows CI compiles the Release app.
- [x] Windows CI runs Mojang metadata smoke checks.
- [x] Windows CI runs launch-rule and Windows command-line regression tests.
- [x] Windows CI prepares the portable archive and compiles the Inno Setup installer.
- [x] Windows CI generates SHA-256 checksums and uploads all build artifacts.
- [ ] Launch representative old and modern vanilla versions in a real Windows environment.
- [ ] Launch representative Fabric and Forge modpacks in a real Windows environment.

## Explicit non-goals
- No driver patching, registry tweaks or promises of guaranteed FPS gains.
- No antivirus claims; HTTPS and hashes verify transport/integrity, not benign behavior.
- No mandatory telemetry or background updater.
- No removal of offline profiles.
