# Action Space Expansion in an LLM Dungeon Agent

Master's semester project. An LLM agent explores a partially observable,
stochastic grid dungeon (guards, locked and jammed doors) and extends its own
action set with verified, parameterized, closed-loop skills. The research plan,
definitions and current status are in [`docs/PLAN.md`](docs/PLAN.md).

**Status:** environment, agent observation layer, LLM integration (client,
record/replay cache, budget), the skill language, interpreter, validator and
scenario tester, LLM skill induction, and all conditions (A, R, D, RD, B, C,
E) are implemented and tested offline. Historical result (40 decisions per episode):
a hand-written closed-loop skill raises the rule baseline from 84.0 % to
95.5 % on tier 3 (200 paired seeds, p = 0.00012). Guards pursue: a hostile one
leaves its post, and catching the agent takes a separate turn, so the agent can
escape by closing a door behind itself. Skills are validated and tested in
generated rooms before use, with thresholds calibrated on drafts of known
quality. The full experiment protocol and its analysis are scripted
(`scripts/run_protocol.sh`, `scripts/analyze.py`) and dry-run offline. Next:
the live runs — see [`docs/EXPERIMENTS.md`](docs/EXPERIMENTS.md).

## Project structure

| Path | Contents |
|---|---|
| `Dungeon/` | Library (no MARS dependency): `Core/` world and generator, `Entities/`, `Agent/` memory, facts, conditions, navigation, action space, deciders, runners, `Llm/` OpenAI client, cache, budget, `Skills/` skill language, interpreter, hand-written library (incl. `block_pursuit`), `Render/` text views |
| `Dungeon.Cli/` | `play`, `render`, `run` and `skills` commands |
| `Dungeon.Tests/` | xUnit tests, incl. 1 000-seed property tests; no test uses the network |
| `docs/PLAN.md` | Research plan, specification, timeline, implementation status |
| `docs/TESTING.md` | How to test by hand; every CLI option and output file |
| `docs/EXPERIMENTS.md` | **Start here on the experiment machine:** setup, dry run, live protocol, cost, reading results |
| `scripts/` | `run_protocol.sh` (all experiment phases), `analyze.py` (results tables) |
| `Dungeon.Mars/` | MARS host that replays a recorded episode (demo) |
| `Visualization/` | PyGame visualizer for MARS runs: `python main.py dungeon` for the replay |
| `GridBlueprint/` | **Previous prototype** (MARS detour agent), kept for reference |

## Current experiment

Measure turns to exit on shared successful seeds as the skill library grows.
Episodes run until exit or terminal failure by default. Ctrl-C interrupts
the run. See the [experiment guide](docs/EXPERIMENTS.md) for the planned
paired turn comparison and existing success reports.

## Requirements

- .NET SDK 10.0 (pinned through `global.json`)
- An OpenAI API key (platform.openai.com) for live LLM runs only; default model `gpt-6-luna`
- Python 3.8+ for the visualization only

## Build and test

Every push runs `.github/workflows/ci.yml`: build, all tests, analysis-script
tests, skill-library admission, and a stub dry run of the whole protocol with
trace verification (no API key, no cost).

```bash
dotnet build GridBlueprint.sln
dotnet test Dungeon.Tests
```

## Try it

```bash
dotnet run --project Dungeon.Cli -- render --seed 1 --tier 3   # full dungeon + hidden parameters
dotnet run --project Dungeon.Cli -- play   --seed 1 --tier 3   # play as the agent
dotnet run --project Dungeon.Cli -- run --condition R --tier 3 --seeds 1-20              # rule baseline, no LLM
dotnet run --project Dungeon.Cli -- run --condition RD --tier 3 --seeds 1-20             # same rules + hand-written skills
dotnet run --project Dungeon.Cli -- run --condition A --tier 3 --seeds 1-5 --provider stub  # LLM pipeline, offline
dotnet run --project Dungeon.Cli -- run --condition A --tier 3 --seeds 1-5               # real model (needs key)
dotnet run --project Dungeon.Cli -- run --condition C --tier 3 --seeds 1-20 --provider stub # skill induction, offline
```

Details, manual test cases and run outputs: [`docs/TESTING.md`](docs/TESTING.md).
Watch a recorded episode in MARS + PyGame: [`Visualization/README.md`](Visualization/README.md).

## Secrets

Copy `.env.example` to `.env` (repository root) and set `OPENAI_API_KEY`.
`.env` is ignored by git; the key is never written to logs, traces or
`run.json`. The previous prototype reads its own `GridBlueprint/.env`.

## Previous prototype

`GridBlueprint/` contains the first prototype: an `AdaptiveAgent` that asked an
LLM for fixed detour sequences around walls. It was judged not to demonstrate
action space expansion (fixed macros in a fully observable, deterministic grid;
see `docs/PLAN.md` §1). The tag `v0-detour-prototype` marks its last state. Its
run instructions:

```bash
cd GridBlueprint
ADAPTIVE_LLM_PROVIDER=fake dotnet run -- config.adaptive.detour.json
```
