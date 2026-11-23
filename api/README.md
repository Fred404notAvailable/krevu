# api

The Krevu backend: a C# ASP.NET Core service (.NET 10) that the web app talks to.

It will own runs, gates (approvals), projects, the event stream to the web app,
and the vault catalogue. It starts the worker and the sandbox; it never runs
untrusted code itself. Its message and event shapes come from `../contracts`.

Empty in Phase 0.
