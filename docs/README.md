# Documentation index

The **root [README.md](../README.md) is the authoritative documentation for the current main-branch Potato Launcher 2.0 application**. It describes the merged .NET 10 WPF architecture, supported Windows target, per-user installation, portable mode, offline accounts, Java runtime management, build/release process and known limitations.

Historical documents are retained for context only:

- [RFC-POTATO-LAUNCHER-2.0.md](RFC-POTATO-LAUNCHER-2.0.md) — pre-merge design RFC; superseded by the implementation now on `main`.
- [ROADMAP-0.61.0.md](ROADMAP-0.61.0.md) — historical roadmap for the legacy 0.61.x application.
- [ROADMAP-0.60.0.md](ROADMAP-0.60.0.md), [ROADMAP-0.50.0.md](ROADMAP-0.50.0.md), [ROADMAP-0.40.0.md](ROADMAP-0.40.0.md) — older release history.

The release workflow for the current application is [../.github/workflows/build.yml](../.github/workflows/build.yml). The pre-merge `rewrite-v2.yml` workflow is branch-specific and is not the main-branch release pipeline.
