# Potato Launcher 0.40.0 — Installation Engine Roadmap

## Release goal

Make Minecraft installation predictable and diagnosable before adding more UI features. The release is complete when a clean install can resolve metadata, download the client, libraries, native files and assets, verify available checksums, and recover from an interrupted download.

## Scope (in order)

### P0 — Version catalog and metadata
- [ ] Introduce a version catalog model instead of reading ComboBox tags as the source of truth.
- [ ] Load Mojang's version manifest once, cache it, and expose release/snapshot/old_beta/old_alpha groups.
- [ ] Preserve direct support for known historical IDs; report versions absent from official metadata instead of silently substituting another version.
- [ ] Validate every metadata URL as HTTPS and every relative file path as rooted inside the selected game directory.
- [ ] Add metadata schema checks and useful error messages for missing client downloads, libraries, asset indexes or mainClass.

### P0 — Reliable installer pipeline
- [ ] Split installation into explicit stages: metadata, client, libraries, natives, asset index, assets, final validation.
- [ ] Verify SHA-1/SHA-256 whenever metadata supplies a checksum; never claim a file is verified when no checksum exists.
- [ ] Download to unique temporary files and atomically replace only after validation.
- [ ] Reuse valid files already in the shared cache.
- [ ] Limit concurrency to a configurable low-end default (2–3 workers).
- [ ] Add cancellation and retry for transient network errors.
- [ ] Record failed URL, destination, stage and exception in the log.
- [ ] Write an install-complete marker only after all required stages succeed.

### P1 — Legacy compatibility
- [ ] Build a compatibility matrix for Classic, Indev, Infdev, Alpha, Beta and Release.
- [ ] Separate legacy metadata/launch rules from modern Mojang arguments.
- [ ] Verify Java major and architecture per version family.
- [ ] Handle old versions that do not provide modern asset-index metadata.
- [ ] Test native extraction and classpath generation on 32-bit and 64-bit Windows where possible.

### P1 — User experience
- [ ] Show stage, current file, completed/total bytes, speed and overall progress.
- [ ] Disable conflicting install/launch actions while an operation is active.
- [ ] Add Cancel and Retry actions.
- [ ] Display a short actionable error with a link to the detailed log.
- [ ] Keep the UI responsive; all network, hashing and archive work must run off the WPF dispatcher.

### P1 — Tests and release checks
- [ ] Add a test project for path validation, metadata parsing, rule evaluation, hash verification and argument expansion.
- [ ] Add small fixture metadata for old and modern versions; tests must not require downloading Minecraft.
- [ ] Add CI steps to run tests before packaging.
- [ ] Run smoke tests on Windows 10 x64 and, if available, Windows 7/8 and 32-bit Windows.
- [ ] Verify a fresh install, repair of a corrupted file, interrupted download and relaunch after reboot.

## Explicitly out of scope for 0.40.0

- Microsoft account authentication.
- New mod loaders and modpack marketplace features.
- UI redesign or themes.
- Automatic FPS promises or driver modification.
- Full support for every experimental/unsupported historical build.

## Acceptance criteria

1. A supported version installs from an empty game directory.
2. Re-running installation reuses verified files and repairs corrupted files.
3. A failed download never replaces a previously valid file.
4. Cancel leaves no install-complete marker and a later retry can resume safely.
5. Unsupported metadata fails with a clear explanation.
6. The UI stays responsive throughout installation.
7. CI compiles the app and passes the automated tests.

## Development workflow to reduce rework

1. Implement and test one installer stage at a time.
2. Keep UI code limited to collecting inputs and displaying progress; put install logic in services.
3. Use fixtures for metadata tests; reserve live downloads for a small smoke-test matrix.
4. Make one logical change per commit and wait for its CI result before starting dependent work.
5. Do not change the version number until the release acceptance checklist passes.
