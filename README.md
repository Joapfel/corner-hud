# Corner HUD

A lightweight Windows overlay for FPS, CPU and GPU usage, and live network traffic. The compact HUD works on the desktop and over windowed or borderless-fullscreen games. Expand it for router and PC traffic charts and a table of CPU, GPU, and network activity by program.

![Corner HUD edge bar with FPS, CPU, GPU, live PC and router traffic, and keyboard shortcuts](docs/images/edge-bar.png)

*The previews on this page use sample readings.*

## Download for Windows

1. Download [Corner HUD for Windows (ZIP)](https://github.com/Joapfel/corner-hud/releases/latest/download/CornerHUD-Windows-x64.zip).
2. Right-click the ZIP and choose **Extract All**. Keep the extracted files together so Corner HUD can use the included PresentMon helper for FPS.
3. Open **CornerHUD.exe**. The bar appears at the top center. Use **Ctrl+Shift+F3** for details, **Ctrl+Shift+F8** to hide or show it, and **Ctrl+Shift+F11** to move it.

Use 64-bit Windows 10 or 11 with .NET Framework 4.8 or later. The [standalone executable](https://github.com/Joapfel/corner-hud/releases/latest/download/CornerHUD.exe) is also available. Keep a copy of PresentMon next to it if you want FPS readings. PowerSnap and per-program network readings may require opening Corner HUD as administrator.

## Build and run

Use 64-bit Windows 10 (version 1607 or later) or Windows 11 with .NET Framework 4.8. The build uses the Windows .NET Framework compiler and has no NuGet dependencies.

```powershell
.\build.ps1
.\out\CornerHUD.exe
```

For FPS, download the standalone Windows x64 console executable from [PresentMon Releases](https://github.com/GameTechDev/PresentMon/releases) and save it next to CornerHUD.exe as PresentMon.exe. You can also pass its path explicitly. If frame capture is denied, check [PresentMon's console documentation](https://github.com/GameTechDev/PresentMon/blob/main/README-ConsoleApplication.md) for the capture permissions on your system.

```powershell
.\out\CornerHUD.exe --detail --presentmon 'C:\Tools\PresentMon.exe'
```

## Controls

| Control | Action |
| --- | --- |
| Ctrl+Shift+F3 | Switch between the edge bar and the previous HUD view |
| Ctrl+Shift+F4 | Open or close the PowerSnap view |
| Ctrl+Shift+F5 | Toggle startup at Windows sign-in |
| Ctrl+Shift+F6 | Show or hide shortcuts in the HUD panel |
| Ctrl+Shift+F7 | Cycle the program ranking through Network, CPU, GPU, and Internet total |
| Ctrl+Shift+F8 | Show or hide the HUD |
| Ctrl+Shift+F9 | Show or collapse network detail |
| Ctrl+Shift+F10 | Switch the program list between three and ten rows |
| Ctrl+Shift+F11 | Move the bar clockwise through six positions, or move the HUD panel clockwise through the four corners |
| Notification area icon | Show or hide the HUD |
| Right-click the notification area icon | Change corner or monitor, change views, toggle startup, or exit |

The overlay is click-through and keeps keyboard focus in the game. True exclusive fullscreen can prevent Windows from displaying the overlay.

The edge bar shows FPS, CPU and GPU usage, and live download and upload for both this PC and the router. Its rightmost section shows **Ctrl+Shift+F3** for the detailed HUD, **Ctrl+Shift+F8** to hide the overlay, and **Ctrl+Shift+F11** to move it. The bar starts at the top center of the selected monitor. F11 cycles clockwise through top center, top right, bottom right, bottom center, bottom left, and top left. The bar keeps its position when you switch views.

Corner HUD opens in the edge bar by default, including when Windows starts it at sign-in. Pass **--detail** to open the detailed HUD directly. Corner HUD enables startup for your Windows user on the first launch. Press **Ctrl+Shift+F5** to turn startup off or on without closing the current overlay. Windows starts it with your regular user permissions. On systems that require administrator access for per-program traffic, launch the HUD as administrator when you need those readings.

## PowerSnap

Press **Ctrl+Shift+F4** to read the latest active interval with energy data from the Windows SleepStudy report. Launch Corner HUD as administrator to enable the report. The view shows the interval and the highest app energy estimates in Wh, followed by any reported hardware telemetry. App values are Windows estimates over that interval. Corner HUD refreshes the report at most every five minutes while the view is visible and removes its temporary XML file after reading it.

<img src="docs/images/powersnap.png" width="336" alt="PowerSnap showing a 15-minute interval with estimated energy by app and CPU package telemetry in watt-hours">

Hardware telemetry depends on the meters the system exposes. CPU package readings include the cores, so the view suppresses overlapping per-core entries when a package reading is available. External screens and USB peripherals require their own metering for individual consumption figures.

## What the readings mean

<img src="docs/images/detailed-hud.png" width="336" alt="Detailed HUD with 60-second PC and router traffic charts, usage totals, and a ranked table of CPU, GPU, and network activity by program">

- **Router WAN** shows whole-home traffic reported by a FRITZ!Box through its local, read-only UPnP IGD statistics. The HUD checks the private IPv4 gateways of active interfaces, so it can find the local router while the PC uses a VPN. Pass `--router` followed by the FRITZ!Box's private IPv4 address to select it manually. The router series shows a gap if the service is unavailable.
- **This PC** uses byte counters for Windows' selected IPv4 network adapter. These counters can include local transfers and VPN traffic. Router and PC should be compared over several seconds because their measurements use different sampling windows.
- **Network detail** shows router ping (the local hop), the adapter's link speed, and today's uploaded and downloaded bytes observed while this HUD instance runs. The totals restart when the app restarts or its network source changes. The chart scale adjusts automatically to measured traffic and is independent of the ISP plan limit.
- **Top programs** groups processes with the same executable name. CPU usage is a share of the machine's total logical processor capacity. GPU usage is the program's busiest GPU engine, with the engine type shown when available. System and per-program GPU readings share one Windows counter query.
- **Program network rates** include local network transfers and use a five-second average of IPv4 and IPv6 TCP and UDP events. Loopback traffic is excluded. Network ranking combines upload and download and keeps quiet programs eligible for 30 seconds between transfers. If Windows requires administrator privileges for the network trace, exit the HUD through the notification area and reopen CornerHUD.exe with **Run as administrator**. CPU and GPU rankings remain available where Windows exposes their counters.
- **Internet total** combines upload and download since Corner HUD started. It counts transfers with a public endpoint outside the PC's local interface subnets. VPNs, proxies, and publicly addressed routed LANs can affect attribution. Rank by Internet total to see programs that transferred data earlier in the session.
- **GPU** shows the busiest Windows GPU engine across detected adapters. **FPS** uses displayed frames from the foreground app when PresentMon can see them. An em dash means the reading is unavailable or still warming up.

Traffic samples live in memory and are discarded when the app closes. Program network tracing runs in compact, expanded, and hidden views so that session totals stay current. The trace checks endpoint scope and retains process attribution and byte counts. The app polls the local router and makes no internet requests.

## License

Corner HUD is released under the [MIT License](LICENSE). The portable download includes separate license and third-party notices for PresentMon.
