# OMEN MAX 16 (board 8D41) hardware control spec

Derived from OMEN Gaming Hub 1101.2609.11.0 (decompiled), the Linux hp-wmi driver,
and the omen-rgb-linux protocol notes. Status: **unverified on hardware** until the
read-only probe (`probe.ps1`) runs as admin.

## 1. Transport

### BIOS WMI (all "BIOS" commands below)
- Namespace `root\wmi`, class `hpqBIntM`, input class `hpqBDataIn`. Requires admin.
- Input: `Sign = "SECU"` (53 45 43 55), `Command`, `CommandType`, `Size`, `hpqBData` (byte[]).
- Method chosen by output size: 0 -> `hpqBIOSInt0`, 4 -> `hpqBIOSInt4`, 128 -> `hpqBIOSInt128`,
  1024 -> `hpqBIOSInt1024`, 4096 -> `hpqBIOSInt4096`.
- Output: `rwReturnCode` (0 = OK) and `Data`.
- Commands: `1` legacy read, `2` legacy write, `0x20008` (131080) gaming, `0x20009` (131081) light bar,
  `0x2000B` (131083) USB-C.
- HP routes these through its HSA service; we call WMI directly.

### HP CPU register driver
- `HpReadHWData.sys`, already installed and running (HP-signed). IOCTL device type 40001,
  function 2306 (`IOCTL_HPREADHWDATA_MSR`). Mutex `Global\Access_PCI` must be held during access.
- Used by HP for: PL4, IccMax (Intel), per-core voltage offsets.
- **Not usable by us:** `CreateFile("\\.\HpReadHWData")` from our process fails with Win32 error 87 even with
  HP's exact parameters; the driver appears to only accept HP's own callers.
- Replacement: **PawnIO** (signed, open source, `namazso.PawnIO` 2.2.0, installed) through
  LibreHardwareMonitorLib 0.9.6 for CPU temps / power / clocks. MSR writes (PL4, IccMax, ratios,
  per-core voltage) will need a PawnIO module.
- PawnIO needs its device (`ROOT\PAWNIO\0000`, `\Device\PawnIO`), created by its installer. On this PC the device
  and the uninstall entry have vanished while `PawnIO.sys` stayed in the DriverStore (cause unknown). Symptoms: all
  CPU sensors null, and `IntelMsr.ReadMsr` returns true with zeros. `CpuSensors` reinstalls the package if the
  device is missing, and falls back to reading MSR 0x1A2 / 0x1B1 directly.
- CPU package temperature spikes to 90+ C briefly on this chip (TjMax 105); smooth it (EWMA, alpha 0.3 at 2 s)
  before using it for fan curves or the failsafe, as HP does (`EWMA_CPU_Temp`).

### Keyboard MCU (USB HID)
- `0d62:54bf`, interface `MI_03`, usage page `0xFF01`, 64-byte reports, no report ID.
- Header: `opcode, subIndex, lenLo, lenHi`, payload from byte 4. Reply status bytes 4-5: `EC AC` ok, `EC FA` refused.

### NVIDIA
- NVAPI (`nvapi64.dll`) via `nvapi_QueryInterface`: temps, clocks, Pstates20 clock offsets.

## 2. Performance Control

| Feature | Call | Data |
|---|---|---|
| Power mode | BIOS 0x20008 / type 0x1A (26) | `{0xFF, mode, fanControlByBios, 0}` |
| Thermal policy version | BIOS 0x20008 / 0x28 (system design data, 128 B out) | decides mapping below |
| GPU power (cTGP / Dynamic Boost) | BIOS 0x20008 / 0x22 (34) set, 0x21 (33) get | `{cTGP, ppab, dState, gps}` |
| Max fan | 0x27 (39) set `{1 or 0}`, 0x26 (38) get | |
| Fan count | 0x10 (16) | out[0] |
| Fan type / capabilities | 0x2C (44), 128 B | nibbles = fan types, bytes 8-9 = capability bits (incl. clean-creek) |
| Fan speeds | 0x2D (45), 128 B | one byte per fan, x100 = RPM, stop at 0 |
| Manual fan level | 0x2E (46), 128 B | `[cpuLevel, gpuLevel, fan3=0xFF]`; firmware reverts after ~120 s, re-send every ~90 s |
| **Manual control keep-alive (measured)** | the BIOS drops manual levels ~120 s after the last **fan-table reads** (0x10, 0x2C, 0x2F), *not* after the last 0x2E write; re-sending levels, power mode or max-fan never brings it back. Repeat the reads every 30 s while in manual |
| Manual level floor (measured, `tools/fan-floor-test.ps1`) | both fans track the request exactly down to level 8 (800 RPM); below that they stall/restart (level 1 read 100 RPM GPU / 400 RPM CPU). Level 0 = back to BIOS auto, never send in manual |
| Fan table (levels / RPM) | 0x2F (47), 128 B | header `numFans, ?`, entries `cpu, gpu, noise` |
| Temperature sensors | 0x23 (35), in `{index,0,0,0}` | 0 = IR/chassis, 1 = ambient, 2 = PCH, 3 = VR |
| Fan clean (reverse) | 0x2E with `speed + 128` per fan (bit 7 = reverse), restore with 127/255 + max fan | capabilities from 0x2C |
| Thermal throttling flag | 0x35 (53) | |

**Mode values** (`PerformanceMode`): Default 0, Performance 1, Cool 2, Quiet 3, Extreme 4,
L0 0x10, L1 0x20, L2 0x30, L3 0x40, L4 0x50, L5 0x11, L6 0x21, L7 0x31, L8 0x04, Eco 0x100.
On thermal policy V1 (this board family) HP remaps: Default/Eco -> 0x30, Performance -> 0x31,
Cool -> 0x50, Extreme (Unleashed) sent as 0x04.
UI tiles: ECO = 0x30 + low power limits + cTGP off/ppab off; Balanced = 0x30 (cTGP off, ppab on);
Performance = 0x31 (cTGP on, ppab on); Unleashed = 0x04 + Unleashed power settings.

**Dynamic fan curve** = software loop: read CPU or GPU temp, interpolate the 9-point curve
(50-90 C), send 0x2E level, repeat. Manual slider = `slider/100 * NumOfLevels + MinRpm` from fan table.

**Apply to Windows Power Mode** = `PowerSetActiveOverlayScheme` (Best efficiency / Balanced / Best performance).

## 3. Power settings (Performance Control > Power Settings)

| Slider | Call |
|---|---|
| PL1 / PL2 (<= 254 W) | BIOS 0x29 (41), `{pl2, pl1, 0xFF, 0xFF}` (Intel: pl2 byte 0xFF) |
| PL1 / PL2 / PL4 (two-byte) | BIOS 0x37 (55), 128 B: `[0]=0x20,[1]=0, [2..3]=PL4 LE, [6..7]=PL2 LE, [10..11]=PL1 LE`, 0xFFFF = unchanged |
| PL4 (MSR path) | HpReadHWData MSR when driver present |
| IccMax | BIOS 0x37: `{0, 15, ampsLo, ampsHi}` (Intel uses MSR path when available) |
| Load Line Calibration | BIOS 0x37 set `{0, 13, level}`, 0x36 (54) get, level in out[2] |
| Smart Performance Gain (0-50 W) | concurrent CPU+GPU TDP: BIOS 0x29 `{0xFF,0xFF,0xFF, offset + TppMin}` |
| Power data read | BIOS 0x2A (42), 128 B: out[6] = PL4, out[7] = concurrent TDP |
| Max Battery Drain / Chassis Temp Limit | HP software loops (`AdaptivePowerControlV1`): lower PL1 when battery discharge or IR sensor exceeds limit. Reimplement. |

## 4. Advanced Performance Tuning

### CPU (BIOS OC interface: 0x20008 types 0x35 monitor / 0x36 get / 0x37 set)
ID bytes = low 16 bits of the BIOS ID, big-endian, in `[0..1]`.

| BIOS ID | Meaning | Get (0x36) layout | Set (0x37) |
|---|---|---|---|
| 0 | Processor core ratio | out[2]=default, [3]=active, [4]=min, [5]=max | `[3]=ratio` |
| 1 | Cache ratio | same | `[3]=ratio` |
| 2 | P-core count (0x35, out[2]) | | |
| 3 | Core voltage offset | out[2]=sign (0 = negative), [3..4]=value BE, [5..6]=min, [7..8]=max | `[2]=1 positive / 0 negative, [3..4]=abs(mV) BE` |
| 3 (0x35) | E-core count | | |
| 4 / 5 / 6 / 7 | P-core per-core ratios: default / active / min / max (bytes from [2]) | | ID 5: `[2..]` one ratio per core |
| 9 / 10 / 11 / 12 | E-core per-core ratios: default / active / min / max | | ID 10 |

Per-core voltage: MSR path through HpReadHWData (OC mailbox), see `HPIntelOCHelperMSR`.
Benchmark: own implementation.

### GPU
NVAPI Pstates20 core and memory clock offsets (MHz), plus temp / power / clock / voltage monitors.

## 5. Lighting

### Keyboard (Dragon MCU)
| Opcode | Meaning |
|---|---|
| 0x01 / 0x80 | set / get device info (0x80 status: effect id, backlight state) |
| 0x02 / 0x82 | set / get **hardware macro key data** |
| 0x03 / 0x83 | set / get light effect (36-byte record) |
| 0x04 | LED on/off (no ack, avoid) |
| 0x05 / 0x06 / 0x07 | per-LED R / G / B, 3 x 60-byte pages each |
| 0x09 | keyboard lighting on (0x01) / blank (0xFF) |
| 0x0A | persist RAM to flash (`AC 53`), never in a loop |

HP effect list (`KbLightingEffect`): Static Shuffle 1, Sparkle 2, Breathing 3, Ghosting 4, Ripple 5,
Wave 6, X-Shape 7, Raindrop 8, HP Animation 9, Audio Pulse (cmd 9). Modes: Animation / Static / Off.
Wire effect IDs in the 36-byte record per omen-rgb-linux PROTOCOL.md. 176 LEDs, layout picked by board name.
Never touch `MI_04` LampArray feature report 6 (AutonomousMode) — it blanks the keyboard persistently.

### Light bar (BIOS command 0x20009)
| Type | Meaning |
|---|---|
| 2 / 3 | get / set colour: 128 B, `[0]=3`, then 8 zones x RGB in `[1..24]` |
| 4 / 5 | get / set brightness: 128 B, `[0]=brightness` (0 = off) |
| 6 / 7 | get / set animation |
| 0x20008 / 1 | platform support check |
HP modes (`HKCU\Software\HP\OMEN Ally\DragonLighting\Chassis`, value `Mode`): 0 static (P0: Brightness, Z0..Z7),
1 colour loop (software timer cycling P1..P4 every `Duration` s), 2 off (brightness 0).
Send `#FFFFFE` instead of pure white.

## 6. Graphics Switcher
- Get: BIOS cmd 1, type 0x52 (82). Set: BIOS cmd 2, type 0x52, `{mode, 0, 0, 0}`. Reboot required.
- `GraphicsSwitcherMode`: Hybrid 0, Discrete 1, Optimus 2 (Advanced Optimus), UMA 3 (Integrated only).
- "Open NVIDIA Advanced Optimus" button launches the NVIDIA Control Panel.
- UI mapping (NVIDIA DDS platform): read value & 0x7F; 3 (UMA) = "Integrated Graphics Only", anything else =
  "Advanced Optimus". Selecting Advanced Optimus sends 2; bit 7 set = apply without reboot (`SetGraphicsModeV2`).

## 7. Key Assignments
- Dragon keyboard stores macros in the MCU (opcode 0x02, 60-byte chunks, 100 ms between writes).
- HP also stores profiles under `HKCU\Software\HP\OMEN Ally\DragonMacro`.
- Remaps of keys the MCU cannot handle: low-level keyboard hook (software).

## 8. Network Booster
- HP implementation: `HP.Omen.NetworkBoosterModule` (per-app priority). Rebuild with Windows QoS
  (`New-NetQosPolicy` DSCP per app) + adapter preference.

## Probe results (2026-10-30, BIOS F.23, running in Unleashed)

| Query | Result | Meaning |
|---|---|---|
| Fan count / speeds | 2 fans, 6000 / 5800 RPM | matches the 6000 RPM manual setting |
| Fan type | `21`, capability byte `03` | CPU + GPU fans, both support reverse (clean) |
| Fan table | 2 fans, level pairs from 0x13 up | levels for manual slider / curve |
| Temps | IR 35, ambient 45, PCH 45, VR 43 C | IR = the app's "Chassis Temperature" (35 C on screenshot) |
| GPU power | `01 01 01 57` | cTGP on, Dynamic Boost on, D1, GPU slowdown 87 C |
| Power data | out[6] = 240, out[7] = 95 | PL4 240 W (slider max), concurrent TDP 95 |
| Load line | level 1 | |
| Voltage offset | +0 mV, range 0 to +500 mV | BIOS allows no undervolt on this unit |
| P / E core count | 8 / 12 | from BIOS OC interface |
| Core ratio, per-core ratios (BIOS IDs 0, 5, 10) | rc=6 (unsupported) | **ratios go through the MSR path (HpReadHWData) on this model** |
| Graphics mode | 1 | HP's UI shows this as Advanced Optimus; confirm mapping in GraphicsSwitcherModule |
| Light bar | support = 6, colour/brightness reads return short data | **input format still to confirm in ChassisLightingControl** |

Open items: MSR path for CPU ratios / per-core voltage (`HPIntelOCHelperMSR`), light bar data layout,
graphics mode UI mapping, Fn+P hotkey event source, Network Booster internals.

## Safety rules for the app
1. Every write is preceded by a read of the current value so it can be restored.
2. Fan manual/curve mode has a hard failsafe: CPU or GPU > 95 C -> max fan.
3. CPU OC values are clamped to the min/max the BIOS reports.
4. Keyboard flash persist (0x0A) only on explicit "Save".
