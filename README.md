# OMEN Control

A lean replacement for OMEN Gaming Hub on the OMEN MAX 16 (board 8D41), with the same layout.

## Status

| Section | State |
|---|---|
| Performance Control: power modes, Windows power mode, fan Max/Auto/Manual, manual RPM, independent CPU/GPU/Chassis fan curves, fan floor down to near-stop, per-fan failsafe, fan clean, temperatures | Built, fan control verified on hardware |
| Performance Control: PL1 / PL2 / PL4 / Load Line, Smart Performance Gain, Max Battery Drain, Chassis Temp Limit (Unleashed only, like HP) | Built, not yet verified under load |
| Performance Control: IccMax | Not possible: BIOS rejects it and only HP's driver can write it on Intel |
| Lighting: keyboard static (per-key paint) / 11 effects / themes / custom colours / speed / direction / off; light bar static zones / 8 effects / brightness / off; link (light bar follows keyboard) | Built; keyboard interface opens, effects not yet confirmed by eye |
| Lighting > Schedule: presets, switching by time or Windows Night Light, 1-10 s fades | Fades tested on hardware; the By Time and Night Light triggers not yet exercised end to end |
| System Vitals, Advanced Performance Tuning, Graphics Switcher, Network Booster, Key Assignments | Not built yet |

Runs in the tray after the window is closed (tray > Exit quits and hands fans back to the BIOS) and starts at
logon via the `OmenControl` scheduled task (toggle in the tray menu).

## Install

`Downloads\Installers\OmenControl-Setup.exe` installs a Release build to `C:\Program Files\OmenControl`, adds Start menu
and desktop shortcuts and the logon task, and appears in Apps for uninstalling. It's made by
`Downloads\BlackoutTray\native\build.ps1` from `dotnet publish -c Release -r win-x64 --self-contained false`.

## Build and run

```bash
dotnet build src/OmenControl/OmenControl.csproj -c Debug
```

Run `src/OmenControl/bin/Debug/net8.0-windows/OmenControl.exe` (asks for admin; HP's BIOS interface requires it).

Requirements: .NET 8 SDK, PawnIO driver (`winget install namazso.PawnIO`) for CPU temperature.

## Notes

- Close OMEN Gaming Hub while testing: both apps send fan and power commands and will fight each other.
- Settings: `%AppData%\OmenControl\settings.json`. Log: `%AppData%\OmenControl\log.txt`.
- Thermal failsafe: smoothed CPU or GPU temperature at 98 °C forces max fan until it drops below 88 °C.
- Debug builds watch `%TEMP%\OmenControlDev` for `snap.req` (save a screenshot) and `quit.req` (exit).
- All hardware commands are documented in [HARDWARE_SPEC.md](HARDWARE_SPEC.md).
