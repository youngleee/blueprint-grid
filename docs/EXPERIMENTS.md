# Running the Experiments

How to run the full study on a fresh machine and turn it into the report tables. Everything
here is offline-testable first (`PROVIDER=stub`), so the expensive live run is the last step.
Design and definitions: `docs/PLAN.md`; manual checks: `docs/TESTING.md`.

## 1. Setup on a new machine

```bash
git clone https://github.com/youngleee/blueprint-grid && cd blueprint-grid
# .NET 10 SDK: https://dotnet.microsoft.com/download  (macOS: brew install --cask dotnet-sdk)
dotnet --version                 # 10.x
python3 --version                # 3.8+ (analysis script, standard library only)
cp .env.example .env             # then set OPENAI_API_KEY=... in .env
scripts/run_protocol.sh check    # build, all tests, skill admission, key present
```

`check` must print `Passed!`, three `accepted` skills and `OPENAI_API_KEY found`. Before pulling
a new version onto the experiment machine, check that the commit's CI run on GitHub is green.

The key is an **OpenAI API key** from platform.openai.com (API billing is separate from a ChatGPT
subscription; add a few dollars of credit there). `.env.example` already selects `gpt-6-luna`
with `OPENAI_TEMPERATURE=0` and `OPENAI_REASONING_EFFORT=none`.

### Smoke test (about one cent) — do this before anything else live

The code has only ever talked to stand-ins, so the first real call is the untested step:

```bash
dotnet run --project Dungeon.Cli -- run --condition A --tier 3 --seeds 1-3 --max-calls 150 --out runs/smoke
```

| Check | Where | Good | If not |
|---|---|---|---|
| Request accepted | console | 3 `seed …` lines, no `ABORTED` | `400 … temperature` → set `OPENAI_TEMPERATURE=default`; `400 … reasoning` → set `OPENAI_REASONING_EFFORT=default`; `401` → key; `404` → model name; `429 insufficient_quota` → add credit |
| Replies are JSON | `runs/smoke/traces/seed_1.jsonl`, field `raw_reply` | `{"action": …}` | `parse_errors` > 0 in `metrics.csv`: send me a few raw replies |
| Reasoning is off | `metrics.csv`: `tokens_out / llm_calls` | about 15–40 | hundreds: reasoning tokens are being billed; check `OPENAI_REASONING_EFFORT` in `run.json` |
| Not truncated | `raw_reply` | no `(output truncated: …)` | same cause as above |

Delete `runs/smoke` afterwards; the cached answers stay and are reused for free.

## 2. Dry run (no key, no cost, ~5 min)

Runs every phase with the offline stub on small seed sets, to prove the machine and the pipeline
work before spending money:

```bash
PROVIDER=stub D_MAX=40 OUT=runs/dry TRAIN1=1-5 TRAIN2=6-10 TRAIN3=11-15 HELDOUT=1001-1010 \
  REPEATS=2 scripts/run_protocol.sh train test variance verify analyze
open runs/dry/results.md         # or any Markdown viewer
```

Use an explicit decision limit for stub checks because a scripted agent can loop indefinitely.
The report starts with a "Stub provider" warning; the numbers are pipeline checks only.

## 3. The live protocol

```bash
scripts/run_protocol.sh check
scripts/run_protocol.sh train test variance verify analyze
```

| Phase | Runs | What it answers |
|---|---|---|
| `train` | `train_<C,E,C_valid,E_valid>_t1..t3` | curriculum tier 1 → 2 → 3, each phase starting from the previous `library.json` |
| `test` | `test_R, RD, A, D, B, C_frozen_t1, C_frozen_t2, C_frozen, C_induce, E_frozen, C_valid_frozen, E_valid_frozen` | held-out tier-3 seeds 1001–1050 |
| `variance` | `var_C_frozen_1..3` | live repeats of frozen C with fresh caches |
| `verify` | `replay_check.txt` per run | every episode re-executed from its trace without the LLM must reproduce each recorded outcome |
| `analyze` | `runs/protocol/results.md` | all tables below |

Seed sets are disjoint: training 1–60, held-out 1001–1050. Every run writes
`run.json`, `metrics.csv`, `traces/`, and for B/C/E also `library.json` and `induction.jsonl`
(formats: `docs/TESTING.md` → *Experiment runs*).

### Measuring improvement

The test phase evaluates the C library after each training tier on the same
held-out maps as A. Read the rows for `test_C_frozen_t1`, `test_C_frozen_t2`
and `test_C_frozen` (tier 3) against `test_A` in order. Check the shared
success counts alongside the medians because the solved maps can differ.
The paired turn report compares `ticks` in `metrics.csv` on shared
successes and counts seeds solved by only one agent. Negative differences
(skill agent minus baseline) mean fewer turns. A dash means no seed was solved by both agents. Calibration is optional for historical capped runs.

### Interrupting and resuming

Press Ctrl-C once or send SIGTERM. The current run stops at the next cancellation
check and writes `run.json` with `aborted_reason: interrupted` (a second signal
kills it immediately). The protocol script then stops too. Rerun the same command to
resume: finished runs are skipped, an aborted one is moved aside to `<name>.failed-<time>` (kept
for inspection, ignored by analysis and verify) and redone. The LLM cache (`cache/llm/openai/`,
record mode) makes every prompt answered before free, so resuming costs nothing extra. To redo a
finished run, delete its directory.

Each run's complete console output is in `runs/protocol/logs/<run>.log`. If a run fails, the
phase stops with the log path; nothing later runs on missing inputs.

## 4. Cost estimate

Episode length varies. Estimate costs from a pilot using the actual token
counts and current model prices. The per-run call and token caps stop the
experiment rather than scoring an unfinished episode as a loss.

To reduce cost: `HELDOUT=1001-1025`, drop the `*_valid` curricula (edit `phase_train`), or
`REPEATS=2`.

## 5. Reading `results.md`

| Section | Look for |
|---|---|
| Training | `attempts accepted` (can the model write admissible skills at all?), library size per tier, LLM calls per 5-episode block (H3: falling for C) |
| Held-out results | success with Wilson 95 % intervals; failure reasons |
| Paired comparison | H1 `C_frozen` vs `A`, H2 `C_frozen` vs `E_frozen` (and the `valid` pair), H4 `C_frozen` vs `R`; median paired turn difference and exact McNemar p for success on the same seeds |
| Skill use | which induced skills are actually called and how often they succeed |
| Live variance | spread of frozen C across fresh-cache repeats |

Then inspect the learned skills directly:

```bash
dotnet run --project Dungeon.Cli -- skills --test --file runs/protocol/train_C_t3/library.json
```

and read a few `induction.jsonl` lines to see how the model responded to admission feedback.
Watch an episode step by step, with skills appearing when they were learned:

```bash
dotnet run --project Dungeon.Cli -- replay --run runs/protocol/test_C_frozen --seed 1001 --delay 300
```

For the presentation, the same replay runs inside MARS with the PyGame window
(`Visualization/README.md` → *Dungeon replay*).

These are the qualitative trace of PLAN §9.6.

## 6. What to bring back

Commit nothing from `runs/` or `cache/` (both ignored). Archive instead:

```bash
tar czf protocol_$(date +%Y%m%d).tgz runs/protocol cache
```

The cache makes every number in the report reproducible offline with `--llm replay` on any
machine: copy the archive, extract it in the repository root, and rerun any phase.
