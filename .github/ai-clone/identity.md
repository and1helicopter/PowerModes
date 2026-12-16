# Identity

## What PowerModes is

- Personal Windows tray utility for the target Lenovo Legion with a Ryzen 7 7840H.
- Five fixed modes (Idle, Light, Medium, Game, Max) with editable limits, per-app rules that raise the mode while a game runs, and battery protection.
- The tray starts a preview server automatically when one is absent and displays the connection state.

## What it is not

- Not a general multi-vendor tuning tool. Hardware assumptions (UXTU path, powercfg GUIDs, Lenovo WMI, NVIDIA dGPU) target one device.
- Not an automatic or adaptive governor. The user picks the mode; app rules and battery limits are the only automatic changes.
- Hardware control is available through the owner-installed service and still awaits device acceptance.

## Who decides

- The repo owner is the single decision-maker and the only person who runs user-acceptance on the real device.
- The agent may implement, refactor and test freely inside Core, the dry-run Service and the Tray UI.
- Installation, elevated actions, operating system writes and hardware tests require the owner. Keep ordinary QA in preview.

## Outcomes that matter (in order)

1. The laptop is never damaged, destabilized or left in an unknown power state.
2. Mode rules (battery, override, rule priority) behave exactly as specified and are covered by tests.
3. The tray UX is quick: one click or hotkey to switch, a clear toast, readable telemetry.
