# Potato Launcher 0.60.0 — Installation Engine & Quality Update

## Release goal
Turn the current installer into a cancellable, observable and recoverable pipeline; improve maintainability without replacing WPF/.NET Framework 4.8 or increasing the launcher's idle footprint. Preserve Windows 7/8/10/11 compatibility where the existing target framework permits it.

## Implemented during 0.60.0 development
- [x] Live CI request to Mojang's official version_manifest_v2.json.
- [x] Validate manifest v2 structure, unique version IDs, HTTPS metadata URLs and SHA-1 format.
- [x] Fetch and SHA-1 verify the latest release metadata and historical Beta 1.7.3 metadata in CI.
- [x] Validate metadata ID, client download descriptor and asset-index descriptor before installation.
- [x] Reject HTTP downgrade after redirects in the legacy download pipeline.
- [x] Extend legacy library rule matching to Windows architecture and OS-version expressions.
- [x] Generate SHA-256 checksums for Windows build packages.
- [x] Add CI concurrency cancellation so newer commits supersede older builds.

## P0 — Installation engine
- [ ] Introduce a shared install operation context: operation ID, cancellation token, stage, current item, completed bytes and total bytes.
- [ ] Add cancellation from UI through manifest lookup, downloads, hash checks, extraction and finalization.
- [ ] Report determinate byte progress where Content-Length is known; show indeterminate progress otherwise.
- [ ] Show current stage/file, downloaded/total MB, speed and estimated time only when enough data exists.
- [ ] Add bounded exponential retry for transient HTTP/network/5xx/timeouts; never retry invalid metadata, 4xx (except 408/429), or hash mismatch without re-fetching metadata.
- [ ] Resume partial downloads only when server range support and validator (ETag/Last-Modified) make it safe; otherwise restart cleanly.
- [ ] Ensure cancellation/failure cleans temporary files and never leaves success markers; preserve last known-good install during repair.
- [ ] Add a Repair action that revalidates files against metadata and downloads only missing/corrupt content.

## P0 — Metadata and compatibility
- [x] Validate manifest structure, unique/safe version IDs, official metadata hosts and SHA-1 fields; validate selected version ID, client descriptor and asset-index descriptor. Full schema validation for every library/object remains open.
- [ ] Validate asset index IDs, object hashes/sizes, library coordinates, URLs and rule structures.
- [x] Enforce HTTPS after redirects in the legacy installer; reject HTTP downgrade.
- [ ] Implement complete Mojang library rules for OS, architecture and feature flags (legacy installer now checks Windows, architecture and OS-version regex; full feature-flag evaluation remains open).
- [ ] Separate legacy and modern argument expansion; support both legacy minecraftArguments and modern arguments safely.
- [ ] Add explicit compatibility handling for Classic/Indev/Infdev/Alpha/Beta/Release; clearly label unsupported metadata rather than guessing.
- [ ] Verify Java major version and architecture against selected Minecraft version; explain mismatches before launch.

## P0 — Code quality and architecture
- [ ] Split MainWindow code-behind into focused partials/services: installation, instances, Java/system, graphics and account/profile.
- [ ] Extract shared HTTP download, hash, safe-path, atomic-file and retry helpers; remove duplicated implementations.
- [ ] Use typed models instead of Dictionary<string, object> for settings, instance manifests and version metadata where practical.
- [ ] Add structured launcher logs with rotation, redaction of tokens/secrets and a one-click "Open logs folder".
- [ ] Add a single operation coordinator to prevent overlapping install/repair/launch operations and make button states consistent.
- [ ] Keep UI virtualization/lightweight controls; no heavy UI framework, animations or background polling.

## P1 — Instances and usability
- [ ] Instance manager: create, rename, duplicate, delete (with confirmation), open folder and set per-instance memory/Java/arguments.
- [ ] Show installed version, loader, directory size and integrity status.
- [ ] Add per-instance launch settings without breaking global defaults.
- [ ] Add "Open game directory", "Open logs", "Copy crash report" and useful error details.
- [ ] Add optional low-memory presets for 1–2 GB, 4 GB and 8+ GB systems; never allocate more RAM than safely available.
- [ ] Add graphics profiles for Intel integrated GPUs and legacy clients, with reversible config backups and no driver modification.
- [ ] Add safe JVM preset selection (conservative defaults, user-editable advanced arguments).

## P1 — Tests and release confidence
- [ ] Add automated tests for URL/redirect policy, path containment, metadata validation, hashes, retries, cancellation and archive limits.
- [ ] Use local test HTTP fixtures for timeout, 404, 429, 500, interrupted transfer, wrong hash and range-resume cases.
- [ ] Add metadata fixtures for representative Classic/Alpha/Beta/Release versions and modern argument formats.
- [x] Run a live Mojang metadata API smoke test before packaging; unit/fixture tests and failure-result upload remain open.
- [ ] Add CI smoke checks that the EXE and both release packages exist and are non-empty.
- [x] Generate SHA-256 checksums and include them in build artifacts and release asset configuration; final tagged-release verification remains open.
- [ ] Keep release workflow single-build: compile once, package portable and installer from the same output, then attach both assets.

## P2 — Optional integrations (only after core is stable)
- [ ] Define a provider abstraction for authenticated accounts; do not store passwords.
- [ ] Research Microsoft/Minecraft authentication requirements and implement only through the official device-code flow.
- [ ] Add mod-loader installers behind isolated providers (Fabric/Forge first; NeoForge/Quilt only after compatibility tests).
- [ ] Do not add a third-party mod marketplace or automatic mod downloads in this release.

## Explicit non-goals
- No driver patching, registry tweaks or claims of guaranteed FPS gains.
- No antivirus claims; HTTPS and hashes verify transport/integrity, not benign behavior.
- No mandatory telemetry, auto-updater or heavyweight UI dependencies.
- No removal of offline profiles.

## Suggested implementation order
1. Tests + shared download/path/hash primitives.
2. Install operation context, cancellation and byte progress.
3. Retry, safe resume and repair.
4. Metadata/rules/launch compatibility.
5. Logs and MainWindow code-behind decomposition.
6. Instance manager and per-instance settings.
7. Graphics presets and low-memory recommendations.
8. CI/package verification and release notes.

## Acceptance criteria
- A user can cancel an install at any stage without corrupting an existing working installation.
- A retryable network failure recovers within a bounded policy; integrity failures never silently pass.
- Progress accurately reports stage and bytes when measurable.
- Repair downloads only missing or invalid files and preserves good files.
- Tests cover security boundaries and failure paths, not only happy paths.
- No regression to offline profiles, portable mode or the existing low-resource UI.
- CI builds one consistent binary output and publishes portable ZIP, installer EXE and SHA-256 checksums.
