# Contributing

This covers what's in scope for Color Profile Keeper and how to build and release it. For installing and using it,
see the [README](README.md).

## Scope

Color Profile Keeper does one thing: it keeps the SDR and HDR color profiles you pick for each monitor. Changes that
make it work better at that are welcome. Features that change other display settings, such as resolution, refresh
rate, brightness or HDR itself, or that create or calibrate profiles, are out of scope.

For a bug fix, go ahead and open a pull request. For anything else, please open an issue first so we can agree on it
before you spend time on the code.

## Setup

You need Windows 11 and the .NET 10 SDK. Building the installer also needs Inno Setup 6:

```powershell
winget install Microsoft.DotNet.SDK.10
winget install JRSoftware.InnoSetup
```

## Building and running

```powershell
dotnet build
```

In VS Code, F5 builds and starts the tray app. The second launch configuration runs `--diagnose`, which writes a
report of the connected monitors, how the app identifies them and their current profiles to `bin\diagnose.txt`,
then exits without changing anything.

The app's settings and log are in `%APPDATA%\ColorProfileKeeper`.

CI builds every push to `main` and every pull request.

## Building the installer

```powershell
./build-installer.ps1
```

This writes `dist\ColorProfileKeeper-Setup-<version>.exe`. The installer doesn't include the .NET runtime. It
downloads the .NET Desktop Runtime during setup if the PC doesn't have it.

## Updating the screenshot

```powershell
dotnet run --file tools/screenshot.cs
```

This opens the settings window with made-up monitors and captures it in light and dark mode to
`docs\screenshot-light.png` and `docs\screenshot-dark.png`. Keep the mouse away from the window while it runs.

## Releasing

Commit everything on `main`, then run:

```powershell
./release.ps1 <x.y.z>
```

You can also pass `patch`, `minor` or `major` to bump from the current version. The script:

1. Stops if there are uncommitted changes, you're not on `main`, or the tag already exists.
2. Builds the app and stops if the build fails.
3. Sets `<Version>` in `ColorProfileKeeper.csproj`.
4. Commits the change as `Bump version to v<x.y.z>` and creates the tag `v<x.y.z>`.
5. Pushes the commit and the tag to GitHub.

The tag starts the [release workflow](.github/workflows/release.yml), which checks that the tag matches the csproj
version, builds the installer and creates a GitHub release with it attached.
