**[English](README.md) | [Русский](README.ru.md)**

# CrystalOSD

[![Platform](https://img.shields.io/badge/Platform-Windows%2011%20x64-0078D4?style=flat-square&logo=windows11)](https://www.microsoft.com/windows)
[![.NET](https://img.shields.io/badge/.NET-8.0%20WinUI%203-512BD4?style=flat-square&logo=dotnet)](https://dotnet.microsoft.com/)
[![License](https://img.shields.io/badge/License-MIT-22C55E?style=flat-square)](LICENSE)
[![Release](https://img.shields.io/badge/Release-v1.1.0-ffffff?style=flat-square)](https://github.com/shherleee/CrystalOSD/releases)

A minimalist, native Windows 11 gaming telemetry overlay featuring real-time **Apple Liquid Glass (iOS 26)** optical refraction, 3-channel RGB chromatic dispersion, frosted crystal grain, and crisp tabular typography powered by **WinUI 3 + Win2D (Direct2D 1.3)** and **RivaTuner Statistics Server (RTSS)**.

<!-- Replace with your actual screenshot -->
![CrystalOSD Preview](docs/preview.png)

## Features

- **Physical Apple Liquid Glass Optics**: Real-time GPU convex lens normal-map refraction (`DisplacementMapEffect`), 3-channel RGB chromatic dispersion, Gaussian blur, frosted glass grain, directional 34° specular rim, theme presets, and custom glass tinting.
- **Accurate RTSS Gaming Telemetry**: Native `RTSSSharedMemoryV2` reader calculating **AVG FPS**, **1% LOW**, **0.1% LOW**, **Frametime (MS)**, and a smooth Win2D frametime graph with automatic cleanup of game titles (`FORTNITE` instead of `FortniteClient-Win64-Shipping`) and background utility filtering.
- **Hardware Sensors**: Native **NVIDIA NVML** GPU monitoring (load, temperature, VRAM), **MSI Afterburner (`MAHMSharedMemory`)** CPU temperature, plus lightweight Win32 CPU and RAM sensors.
- **True Click-Through & OBS/Screenshot Support**: Full mouse click-through (`WS_EX_TRANSPARENT | WS_EX_LAYERED`) during gameplay, unlockable drag mode for positioning, global show/hide hotkey (`Alt + Shift + H`), and Windows Magnification API support so the HUD remains visible on screenshots and OBS recordings.
- **Proportional Viewbox Scaling**: Pixel-perfect scaling from `0.70×` to `1.50×` without clipping or layout distortion.
- **Bilingual UI & Portable Config**: Instant `English / Русский` switching and portable `hud_config.json` saved next to the executable.

## Download & Quick Start

You don't need to install the .NET SDK or build anything from source:

1. Go to the **[Releases](https://github.com/shherleee/CrystalOSD/releases)** page on the right.
2. Download the latest **CrystalOSD-v1.1.1-win-x64.zip** archive.
3. Extract it to any folder (e.g., C:\Tools\CrystalOSD).
4. Make sure **[MSI Afterburner + RivaTuner Statistics Server (RTSS)](https://msi.com/Landing/afterburner)** is installed and running in the background.
5. Run **LiquidHUD.exe** — the overlay will appear on your screen, and all options can be configured via the system tray icon.

## Requirements

- **Windows 11 (x64)** (Windows 10 19041+ supported)
- **[MSI Afterburner + RivaTuner Statistics Server (RTSS)](https://www.msi.com/Landing/afterburner)** running in the background for live game FPS & CPU temperature telemetry.
- *(Optional)* NVIDIA GPU driver (`nvml.dll`) for GPU sensors.

## Build from Source

Make sure the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) is installed:

```powershell
# Run directly in Release mode (unpackaged WinUI 3, no MSIX required)
dotnet run -c Release
```

### Build a Portable Self-Contained Package

```powershell
dotnet publish -c Release -r win-x64 -o .\CrystalOSD_Portable
```

Zip the `CrystalOSD_Portable` folder and share it — no .NET runtime or Windows App SDK installation is required on the target PC.

## Controls

- **System Tray Icon**: Double-click to open Settings; right-click for quick actions (Show/Hide, Mouse Drag Mode, Demo Mode, Reset Position, Exit).
- **Default Hotkey**: `Alt + Shift + H` (customizable in Settings).
