# contracts

The shared schemas between the web app, the API and the worker: run events
(the `RunEvent` union the web app already uses in `web/src/api/events.ts`),
gate requests and answers, and worker messages.

One source of truth, generated into TypeScript (web), C# (api) and Python
(worker), so the three never drift.

Empty in Phase 0.
