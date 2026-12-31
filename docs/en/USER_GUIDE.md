# Gerber Panelizer user guide

## Purpose

Gerber Panelizer combines several PCB manufacturing jobs into one panel for CNC milling or another compatible manufacturing workflow. It works locally on the Windows computer: source files are not uploaded to a server.

The export is one ZIP production package. The package contains one Gerber file for each selected manufacturing layer and one Excellon file for drilling. This is intentional: Gerber and Excellon describe different manufacturing operations and must remain separate files.

## Start a project

1. Start `GerberPanelizer.App.exe`.
2. Open Settings with the gear icon and set the milling work-area width and height, for example 200 × 130 mm.
3. Use **Import files** to choose Fusion/EAGLE ZIP files, RAR files, or individual Gerber and Excellon files. You can repeat this later to add more boards.
4. Confirm whether the panel is for Top, Bottom, or both sides.
5. Imported boards appear immediately in the staging area beside the work area. Drag them inside manually or select **Panelize** for automatic arrangement.
6. Check the result with the layer filters and preview, then select **Export ZIP** for Gerber/Excellon, **Export Wegstr** for the separate G-code package, or open **Direct Wegstr control** to prepare the current panel for a simulator or connected controller.

Use **New project**, **Save project**, and **Open project** in the top bar to resume an unfinished panel. A project stores relative paths to its source archives or files, its chosen boards, and manual board positions; keep it beside the source manufacturing data when moving it to another computer.

![English panel overview](../images/english-panel-overview.png)

## Importing production data

Autodesk Fusion/EAGLE exports commonly contain `GerberFiles`, `DrillFiles`, and `Assembly` folders. The application uses Gerber and drill data for manufacturing. Assembly BOM and pick-and-place files are intentionally ignored.

The importer recognizes common Fusion layer names such as `copper_top`, `copper_bottom`, `profile`, `silkscreen_top`, `silkscreen_bottom`, `soldermask_top`, `soldermask_bottom`, `solderpaste_top`, and `solderpaste_bottom`. The `profile` layer preserves every contour and cutout; it is not reduced to a rectangle.

If an archive contains an unfamiliar layer name, inspect the import summary before panelizing. Do not export a job until all layers needed by the target machine are correctly classified.

## Work area and panelization

The work area represents the usable machine area, not necessarily the physical dimensions of the spoilboard. Set a safety margin to keep toolpaths away from clamps and machine limits, then set a board-to-board gap appropriate for your milling cutter and separation process.

After import, every enabled board is visible on the grey staging area to the right. Its switch in the imported-board list immediately hides or restores that board and its placement. Drag a board into the machine work area, reposition it inside, or move it back out. Right-click a placed board to see its name and every imported layer file. Export and printing include only boards that are completely inside; a board crossing the work-area edge blocks export so incomplete manufacturing data cannot be created.

Automatic panelization starts from the safe area and places boards with their complete outline, drills, and selected layers. When automatic rotation is enabled, a board can be rotated by 90 degrees to fit. Boards that do not fit remain visible in the staging area. The same rotation is applied to preview, Gerber, Excellon, saved projects, and Wegstr output.

Left-drag from empty space to draw a selection rectangle. Intersecting boards receive a visible highlight; dragging any selected board moves the complete group without changing the spacing between boards, and Ctrl adds or removes individual boards. The Undo and Redo buttons above the panel, or Ctrl+Z and Ctrl+Y, walk through up to 100 manual moves; a group drag is one step, and a new move after Undo discards the old Redo branch. Importing, panelizing, changing the work area, deleting, or duplicating a board clears move history. The mouse wheel zooms at the pointer; use the middle button or Space + drag to pan, and Home to fit the work and staging areas. Select a board in the imported-board list and use Duplicate or Delete, or press Delete. Re-run Panelize whenever automatic placement should replace manual positions. Board dragging and history commands are disabled during Wegstr machining, a tool-change wait, or manual machine movement.

## Application updates

After the main window appears, the application automatically checks the latest GitHub Release. When a newer version is available, it offers to open the download page. An up-to-date result or a network failure stays in the status bar without interrupting startup. The manual update-check button beside Settings remains available and also displays confirmation of the current version or a connection error.

## Top, Bottom, and mirroring

Top and Bottom Gerber layers normally share the board's coordinate system. Selecting Bottom therefore mirrors data only when the dedicated policy is set to Mirror X or Mirror Y. The selected transformation is applied around each board centre consistently to the preview, Gerber coordinates, Excellon drill hits, saved project, and Wegstr G-code.

Before producing an unfamiliar job, export a test panel and verify orientation with a sacrificial board. In particular, check text, connector footprints, and asymmetric drill patterns.

## Layer preview

Use the layer buttons above the work area to show or hide the drill, copper, profile, silkscreen, soldermask, and solderpaste layers. Colors are configurable in Settings and do not alter the manufacturing data.

The preview is a planning aid. The manufacturing machine remains the final authority for tool selection, coordinate zero, clamping, spindle operation, and material safety.

## Settings and portability

Settings include the work area, safety margins, spacing, automatic rotation, layer colors, language, Bottom mirror policy, and the Wegstr machine profile. The Wegstr profile contains safe Z, material thickness, isolation, drilling, and outline depths, isolation offset, outline-cutter diameter, feeds, spindle speed, tool number, inclusion choices, probing raster, probing safe Z, and Z backlash compensation. Every decimal field accepts either a comma or a point, for example `1,3` and `1.3`; a typed value is applied after leaving the field or pressing Enter. The `−` and `+` buttons to the right of every numeric field change the value by a step suited to that setting and respect its permitted range. The window can be resized from its edges or maximized, and the work-area width and height editors leave room for both typed values and buttons. The application stores these values for the current Windows user.

Use **Export settings** to save a portable configuration file and **Import settings** to restore it on another computer. Treat imported settings as machine profiles: verify dimensions and the mirror policy before first use.

![English Settings dialog](../images/english-settings.png)

## Wegstr machine export

**Export Wegstr** creates a ZIP containing `01-copper-isolation.txt`, optional `02-drill.txt`, and optional `03-board-outline.txt`. Its metric command style follows the supplied Wegstr/Vectric samples: absolute coordinates, negative Y from the top-left origin, safe-Z rapid moves, a rapid to Z0 before plunging, spindle command, numbered lines, and a final return to the origin.

The isolation program unions supported circular traces and circle, rectangle, or obround flashes before offsetting the copper boundary, so overlapping pads and traces are not cut apart. The outline program compensates closed profile contours by half of the configured cutter diameter and is disabled by default because it has no holding-tab generation. Gerber arcs and regions are rejected instead of being approximated silently; unsupported trace apertures are skipped with a warning. Run isolation first, drilling second, and outline cutting last, and inspect each program in the controller before machining.

See [Wegstr G-code](WEGSTR_GCODE.md) for the exact generated command subset, sample programs, and known limitations.

## Direct Wegstr control

The separate **Direct Wegstr control** tab uses the current panel and Wegstr profile without writing an intermediate file. Keep the simulator selected while preparing and checking operations. Manual X/Y/Z controls support mouse-button or keyboard press-and-hold movement at 2–100%, one packet per press at 1%, and a dedicated 100% rapid for positioning above the board; use Left/Right for X, Up/Down for Y, and `+`/`-` for Z. This manual control does not change cutting or drilling feeds. The tab also provides editable work coordinates, axis and combined zeroing, spindle control, safe-Z return to zero, start, pause/continue, STOP, tool-change pauses, packet progress with elapsed time, automatic surface measurement, and switchable level compensation. At a tool change, a modal message identifies the requested tool; change it, close the message, and press Start / Continue again. If preparation finds risky or unsupported geometry, review the displayed warnings and explicitly choose whether to prepare the available operations or cancel.

Prepare the panel, connect the simulator, and select **Measure surface**. Only raster cells crossed by prepared toolpaths are measured; after completion, review the point count and correction range before running a compensated program. Preparing again or changing the work coordinates clears the measurement. See [Direct Wegstr control](WEGSTR_DIRECT_CONTROL.md) for the full workflow, protocol evidence, original-application parity table, and physical acceptance checklist.

## Printing

Use Print Preview to verify scale and visible layers, then print through the standard Windows printer dialog. The preview and print job contain only the PCB work area, never the application window. Select Fit to page, actual size, 75 %, or 50 % before printing; disable printer scaling and confirm that a known reference distance measures correctly. A printout is for review or a manual template; it is not the machine export.

## Status details

The status bar reports the latest operation. Open Details directly above it to inspect individual import or export warnings, including the source filename and parser/export message. Review warnings before sending production data to a machine.

Warnings, handled errors, background-task failures, and unexpected crashes are written to `gerber-panelizer.log` with stack traces. A portable copy creates it beside the launched executable. If Windows prevents writing to the installation directory, such as under `Program Files`, the application uses `%LOCALAPPDATA%\GerberPanelizer\logs`. At 2 MB, the previous contents rotate to `gerber-panelizer.previous.log`. The log can contain local file paths and exception details; review it before sharing.

## Troubleshooting

| Symptom | Recommended action |
| --- | --- |
| A layer is missing | Check that the source archive contains the file and review its classification in the import summary. |
| Board placement is rejected | Increase the work area or reduce margins, gaps, or permitted rotation constraints. |
| Bottom side looks reversed | Check the explicit Bottom mirror policy; do not change Gerber files outside the application as a quick workaround. |
| Machine rejects the export | Keep the original source archive, inspect the layer and drill filenames expected by the machine, and validate with a small test panel. |

## Safety note

Gerber Panelizer can prepare coordinate data and, from the dedicated Wegstr tab, operate a connected machine. The simulator must be selected and connected explicitly, and physical control requires an explicit port confirmation, but these safeguards do not replace a reachable emergency stop or operator supervision. Verify all dimensions, calibration, axis directions, origin, tool diameters, material setup, clamps, safe Z, and spindle clearance before every CNC job.

## MIPEC connection and manufacturing job settings

In **Direct MIPEC control**, select the physical machine or check **Simulator**, then press **Connect**. Checking Simulator alone does not establish a connection. **Manufacturing job settings** can be opened while disconnected to assign tools or skip individual operations. Without a connection, the start button is hidden and the dialog asks you to connect the machine or simulator. Preparing or starting a job never selects or connects the simulator automatically.

A connected simulator shows **Start manufacturing simulation**. At least one operation must be included, and every included operation needs a tool with an assigned magazine slot. A connected physical machine shows **Start production**; in 0.3.22 this button is disabled because live access currently supports diagnostic reads only. An open job dialog follows connection changes and checks the connection again at start.

MIPEC provides no physical feedback for the tool in the spindle or the open/closed collet state. Panelizer neither reads these states from the machine nor infers them from status bits. The former operator tool-confirmation workflow has been removed. Open and close are commands only; physical commands remain unavailable in this version. Virtual tool and collet states belong only to the connected simulator.

Live-session and simulator diagnostics use local date and time in `yyyy-MM-dd HH:mm:ss.fff zzz` format, including milliseconds and the UTC offset. Event timestamps remain unchanged when reopening the window or exporting. Older JSON Lines captures contain elapsed time only, shown as `d.hh:mm:ss.fff` without inventing a recording date. The file log uses UTC.

## MIPEC profile

The **MIPEC machine** tab stores separate parameters without changing the Wegstr profile. Saving, importing and exporting settings includes both profiles. Values apply when preparing the next simulation; a running job retains its own settings snapshot.

| Field | Purpose | Default |
| --- | --- | --- |
| Material thickness | Material reference; does not recalculate depths | 1.5 mm |
| Safe Z | Travel height above the surface | 2 mm |
| Isolation depth | Copper-isolation target Z | -0.15 mm |
| Tool-centre offset | Isolation path clearance from copper | 0.1 mm |
| Outline depth | Board-cut target Z | -1.6 mm |
| Drilling depth | Drill target Z | -1.6 mm |
| Milling feed | Isolation and outline feed | 1800 mm/min |
| Plunge feed | Vertical cutting feed | 1320 mm/min |

Depths are negative absolute coordinates relative to the surface `Z = 0`. Thickness, safe Z, offset and feeds must be positive finite numbers. Default feeds preserve the earlier visualization speed and are not physical-machine recommendations. Outline compensation uses the diameter of the library tool assigned to the operation. **Manufacturing job settings** summarizes the material, safe Z and all three depths. Simulation uses the configured depths, offset and feeds.

This tab also contains the simulator preference for the next connection, simulation interval and manual jog step. Selecting Simulator does not connect it. The simulation interval changes playback speed independently of feeds in mm/min.

## Tools, diagnostics and calibration defaults from 0.3.21

**Manufacturing job settings** offers drills for drilling, mills for outlines, and mills or engraving bits for Top and Bottom copper isolation. Unknown custom types cannot be used for these operations; select the appropriate standard library type. Automatic assignment and path building enforce the same rule. A drill can still be selected for a different hole diameter with a warning, but cannot be used for milling.

**Diagnostics** opens one table containing current connection, controller, cover, air and reference status, events and communication. **Read controller data** is inside this window and requests the supported diagnostic reads from a connected physical controller. Results appear in the same table’s Value column. Simulator fault controls are also in this window. Capture playback, raw-byte inspection and export remain available. The application does not sense physical tool or collet state and the main tab no longer displays explanatory no-feedback messages.

Both machines place the manual-motion indicator on the right of the manual-control heading. Wegstr shows continuous motion with its speed percentage or stepping; MIPEC shows stepped manual motion with the selected step in mm. Switching between work and machine coordinates remains a separate button.

Without a saved rack calibration, the editor fills all 12 positions from the recorded TrackMaker calibration. These are stored thousandths of a millimetre converted to mm, rather than newly interpolated positions. Existing user calibration is preserved. **Restore defaults** fills all default rows in the editor; only **Save** writes changes to disk. Physical motion commands remain unavailable.

| Slot | X (mm) | Y (mm) | Pickup Z (mm) | Drop Z (mm) |
| --- | --- | --- | --- | --- |
| 1 | 5.968 | 3.114 | 46.300 | 42.000 |
| 2 | 25.976 | 3.122 | 46.300 | 42.000 |
| 3 | 45.985 | 3.131 | 46.300 | 42.000 |
| 4 | 65.994 | 3.139 | 46.300 | 42.000 |
| 5 | 86.003 | 3.148 | 46.300 | 42.000 |
| 6 | 106.012 | 3.157 | 46.300 | 42.000 |
| 7 | 126.021 | 3.165 | 46.300 | 42.000 |
| 8 | 146.030 | 3.174 | 46.300 | 42.000 |
| 9 | 166.039 | 3.183 | 46.300 | 42.000 |
| 10 | 186.048 | 3.191 | 46.300 | 42.000 |
| 11 | 206.057 | 3.200 | 46.300 | 42.000 |
| 12 | 226.066 | 3.208 | 46.300 | 42.000 |

## Release notes in update offers

From 0.3.21, an available-update offer also displays the notes from that GitHub Release. Text is selectable, copyable and scrollable, and the window can be resized. Notes retain the release author’s language. Missing notes receive an explicit fallback. The text display executes no HTML or scripts and is available for releases without a Setup EXE too. Download, download-and-install or release-page actions remain available according to the published files.

## Spindle, lubrication and manual tool placement from 0.3.22

The **Spindle** and **Collet and tool** cards use matching heading and status-row heights, keeping corresponding buttons aligned even while disconnected. A connected simulator shows **On / Off** for the spindle and **Open / Closed** for the collet. These are simulator states; this does not add physical commands or tool/collet sensing.

**Lubricate spindle bearings** uses the already recorded loaded tool without asking again whether it is present. Only starting the sequence needs confirmation. An empty simulated collet first offers to take an available tool. The sequence follows the nine recorded TrackMaker stages, totalling a nominal 110 seconds. Percentages describe a simulated request relative to maximum spindle speed, rather than measured physical RPM.

| Stage | Speed (%) | Duration (s) |
| --- | --- | --- |
| 1 | 25 | 10 |
| 2 | 40 | 10 |
| 3 | 60 | 20 |
| 4 | 0 – pause | 10 |
| 5 | 40 | 10 |
| 6 | 60 | 10 |
| 7 | 0 – pause | 10 |
| 8 | 60 | 10 |
| 9 | 80 | 20 |

The card shows the stage, spindle running or paused, speed percentage, stage and total time remaining, and progress. Timing uses elapsed time so a delayed UI tick does not extend the sequence. Motion and tool manipulation remain blocked during pause stages. STOP, spindle off, disconnect or a simulated fault interrupts the sequence without automatic continuation. Completion switches the spindle off and retains the loaded tool.

**Release tool** opens the simulated collet and removes the tool without XYZ motion, leaving its assigned rack slot empty. Select that original slot and use **Place in slot manually** to record its return. Confirmation restores occupancy only in that assigned slot, without movement or closing the collet. A wrong or occupied slot, or a tool still held in the spindle, cannot be marked as manually returned. Close the collet using **Close** before the next automatic pickup. This inventory action is available only in the connected simulator.
