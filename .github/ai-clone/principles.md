# Principles (non-negotiable)

1. **Safety gating before capability.** Preview never reaches real adapters. The service requires --dry-run or the installed --service flag with SCM and LocalSystem. The interactive desktop stays unelevated.
2. **Label simulation explicitly.** Simulated actions print or display `SIMULATED` (or `симуляция` in the UI). Users and agents must never mistake a preview for an applied limit.
3. **Hard limits live in Core validation.** Temperature ≤ 80 °C, power ≤ 65 W and the battery invariants (Idle always allowed, Max never) are enforced in `ModeSettings.Validate`. `BuildPlan` validates every time. The UI may pre-check, but Core is the authority.
4. **Core is pure and tested.** Mode resolution, rule matching and plan building contain no I/O and are covered by xUnit tests. Service and Tray orchestrate only.
5. **Honest verification status.** "Builds and tests pass" and "works on the device" are different claims. The README "User acceptance" section and the agent's reports must say what is unverified.
6. **User acceptance is separate.** Installation, power-plan and registry changes, sensors and hardware validation are not part of build/test. They are done by the owner on the device.
7. **Privacy in diagnostics.** Tools that observe input (HotkeyProbe) warn loudly, run for a bounded time, and write only to a local file.

(Source: derived from code and README as of the 2026-12-16 initial commit; not separately stated by the owner.)
