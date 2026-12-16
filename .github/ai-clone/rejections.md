# Rejections

Approaches that are rejected for this project, with reasons. These were inferred from the code's design choices unless marked otherwise.

| Rejected | Why | Instead |
|---|---|---|
| Adapters that silently skip work when `dryRun` is true | A dry-run path that accidentally reaches a real adapter would look like success | Real adapters throw in dry-run; use `SimulatedModeApplier` |
| Enabling real hardware writes by default, or "just to test" | Unverified limits on a specific laptop can cause instability or thermal problems | `--dry-run` gate, exit code 2 otherwise; owner-run acceptance |
| Allowing Max on battery or disallowing Idle on battery via settings | Battery safety invariant | Enforced in `ModeSettings.Validate`; the UI cannot override it |
| Temperature limits above 80 °C or power above 65 W | Hard safety ceiling for this device | Validation bounds in Core |
| Mode-resolution logic in the Tray or Service | Untestable, and duplicates rules | `ModeEngine`/`ModeSession` in Core + tests |
| Restoring Max automatically when AC returns after a battery fallback | Surprising power jump; the user should choose Max again deliberately | Fallback to Game becomes the manual mode (tested) |
| Claiming Fn+backtick or Lenovo WMI hotkey support without evidence | Not observable without elevation; unverified | HotkeyProbe first; Ctrl+Alt+backtick as the configurable fallback |
| Running installers during development QA | Changes the real machine | Parse and review scripts offline. The owner performs installation separately. |
| Shell-executing UXTU or powercfg with a joined argument string | Injection and quoting bugs | `ProcessStartInfo.ArgumentList`, `UseShellExecute = false` |
