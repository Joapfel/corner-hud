# Corner HUD

A lightweight Windows overlay for FPS, CPU and GPU usage, and live network traffic. The compact HUD works on the desktop and over windowed or borderless-fullscreen games. Expand it for two 60-second charts that compare the router and PC on a shared scale for each direction and for live traffic by program.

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
| Ctrl+Shift+F8 | Show or hide the HUD |
| Ctrl+Shift+F9 | Show or collapse network detail |
| Ctrl+Shift+F10 | Switch the program list between three and ten rows |
| Ctrl+Shift+F11 | Move clockwise through all four corners of the current monitor |
| Notification area icon | Show or hide the HUD |
| Right-click the notification area icon | Change corner or monitor, change views, or exit |

The overlay is click-through and keeps keyboard focus in the game. True exclusive fullscreen can prevent Windows from displaying the overlay.

## What the readings mean

- **Router WAN** shows whole-home traffic reported by a FRITZ!Box through its local, read-only UPnP IGD statistics. The HUD discovers the router through the active IPv4 gateway. If you're using a VPN or another gateway, pass `--router` followed by the FRITZ!Box's private IPv4 address. The router series shows a gap if the service is unavailable.
- **This PC** uses byte counters for Windows' selected IPv4 network adapter. These counters can include local transfers and VPN traffic. Router and PC should be compared over several seconds because their measurements use different sampling windows.
- **Network detail** shows router ping (the local hop), the adapter's link speed, and today's uploaded and downloaded bytes observed while this HUD instance runs. The totals restart when the app restarts or its network source changes. The chart scale adjusts automatically to measured traffic and is independent of the ISP plan limit.
- **Top programs** ranks Windows programs by upload plus download averaged over the last five seconds, including local network transfers. Recently active programs remain eligible for the list for 30 seconds so bursty traffic can stay visible between transfers. It groups processes with the same executable name, uses IPv4 and IPv6 TCP and UDP transfer events, and excludes loopback traffic. Windows may require administrator privileges for these events. If the HUD shows that message, exit it through the notification area and reopen CornerHUD.exe with **Run as administrator**.
- **GPU** shows the busiest Windows GPU engine across detected adapters. **FPS** uses displayed frames from the foreground app when PresentMon can see them. An em dash means the reading is unavailable or still warming up.

Traffic samples live in memory and are discarded when the app closes. Program tracing runs while an expanded view is visible, and tracks only process attribution and byte counts. The app polls the local router and makes no internet requests.
