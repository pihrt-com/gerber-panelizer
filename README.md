# Gerber Panelizer

[![Latest release](https://img.shields.io/github/v/release/pihrt-com/gerber-panelizer?display_name=tag&sort=semver&label=release)](https://github.com/pihrt-com/gerber-panelizer/releases/latest)
[![Windows x64](https://img.shields.io/badge/platform-Windows%2010%20%7C%2011%20x64-0078D4?logo=windows&logoColor=white)](https://github.com/pihrt-com/gerber-panelizer/releases/latest)
[![.NET 8](https://img.shields.io/badge/.NET-8.0-512BD4?logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/en-us/download/dotnet/8.0)
[![License: GPL v3](https://img.shields.io/badge/License-GPL%20v3-blue.svg)](LICENSE)
[![Unsigned builds](https://img.shields.io/badge/Windows%20builds-unsigned%20%2F%20SmartScreen%20notice-orange)](SECURITY.md)

**English** | [Česky](README.cs.md)

Gerber Panelizer is a lightweight Windows desktop application for preparing printed-circuit-board manufacturing panels. It imports manufacturing data exported from tools such as Autodesk Fusion, renders and filters the board layers, arranges multiple boards on a milling-machine work area, and exports one production ZIP package containing Gerber and Excellon files. The complete interface is available in Czech, English, German, and French.

See [CHANGELOG.md](CHANGELOG.md) for the version history and release notes.

> [!WARNING]
> **Current releases are not code-signed.** Windows SmartScreen may therefore display a warning for both the portable EXE and the MSI installer. Download only from this repository's [GitHub Releases](https://github.com/pihrt-com/gerber-panelizer/releases), verify the published SHA-256 checksum, and run it only if you trust that release. A publicly trusted code-signing certificate is required to resolve this properly; even a newly signed publisher can need time to establish SmartScreen reputation. See the [security and installation notice](SECURITY.md).

## Project status

The application is implemented as a self-contained Windows x64 executable. It processes common metric and inch RS-274X Gerber and Excellon input locally without requiring a cloud service.

## Screenshots

### Version 0.3.3 interface

![Language selector with four supported interface languages](docs/images/v0.3.3-language-selector.png)

The entire interface can be switched between Czech, English, German, and French. The following screenshots show the Czech interface from version 0.3.3.

![Panelized PCB work area](docs/images/v0.3.3-panelized-cs.png)

The main screen shows imported boards, visible manufacturing layers, the machine work area, panelization controls, print preview, ZIP export, and status details.

![Direct Wegstr machine control](docs/images/v0.3.3-wegstr-control-cs.png)

Direct Wegstr control prepares current-panel operations without an intermediate export and provides connection, positioning, probing, and machining controls.

![Machine and panel settings](docs/images/v0.3.3-settings-machine-cs.png)

Settings provide the interface language, named machine work-area presets, safety margin, board spacing, Bottom mirror policy, automatic rotation, individual layer colours, and settings import/export.

![Panel print preview](docs/images/v0.3.3-print-preview-cs.png)

## Core capabilities

- Import ZIP, RAR, and individual Gerber/Excellon files.
- Interactive cached layer preview with an immediate post-import staging area, per-board visibility switches, rectangle multi-selection, highlighted group dragging, a 100-step board-move Undo/Redo history with Ctrl+Z and Ctrl+Y, mouse-wheel zoom, manual dragging into or out of the panel, right-click board/layer details, continuous 45-degree trace rendering, circular, rectangular, and obround SMT pad flashes, and configurable HEX colours with a click-to-select palette. Board dragging and history commands are disabled while Wegstr machining or manual movement is active.
- Named milling work-area presets with X/Y dimensions, switched directly in the layer panel; the active preset is used consistently for preview, panelization, printing, and export.
- Top, Bottom, or both-side production selection; optional Bottom Mirror X or Mirror Y is applied consistently to preview, Gerber, Excellon, project data, and G-code.
- Panel export as one production ZIP package containing per-layer Gerbers and merged Excellon drilling data, with safe confirmation before replacing an existing ZIP and a success dialog showing its final location.
- Separate TrackMaker export as a flat ZIP with conventional Gerber layer extensions and Excellon drilling data, intended for importing the complete board rather than importing layers one by one.
- Legacy inch `M72`/`.drd` drilling support and explicit decimal metric Excellon output for reliable TrackMaker import.
- Separate Wegstr ZIP export with `01-copper-isolation.txt`, optional `02-drill.txt`, and optional `03-board-outline.txt`; it uses negative Y from the top-left origin as in the supplied Wegstr samples and exposes depths, isolation offset, outline-cutter diameter, feeds, spindle speed, and tool number in Settings. By default, `01-copper-isolation.txt` also traces every closed board profile at isolation depth so its outline can be marked without generating a separate cut.
- Direct Wegstr control from the current panel, with simulator-first connection, serial status and acknowledgement checks, start/pause/continue/STOP, modal tool-change instructions with the requested tool, packet progress plus elapsed time, spindle control, editable work coordinates, zeroing, safe-Z return to zero, mouse or keyboard press-and-hold X/Y/Z positioning, warning confirmation during operation preparation, path-scoped automatic surface probing, and gradual Z level compensation. Physical-machine and probe acceptance is still required before production use.
- Decimal Settings values and editable work coordinates accept either a decimal point or decimal comma, independently of the Windows display culture. Every numeric Settings field also has minus and plus buttons with an appropriate step; typed values are applied after the complete number is entered. The resizable Settings window provides wider work-area width and height editors.
- Incremental import, board duplication/deletion, portable saved projects, detailed status diagnostics, Czech, English, German, and French UI, panel-only print preview, and printing.
- Custom PCB application icon embedded in the executable, title bar, and taskbar, a localized confirmation before exit, automatic GitHub Release checking after startup with direct Setup EXE download or download-and-install choices, and a retained manual update-check button beside Settings.
- Rotating `gerber-panelizer.log` diagnostics beside the launched executable; when the installation folder is not writable, the log falls back to `%LOCALAPPDATA%\GerberPanelizer\logs`.

## Documentation

Select the matching factory work area in the **Panel** tab before connecting to or simulating Wegstr or MIPEC. The active machine is highlighted on its tab and in the panel preview, and holds the connection until it is disconnected. The MIPEC magazine appears below the panel. Each 4 mm fixture pin has a 12.5 mm placement keepout radius.

The updater removes obsolete installer downloads from its private cache when the app starts after an update.

See the [MIPEC guide (Czech)](docs/cs/MIPEC_OFFLINE.md) for tool entry and magazine selection, the passive capture format, live controller readouts and TX/RX logs, and panel job preview.

MIPEC job settings require an explicit machine or simulator connection before starting. The separate MIPEC machining profile contains material thickness, safe Z, depths, isolation offset and feeds. Live MIPEC access remains read-only: physical production is disabled, and the controller provides no spindle-tool or collet-state feedback. Measured rack coordinates can be stored locally. Diagnostics show full date/time with milliseconds. See the [MIPEC Wiki guide](https://github.com/pihrt-com/gerber-panelizer/wiki/EN-Direct-MIPEC-control).

In **Direct MIPEC control**, select the controller's COM port and click **Connect** to monitor its state and reported vector index. The serial connection is read-only. Use the manufacturing preview to simulate a panel job offline and follow its elapsed time and progress. The tool library is saved per Windows user and can be imported or exported as JSON. MIPEC settings control the simulation interval and default jog step.

- [User guide](docs/en/USER_GUIDE.md)
- [Wegstr G-code commands, examples, and limitations](docs/en/WEGSTR_GCODE.md)
- [Direct Wegstr control, verified protocol, and safety checklist](docs/en/WEGSTR_DIRECT_CONTROL.md)
- [Uživatelská příručka](docs/cs/PRIRUCKA_UZIVATELE.md)
- [Technical architecture](docs/en/ARCHITECTURE.md)
- [Technická architektura](docs/cs/ARCHITEKTURA.md)

## Wegstr safety boundary

The Wegstr exporter and direct-control compiler union supported circular traces and circle, rectangle, or obround flashes from the selected copper layer, then offset the resulting copper boundary by the configured tool-centre clearance. Unsupported Gerber arcs and regions are rejected instead of silently approximated. Direct control never has more than one packet awaiting acknowledgement, stops on overload/release/timeout, and requests spindle-off on stop, disconnect, and shutdown, but software safeguards do not replace a physical emergency stop. Confirm the work origin, calibration, tool, clamping, safe Z, spindle clearance, and depths, then complete the documented simulator and raised-tool acceptance checklist before machining.

## Build

The project requires the .NET 8 SDK on Windows.

```powershell
dotnet build .\GerberPanelizer.sln
dotnet publish .\src\GerberPanelizer.App\GerberPanelizer.App.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -p:DebugSymbols=false -o .\publish\win-x64
.\installer\build-installer.ps1
```

After publishing, run `GerberPanelizer.App.exe` from `publish\win-x64`. The installer script produces a branded Setup EXE and a matching MSI in `artifacts\installer`; it first publishes the same self-contained EXE. Use the Setup EXE for the branded installer experience with the high-resolution PCB icon and GPL-3.0 license. The MSI remains available for managed deployments and offers Desktop/Start-menu shortcut choices; upgrades preserve the managed shortcuts so Windows can retain the Desktop icon position, while a normal uninstall still removes them.

## License

See [LICENSE](LICENSE).

Version 0.3.21 restricts MIPEC tool selection by operation, unifies diagnostics in one table, provides editable calibration defaults for all 12 rack slots, and shows release notes in update offers.
