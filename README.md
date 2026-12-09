<p align="center">
  <img src="assets/logo.png" width="96" alt="Tenssort Monitor logo">
</p>

<h1 align="center">Tenssort Monitor</h1>

<p align="center">
  A lightweight Windows system monitor and task manager, with an always-on-top mini monitor.<br>
  One small exe, about 15–35 MB of RAM, no installer and no background services.
</p>

![Overview](docs/overview.png)

## Features

- **Overview**: live 60-second graphs for CPU (total, per core, clock speed), memory (in use, committed, cached), GPU load, GPU memory, disk read/write and active time, and network download/upload.
- **Always-on-top mini monitor**: a small floating panel with icons, percentages and bars for **CPU, GPU, RAM, VRAM, disk and network**. It stays above all windows, including games in borderless mode, and never steals focus.
  - Drag it anywhere. It remembers its position.
  - Right-click it to choose a vertical or horizontal layout, set the opacity, or lock its position.
  - Double-click it to open the main window.
  - Toggle it with the **Mini monitor** button, **Ctrl+M**, the tray menu, or Settings.
- **Processes**: CPU, memory, GPU, GPU memory, disk I/O, threads, handles and priority for every process. Sort and search the list.
  - **End task** asks the program to close; **Kill process** and **Kill process tree** end it at once.
  - Change priority, or open the file's location.
- **Startup apps**: turn programs that start with Windows on or off. It uses the same reversible setting as Task Manager.
- **Watchdog**: automatic rules, for example "kill `chrome` if memory > 4000 MB for 30 s" or "notify me if any process (`*`) is above 90% CPU for 20 s". Rules never kill critical Windows processes.
- **Tray**: closing the window keeps it running in the tray. It can start with Windows.

<p>
  <img src="docs/mini-vertical.png" alt="Mini monitor, vertical layout" height="260">
  &nbsp;
  <img src="docs/mini-horizontal.png" alt="Mini monitor, horizontal layout" width="560">
</p>

## Download and run

1. Build it (below), or grab `TenssortMonitor.exe` from the Releases page if one is published.
2. Run `bin\TenssortMonitor.exe` and keep `TenssortMonitor.exe.config` next to it.

Requirements: Windows 10 or 11 (64-bit) with .NET Framework 4.x, which Windows already includes.

To end and inspect system processes and other users' processes, use **Settings → Restart as administrator**.

## Build from source

You don't need Visual Studio or the .NET SDK: the build uses the C# compiler that ships with Windows.

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1
```

The output is `bin\TenssortMonitor.exe`. The logo and icon live in `assets/`; `tools/make-logo.ps1` regenerates `logo.png` and `app.ico` from `assets/logo-source.webp`.

## Why it's light

- It reads data straight from native Windows APIs (`NtQuerySystemInformation`, PDH counters, `GlobalMemoryStatusEx`) instead of WMI or the .NET `PerformanceCounter` class.
- All processes are read in one system call per update.
- Graphs and icons are drawn directly with GDI+, so no image resources are loaded.
- When the window is hidden it samples less often (unless the mini monitor or a watchdog rule needs data) and returns its memory to Windows.

## Project layout

| Path | Contents |
| --- | --- |
| `src/Collector.cs` | Reads CPU, memory, GPU, disk, network and per-process data |
| `src/MainForm.cs` | Main window: pages, tray, main loop |
| `src/MiniMonitor.cs` | Always-on-top mini monitor and its vector icons |
| `src/Controls.cs` | Graph cards, navigation bar, fast virtual grid |
| `src/Actions.cs` | Ending processes, watchdog rules, startup apps, settings |
| `src/Native.cs` | Windows API declarations |
| `src/Theme.cs` | Dark theme, fonts, formatting helpers |

Settings are stored in `%APPDATA%\TenssortMonitor\settings.ini`.
