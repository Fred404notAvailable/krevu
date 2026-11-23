# worker

The Krevu crew: a Python LangGraph process that plans, builds and heals a
project with a team of agents (architect, devs, tests), pausing at the human
approval gates.

It receives work from `../api`, runs code only inside `../sandbox` containers,
and emits run events in the shapes defined in `../contracts`.

Empty in Phase 0.
