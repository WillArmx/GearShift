# GearShift 2.7.2

**Windows optimization made safe, reversible, and human.**

GearShift is a Windows 10/11 optimizer built in WPF and .NET 11. It brings together performance tweaks, system cleanup, RAM management, process control, startup management, and NVIDIA GPU tuning — all without requiring extra runtimes. Every change is tracked and reversible, so you can tune your system with confidence.

## Who is this for

GearShift is built for anyone who wants their Windows PC to run smoother — gamers looking for lower latency, power users debloating their system, or anyone who just wants their computer to feel faster without installing a dozen separate tools. It's designed for people who care about control and safety: nothing is applied blindly, and every tweak can be undone.

## What makes GearShift different

Most Windows optimizers are black boxes: they apply changes, leave clutter behind, and are hard to undo. GearShift takes a different approach:

- **Reversible by design** — Every tweak saves the previous state before changing anything. You can roll back any change individually, or restore everything at uninstall.
- **Two clean editions** — Use the **portable** ZIP (no installation, no resident engine, everything stays in one folder) or the **installer** (Program Files, background engine, optional startup with Windows).
- **Bilingual interface** — Spanish and English, switched instantly without restarting.
- **NVIDIA GPU tuning** — Real NVAPI telemetry, fan curves with hysteresis, and V/F curve editing with safety guards (manual fan control is locked on laptops).
- **Smart cleanup** — RAM optimization that protects active games, never touches the compositor, audio, shell, or your active window.
- **Turbo mode** — Boost the game you're playing right now with CPU, I/O, and EcoQoS priority adjustments.

## Key features

### Tweaks and profiles

Performance, network, system, and debloat tweaks organized by category. Each change saves its previous state when reversible, and profiles show the risk level so you know what you're getting into. Includes a network speed tweak that reviews the TCP window, network buffers, and QoS reservation.

### Turbo and game rules

Boost the game currently running with CPU priority, main thread boost, I/O priority, and EcoQoS exemption. Priority and affinity rules can be applied per program.

### NVIDIA GPU control

Telemetry, fan curves, and V/F curve reading via NVAPI. The V/F curve uses fixed points every 25 mV starting at 450 mV with a maximum voltage limit that flattens the curve for undervolting and thermal control. Input is validated, and manual fan control is blocked on laptops for safety. Fan curves use hysteresis to avoid constant switching. In Settings, you can choose whether the engine re-applies GPU customization at startup.

### Cleanup and RAM

A single automatic optimization combines working set trimming and Standby list purge when there's memory pressure, CPU is under 85%, and at least one minute has passed. With a game open, it protects the game and its child processes, trims only hidden secondary processes, and preserves Standby to avoid stutters — never touching the compositor, audio, shell, or active window. Manual cleanup and Standby purge are also available.

### Debloat

Remove Windows bloat safely:

- **Widgets and News Panel (Win11)** — Removes Web Experience Pack and Widgets Platform Runtime for all users, blocks the panel with Group Policy.
- **Xbox apps and Gaming Services** — Removes Xbox App, Game Bar, Identity Provider, and Gaming Services components.
- **Xbox Live services** — Disables XblAuthManager, XblGameSave, XboxNetApiSvc, and XboxGipSvc (reversible).
- **OneDrive** — Uninstalls the client, stops processes, removes the update task, disables auto-start and sync.
- **Microsoft Edge** — Disables the sidebar, shopping assistant, and sponsored new tab content via Group Policy.
- **AppX packages** — Remove individual provisioned and installed packages.

### Language

Interface available in Spanish and English. Switch instantly in **Settings → Interface language** without restarting. All interface text, dialogs, tweak names, and descriptions change immediately. New messages use the active language; existing log entries keep the language they were shown in.

### Safety and reversibility

- Every tweak that can be reversed saves its previous state first.
- At uninstall, choose **Full Remove** (restore all backed-up tweaks and delete configuration) or **Keep tweaks** (remove the app but leave settings and backups intact).
- The engine doesn't load NVAPI unless there are active curves, reuses process detection, and only checks telemetry on pages that display it.

## Two editions

| | Portable | Installer |
|---|---|---|
| **How to use** | Extract ZIP, run `GearShift.exe` as administrator | Install to `Program Files\GearShift` |
| **Configuration** | Saved in the same folder | `%AppData%\GearShift` |
| **Backups** | Same folder | `%ProgramData%\GearShift` |
| **Background engine** | No | Optional, can start with Windows |
| **Resident tasks** | None | Optional engine service |
| **Move it** | Take the whole folder | Fixed installation |
| **Uninstall** | Delete the folder | Uninstaller with Full Remove / Keep tweaks options |

## Requirements

- Windows 10 or Windows 11 (64-bit)
- .NET 11 runtime (bundled with the installer, self-contained)
- Administrator privileges (required for most tweaks)
- For NVIDIA GPU control: NVIDIA driver with NVAPI support
- On laptops, manual fan control is locked for safety

## Building from source

You need the .NET 11 SDK and Inno Setup 6 or later.

```powershell
pwsh -File ./build-release.ps1
```

This produces two separate outputs:

- `publish/win-x64` — for the installer
- `publish/GearShift-Portable-<version>.zip` — the portable ZIP

The ZIP carries a `.portable` marker and the installation carries `.installed`, so the two editions never mix.

### Changing the version

Version format is Major.Minor.Revision:

```powershell
pwsh -File ./bump-version.ps1 2.6.2            # explicit version
pwsh -File ./bump-version.ps1 -Part Revision   # bump revision from current
```

This updates `GearShift.csproj`, the Inno Setup installer script, and all readmes in one step. The in-app version is read from the assembly, so there are no version literals in C# code.

### Running tests

```powershell
dotnet run --project tests/GearShift.ModeTests/GearShift.ModeTests.csproj
dotnet run --project tests/GearShift.AuditTests/GearShift.AuditTests.csproj
```

### UI screenshot mode

Review the interface without saving real settings:

```powershell
GearShift.exe --ui-shot=<folder>
```

Accepts `--theme=dark|light`, `--ui-shot-width=<px>`, and `--ui-shot-height=<px>`. A debug build with `-p:SkipElevation=true` doesn't request administrator privileges.

## Project structure

```
GearShift.slnx              # Main solution (.NET 11)
bump-version.ps1            # Updates Major.Minor.Revision across project, installer, and readmes
build-release.ps1           # Publishes, packages the portable ZIP, and compiles the installer
src/GearShift/
├── Assets/                 # Icons and embedded Inter font
├── Converters/             # XAML value converters
├── Models/                 # Configuration, GPU, tweak, and process models
├── Services/               # Engine, NVAPI, backups, Turbo, RAM, cleanup
├── Setup/                  # Inno Setup script and .installed marker
├── Themes/                 # WPF styles and brushes
├── Tweaks/                 # Tweak catalog and profiles
├── ViewModels/             # ViewModels by domain
└── Views/                  # WPF pages, dialogs, and controls
tests/GearShift.ModeTests/  # Installed/portable mode detection tests
tests/GearShift.AuditTests/ # Robustness, effects, game engine, and phase 3 audits
```

## License

See the [LICENSE](LICENSE) file included with the application.
