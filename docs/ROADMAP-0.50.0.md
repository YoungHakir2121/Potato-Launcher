# Potato Launcher 0.50.0 — Installer hardening roadmap

## Release focus
Harden the existing legacy installation path before adding marketplace or authentication features. This release adds bounded native archive extraction and stricter download metadata validation.

## Implemented in 0.50.0
- [x] Reject malformed SHA-1 values when metadata supplies a checksum.
- [x] Limit native archive extraction to 10,000 entries.
- [x] Limit each extracted native file to 64 MiB and total expanded data to 256 MiB.
- [x] Reject symbolic links and unsafe native archive filenames.
- [x] Keep native extraction constrained to the version's native directory.
- [x] Update assembly, UI title, installer, portable package and CI naming to 0.50.0.

## Remaining priorities
### P0 — Installer lifecycle
- [ ] Add cancellation tokens through metadata, download, hashing and extraction stages.
- [ ] Add bounded retry for transient network failures without retrying invalid metadata or hash mismatches.
- [ ] Report stage, current file, completed bytes, total bytes and transfer speed.
- [ ] Ensure failed or cancelled installs never leave a completion marker.

### P0 — Metadata correctness
- [ ] Validate required version fields and client/library/asset descriptors before starting downloads.
- [ ] Validate asset-index IDs and every object descriptor before parallel work begins.
- [ ] Apply Mojang library rules using OS, architecture and feature flags rather than OS name alone.
- [ ] Verify redirected download destinations remain HTTPS.

### P1 — Historical compatibility
- [ ] Separate legacy launch argument handling from modern argument expansion.
- [ ] Build a fixture matrix for Classic, Indev, Infdev, Alpha, Beta and Release metadata.
- [ ] Test 32-bit and 64-bit native selection and classpath generation.

### P1 — Tests and CI
- [ ] Add a .NET Framework-compatible test project for path validation, metadata validation, archive limits and hash verification.
- [ ] Run tests before packaging.
- [ ] Smoke-test a fresh install, repair, corrupt cache and interrupted download on Windows.

## Explicitly out of scope
- Microsoft account authentication.
- Modpack marketplace and automatic third-party mod downloads.
- Driver modification or guaranteed FPS improvements.

## Acceptance criteria
1. Invalid checksum metadata is rejected before the destination file is replaced.
2. Oversized or unsafe native archives fail without writing outside the native directory.
3. A failed installation does not create a success marker.
4. CI builds the application and runs automated installer tests.
5. Release notes accurately distinguish implemented features from remaining work.
