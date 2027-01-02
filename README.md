# Color Profile Keeper

A Windows 11 tray app that keeps the SDR and HDR color profiles (ICC profiles) you pick for each monitor, so Windows stops resetting or forgetting them. Monitors are matched by EDID, not by the port they're plugged into.

Profiles are reapplied when a monitor is connected, the PC wakes from sleep, HDR is turned on or off, or Windows Settings or another app changes them.

While Auto color management (ACM) is on for a monitor, its profiles are paused.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/screenshot-dark.png">
  <img alt="The settings window with three monitors" src="docs/screenshot-light.png" width="700">
</picture>

## Problems it fixes

- Windows forgets a monitor's color profile after sleep, a restart, or unplugging and reconnecting the monitor.
- The color profile resets when HDR is turned on or off.
- The HDR profile made with the Windows HDR Calibration app keeps going back to the default.
- A calibrated ICC profile from DisplayCAL or the monitor maker is lost after moving the monitor to a different port, dock, KVM switch or graphics card.
- Two identical monitors swap color profiles when their cables are swapped.
- A game, driver update or another app changes the color profile and doesn't change it back.

## Install

### Manual

Download `ColorProfileKeeper-Setup-<version>.exe` from the [latest release](https://github.com/evilbananas/color-profile-keeper/releases/latest).

### Winget

Open a **Terminal** or **PowerShell** and run the below command:

   ```
   winget install evilbananas.ColorProfileKeeper
   ```

### Settings file

Settings are kept in `%APPDATA%\ColorProfileKeeper\settings.json`, next to the log.

## Why

Windows saves a monitor's color profiles under the port and graphics card it's connected to, not the monitor itself. Connect it through a different port, dock or GPU and Windows treats it as a new monitor with no profiles. Swap the cables of two identical monitors and each gets the other's profiles.

Color Profile Keeper remembers profiles by what the monitor reports about itself in its EDID: manufacturer, model and serial number. Each monitor gets its own profiles whichever port it's on. Some monitors and many TVs don't report a serial number. Those are recognized by model, and two of the same model are told apart by port.

## License

GPL-3.0-or-later. You can use, change and share the app under the GNU General Public License, version 3 or any later version. See [LICENSE](LICENSE).
