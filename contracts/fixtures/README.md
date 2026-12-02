# fixtures

Examples every language must accept (`valid/`) or reject (`invalid/`), one folder per message kind:
`run-event`, `command`, `tool`, `plan`, `run-summary`, `project`, `attachment`.

Invalid file names say why: `missing-field.*`, `wrong-type.*`, `wrong-value.*`, `unknown-type`, `extra-field`, `plan-conflict.*`, `plan-cycle`, `plan-unknown-dependency`.

Checked by `contracts/tests` (the schema itself), `api/Krevu.Contracts.Tests` (C#), `worker/tests/test_contracts.py` (Python) and `web/src/api/fixtures.test.ts` (TypeScript).
