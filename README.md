# Color Profile Keeper

A Windows 11 tray app that keeps the SDR and HDR color profile you pick for each monitor, and puts them back after Windows drops them on reconnect, resume from sleep, or an HDR toggle. It can also undo profile changes made by Windows Settings or other apps.

While Auto color management (ACM) is on for a monitor, its profiles are paused.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/screenshot-dark.png">
  <img alt="The settings window with three monitors" src="docs/screenshot-light.png" width="746">
</picture>

## Install

Run `ColorProfileKeeper-Setup-<version>.exe`. It installs the .NET Desktop Runtime if needed.
