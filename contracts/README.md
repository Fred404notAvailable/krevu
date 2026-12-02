# contracts

Every message between the web app, the C# API and the Python worker is defined
here once, as JSON Schema (draft 2020-12), and generated into TypeScript, C#
and Python. Change a schema, regenerate, and let the tests tell you what broke.

```
schema/     the source of truth, one file per concept
gen/        the generators (see docs/contracts.md for why each was chosen)
fixtures/   valid/ and invalid/ examples every language must accept or reject
```

Generated code (do not edit by hand):

- TypeScript: `web/src/api/generated/`
- C#: `api/Krevu.Contracts/`
- Python: `worker/krevu_worker/contracts/`

Wire rules: the `type` field is the discriminator of every union, every
stand-alone message carries `contractVersion` (now `1`), times are ISO 8601
strings in UTC, IDs are strings. Transport (HTTP, gRPC, WebSocket) is not part
of the contract.

See `docs/contracts.md` for the full list of messages and the decisions behind them.
