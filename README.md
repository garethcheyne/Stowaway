<p align="center">
  <img src="src/Stowaway.App/Assets/logo.png" alt="Stowaway" width="220" />
</p>

<h1 align="center">Stowaway</h1>

<p align="center">
  A modern Windows backup companion for your NAS.
  <br />
  <a href="https://github.com/garethcheyne/Stowaway">github.com/garethcheyne/Stowaway</a>
</p>

<p align="center">
  <img alt="platform" src="https://img.shields.io/badge/platform-Windows%2010%2F11-0078d4" />
  <img alt=".NET" src="https://img.shields.io/badge/.NET-9.0-512BD4" />
  <img alt="UI" src="https://img.shields.io/badge/UI-WPF%20%2B%20WPF--UI-2b579a" />
  <img alt="service" src="https://img.shields.io/badge/service-BackgroundService-6c757d" />
</p>

---

Stowaway keeps your laptop's working folders mirrored to a NAS in the background — on-site at home, paused automatically when you're out. Dev-aware exclusions skip the noise (`node_modules`, `bin`, `obj`, `__pycache__`, `target`, `.git`, …), an Archive tool reclaims local disk space after a verified copy, and the sync engine is hardened against the scariest failure mode of one-way mirrors: *"my local drive just got wiped — please don't propagate that to the NAS."*

## Features

- **Runs as a Windows Service** — syncs while the UI is closed or you're logged out.
- **Modern WPF + Fluent UI** desktop app (WPF-UI 4.x) with Dashboard, Folders, Archive, Logs, and Settings pages.
- **At-home detection** — the NAS host is probed on an interval; syncing auto-pauses when unreachable and resumes on reconnect.
- **Developer-aware exclusions** — preset categories (Node, .NET, Python, Rust, Go, Java, IDE/editor, Git, logs/temp, OS) toggleable per-folder.
- **Multiple folders** — any number of `Local → \\NAS\Backups\<sub-path>` pairs, each with independent settings.
- **Parallel file copies** with retry + exponential back-off (tuned for typical home SMB / 1 GbE).
- **Atomic writes** — files are written to `*.stowaway-tmp` then `File.Replace`'d so a crash mid-copy never leaves a half-file on the NAS.
- **Delete-mirroring with quarantine** *(opt-in per folder)* — deletes aren't permanent. Files disappear into `<NasRoot>\.stowaway-trash\<timestamp>\<folder>\…` and are aged out after a configurable retention (default 30 days).
- **Safety circuit breaker** — a sync run that would remove more than `X%` of the NAS-side files (default 25%, with an absolute minimum of 25 deletes) is refused. A separate guard refuses delete-mirroring if the local file count has collapsed below 20% of the last known good snapshot. If your drive is wiped, the NAS stays intact.
- **Per-run JSON logs** under `C:\ProgramData\Stowaway\logs\runs\` and a recent-runs table in the Logs page.
- **Start with Windows** — HKCU `Run` registration, launches minimised.
- **Archive tool** — pick a local folder, Stowaway verifies every file is on the NAS (size + mtime), then moves local copies to the Recycle Bin.
- **Storage dashboard** — local drive + NAS usage and per-folder in-sync status.

## Projects

| Project | Purpose |
|---|---|
| [`src/Stowaway.Core`](src/Stowaway.Core) | Shared library: config, logging, IPC contracts, sync engine, network probe, archive, exclusions, run-log store. |
| [`src/Stowaway.Service`](src/Stowaway.Service) | .NET 9 Worker Service hosting the sync engine and a named-pipe server. |
| [`src/Stowaway.App`](src/Stowaway.App) | WPF (.NET 9, WPF-UI) desktop client. |
| [`installer/`](installer) | Inno Setup script + PowerShell helper to publish and build the installer. |

## Build

```powershell
dotnet build src/Stowaway.App/Stowaway.App.csproj
dotnet build src/Stowaway.Service/Stowaway.Service.csproj
```

## Publish + installer

```powershell
pwsh ./installer/build-installer.ps1 -Version 1.0.0
```

The installer registers the service (`sc.exe create Stowaway …`), starts it on `auto`, and installs the UI shortcut.

## Data layout

Everything Stowaway persists lives under **`C:\ProgramData\Stowaway\`** so the service (LocalSystem) and the UI (your user) share a single writable location:

| Path | Contents |
|---|---|
| `C:\ProgramData\Stowaway\config.json` | Configuration (NAS root, folders, exclusions, safety thresholds, last-known-good snapshots). |
| `C:\ProgramData\Stowaway\logs\stowaway_YYYYMMDD.log` | Rotating text log (rolls at 10 MB, keeps 5 files). |
| `C:\ProgramData\Stowaway\logs\runs\<timestamp>_<runId>.json` | One file per sync cycle — files copied / quarantined / errors / safety-breaker outcome. |
| `<NasRoot>\.stowaway-trash\<timestamp>_<folder>\…` | Quarantined deletes on the NAS. Auto-purged after `QuarantineRetentionDays` (default 30). |

The Settings page has **Open data folder** and **Open run logs** buttons so you never have to remember those paths.

**IPC**: named pipe `Stowaway.Service.Pipe` (allow-list: `BUILTIN\Users`), line-delimited JSON.

## NAS layout

Given `NasRoot = \\192.168.0.75\Backups` and a folder with `Name = "Work"` and empty `NasRelativePath`, files mirror to `\\192.168.0.75\Backups\Work\…`. Set `NasRelativePath` per folder to override the NAS sub-path.

## How the safety breaker works

Each sync cycle, Stowaway builds a plan by enumerating the **local** folder (subject to exclusions) and the **NAS** side. The difference gives `ToCopy` and, when delete-mirroring is enabled for that folder, `ToDelete`. Before any delete is carried out:

1. **Local-empty guard.** If the local path is missing, unreachable, or the scan returned zero files but NAS has history — deletes are skipped entirely, the run is flagged `SafetyTripped`, and the NAS is left intact.
2. **Last-known-good collapse.** If the implied local file count (`NasFileCount − PlannedDeletes`) is below 20% of the last successful sync's file count, deletes are skipped.
3. **Percentage + absolute threshold.** Deletes only proceed when they represent less than `DeleteSafetyThresholdPercent` of the NAS-side files *or* are fewer than `DeleteSafetyMinAbsoluteDeletes` in absolute terms (defaults: 25% / 25 files). This lets a single file deletion through while stopping a pathological wave.

Any delete that *does* proceed is a **move to the NAS quarantine**, not an unlink. You always have `QuarantineRetentionDays` to rescue a file with plain Explorer.

## Roadmap

- Two-way sync mode (with conflict resolution)
- Per-folder cron-style schedules
- Bandwidth limiter
- Notifications on safety-breaker trips
- macOS / Linux sibling services

## License

MIT
