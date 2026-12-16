# 2026-12-16 — Project knowledge system bootstrap

## What was done

- Created `CLAUDE.md` and the `.github/` knowledge system (`copilot-instructions.md`, `architecture/conventions.md`, `ai-clone/` ×5, `plans/` README + roadmap, this retrospective) for the PowerModes solution after its first feature commit (`aa8738f`).
- No source code was changed.

## How it was solved

- Read every tracked source file (Core, Service, Tray, Tests, HotkeyProbe) and the README; there was no prior documentation besides the README.
- Ran `dotnet build` (0 warnings), `dotnet test` (10/10 passed) and `dotnet format --verify-no-changes` (exit 0) to confirm the build commands before documenting them.
- Used grep to check which components are actually constructed or called, and wrote the results down as a "Not wired yet" fact list instead of guessing from type names.
- Documented the actual composition style: no DI container, no navigation routes. DI and route tables were not invented.

## Solved status

Done. Both summary files are under the 200-line limit, and every `.github/` path they reference exists.

## What could be better

- The first format check was piped through `tail`, so its `$?` was meaningless. It had to be re-run unpiped.
- `ai-clone/` principles and rejections are inferred from the code. The owner has not reviewed them yet, so they should be confirmed or corrected.
- The roadmap phases are reconstructed from the code and README, not from a written owner plan.

## Durable lessons

- Verify exit codes unpiped → promoted to `ai-clone/lessons-learned.md`.
- Grep before documenting wiring claims → promoted to `ai-clone/lessons-learned.md`.
- Observation (not a lesson): the initial commit has many finished-but-unconnected parts. Phase 2 of the roadmap exists to connect them before adding new capability.
