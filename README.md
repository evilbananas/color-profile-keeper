# Color Profile Keeper

A Windows 11 tray app that keeps the SDR and HDR color profiles you pick for each monitor based on EDID.

Profiles are reapplied when a monitor is connected, the PC wakes from sleep, or HDR is turned on or off. They can also be put back when Windows Settings or another app changes them. 

While Auto color management (ACM) is on for a monitor, its profiles are paused.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/screenshot-dark.png">
  <img alt="The settings window with three monitors" src="docs/screenshot-light.png" width="760">
</picture>

## Install

Run `ColorProfileKeeper-Setup-<version>.exe`. It installs the .NET Desktop Runtime if needed.

## Why

Windows saves a monitor's color profiles under the port and graphics card it's connected to, not the monitor itself. Connect it through a different port, dock or GPU and Windows treats it as a new monitor with no profiles. Swap the cables of two identical monitors and each gets the other's profiles.

Color Profile Keeper remembers profiles by what the monitor reports about itself in its EDID: manufacturer, model and serial number. Each monitor gets its own profiles whichever port it's on. Two identical monitors that don't report a serial number are told apart by port.

## License

GPL-3.0-or-later. You can use, change and share the app under the GNU General Public License, version 3 or any later version. See [LICENSE](LICENSE).
