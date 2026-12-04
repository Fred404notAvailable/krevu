# Evaluation results

`scripts\eval.ps1` writes one folder per batch here: `<date>-<mode>\<task>.json` and `summary.json`
(docs/eval-plan.md, "What is recorded per task"). The folders are not committed: live results never
go in git, and scripted ones are made again by every batch. The summary's format is fixed by
`eval/fixtures/summary.scripted.json`.
