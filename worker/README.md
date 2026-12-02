# worker

The Krevu crew: a Python LangGraph process that plans, builds and heals a
project with a team of agents (architect, devs, tests), pausing at the human
approval gates.

It receives work from `../api`, runs code only inside `../sandbox` containers,
and emits run events in the shapes defined in `../contracts`.

Empty in Phase 0.

## The fake worker (Phase 2)

`python -m krevu_worker` is started by the API (never by hand). It plays the
mock's simulated run (`krevu_worker/fake/`), sends each event to the API's
`/internal/events`, makes one real tool request per run (`/internal/tool`) and
obeys the answer, waits at gates for `resume_run`, and stops on `stop_run` or
at the cost cap. No model is called and no tool is run.

- `KREVU_WORKER_SPEED`: multiplies every step's delay (1 = the mock's pace, 0 = no delay).
- `KREVU_FAKE_QA_FAILS`: test runs that fail before one passes (2 by default,
  as in the mock; `always` never passes). A prompt can override it with `[qa-fails=N]`.

`contracts/golden/*.json` holds the mock's events for whole runs; the worker
tests check the fake worker sends exactly those.
