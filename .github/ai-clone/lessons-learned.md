# Lessons Learned

Durable rules. Each one is grounded in tests, code or a session mistake.

## Mode rules (enforced by tests in `tests/PowerModes.Tests/ModeTests.cs`)

- **Battery fallback of a user-picked Max is sticky.** If the manual mode is Max when battery starts, `ManualMode` becomes Game and *stays* Game after AC returns. (`Battery_fallback_changes_manual_max_to_game_and_keeps_it_after_ac_return`) A Max that comes only from an app rule is capped per evaluation and comes back on AC. For the override path, see the edge case in `architecture/conventions.md`.
- **Override lifetime = the lifetime of the rule set.** A manual pick while any rule app runs is a temporary override. New rule apps starting do not clear it; it clears only when *every* rule process has exited, and then the previous `ManualMode` returns. (`Override_survives_new_rule_apps_until_every_rule_exits`)
- **The highest rule mode wins** when several rule apps run at the same time.
- **Hotkey cycling skips forbidden modes.** On battery, `Next(Game)` wraps to Idle, skipping Max. (`Battery_skips_max`)
- **Validation is the safety boundary.** Temp 40–80 °C, watts 5–65 with sustained ≤ peak, frequency 0 or 800–5400 MHz, Idle always on battery, Max never. `BuildPlan` re-validates.

## Platform and tooling

- **WPF + WinForms in one project causes type ambiguity** (`Button`, `TextBox`, `MessageBox`, `Application`, `Orientation`…). Alias `Forms = System.Windows.Forms` and fully qualify WPF control types.
- The unprivileged probe counts console backticks only. The elevated diagnostic also observes Lenovo WMI IDs. A missing event does not establish that a keyboard chord is unsupported.
- Keep input diagnostics focused, opt-in and time bounded. Never record unrelated typing.
- A pipe error reply and a missing response both mean the operation is unconfirmed.
- Preview state is isolated under LocalAppData. The installed service uses protected ProgramData. Rebuilds preserve both.

## Process

- **Check exit codes unpiped.** `cmd | tail; echo $?` reports `tail`'s status, not `cmd`'s. Run verification commands (e.g. `dotnet format --verify-no-changes`) on their own before reporting that they passed. (2026-12-16 docs bootstrap)
- **Grep before you document wiring.** Claims like "X is never constructed" must be checked with a search at write time, not taken from memory of a file dump. (2026-12-16 docs bootstrap)
