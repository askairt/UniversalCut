# UniversalCut — Standalone CorelDRAW Cut & Plot Studio

100% standalone cutting plotter studio with **zero dependency on KX-CutTools, `CutToolPro.exe`, or legacy VB6/OCX runtimes**.

Works across **CorelDRAW X4 through 2026+** (including **X7** and **2023**) using version-agnostic late-bound COM, and also imports **`.PLT` / `.HPGL` / `.SVG`** files (for Affinity, Inkscape, Illustrator, etc.).

## Features

- **Universal CorelDRAW Detection (`CorelConnector.cs`)**
  - Scans `HKCR\CorelDRAW.Application.*` and running `CorelDRW.exe` processes (`FileMajorPart`).
  - Handles versions that don't register in the Windows ROT (such as CorelDRAW X7 64-bit) by attaching through the COM class factory only when a matching `CorelDRW.exe` is already running.
  - Supports `Auto-Detect`, manual version selection, and `Launch`.
- **Built-in Print-and-Cut Tools (`CorelCutTools.cs`)**
  - **Trace Contour** (`TraceLayer`, `CreateBoundary` + outside `CreateContour`).
  - **Add Marks** (`MarkLayer`, 4 corner L-marks + optional multi-sheet T-marks).
  - **Single-step Undo** via `BeginCommandGroup` / `EndCommandGroup`.
- **Universal File Import (`FileImporters.cs`)**
  - Loads `.PLT`/`.HPGL` (`PU`/`PD`) and `.SVG` (`path`, `rect`, `circle`, `ellipse`, `line`, `polyline`, `polygon`, transforms, Bézier flattening).
- **Cut Geometry Engine (`CutProcessor.cs`)**
  - Rotate 90°, Mirror X/Y, Origin Offset X/Y, Margin.
  - **Drag-knife blade offset compensation** (corner overcut & swivel).
  - **Closed-path overcut** for clean sticker weeding.
  - Optional HPGL `VS`/`FS` speed/force and `TB` header.
- **Live 2D Preview (`PreviewControl.cs`)**
  - Real-time canvas showing cut paths, travel lines, grid, origin `(0,0)`, dimensions (`mm`), path count, and total cut/travel distance (`m`).
- **Direct Plotter Transports (`PlotterTransport.cs`)**
  - **Serial / Virtual COM Port** (`COMx`, baud `9600`–`115200`, flow control `None`/`RequestToSend`/`XOnXOff`)
  - **TCP/IP Raw Socket** (`IP:9100`)
  - **Windows Raw Printer / Plotter Queue** (`winspool.Drv` RAW HPGL)
  - Chunked background streaming with progress bar, Cancel button, and **20 mm Test Square**.

## Build

Requires only Windows' built-in `.NET Framework 4.x` (`csc.exe`):

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

Output: `dist\UniversalCut.exe`

## Settings

Stored automatically in `%APPDATA%\UniversalCut\settings.ini`.

## Note on USB-only plotters

If your plotter uses a virtual COM port (like STM32 VCP / CH340 / FTDI / CP210x), select **Serial / Virtual COM Port** and pick its `COMx` port. If it is installed as a Windows printer queue, select **Windows Printer / Plotter Queue**. If it is connected over Ethernet/Wi-Fi, select **TCP/IP** (`9100`).
