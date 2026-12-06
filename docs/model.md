# Model: DeepSeek V4.1 Flash

Read from DeepSeek's API documentation on 2026-11-23. Each fact cites the page
it came from (see Sources). Anything the docs did not state clearly is marked
**unconfirmed**. Prices change; check the pricing page before relying on them.

## Summary

| Item | Value | Source |
|---|---|---|
| Model ID to send | **`deepseek-flash`** (confirmed; your note was right) | [1] |
| Model version behind it | `DeepSeek-V4.1-Flash-1017` | [1] |
| Legacy names | `deepseek-v4-flash` and `deepseek-v4-flash-vision-exp` are still accepted; both are served by V4.1 Flash and billed at the Flash price | [1], [3] |
| Base URL (OpenAI format) | `https://api.deepseek.com` (Chat Completions: `POST /chat/completions`) | [1], [6] |
| Base URL (Anthropic format) | `https://api.deepseek.com/anthropic` | [1] |
| Context length | 1M tokens | [1] |
| Max output | 384K tokens | [1] |
| Thinking mode | On by default (effort `high`). Turn off with `{"thinking": {"type": "disabled"}}` (OpenAI format, in `extra_body` with the OpenAI SDK); effort with `reasoning_effort`: `low`, `high`, `max` | [2] |
| Tool calls | Yes, OpenAI `tools` format, in thinking and non-thinking mode | [1], [4] |
| JSON output | Yes, `response_format: {"type": "json_object"}` | [1], [5] |
| Image input | Yes (V4.1 Flash only; V4 Pro has no vision) | [1], [3] |
| PDF input | **Yes, but only through the Files API**: upload with `purpose` `text_recognition` or `rich_layout_recognition`, then reference the `file_id`. Not inline, not by URL | [7], [8] |
| Concurrency limit | 2,500 | [1] |

## Price per million tokens (USD)

Off-peak is half of peak. Peak hours are 01:00 to 04:00 and 06:00 to 10:00 UTC,
Monday to Friday, except Chinese public holidays; every other hour is off-peak,
including weekends and Chinese public holidays [1].

| | Peak | Off-peak |
|---|---:|---:|
| Input, cache hit | $0.006 | $0.003 |
| Input, cache miss | $0.30 | $0.15 |
| Output | $1.20 | $0.60 |

Cost = tokens × price, from the `usage` object of each response:
`prompt_cache_hit_tokens`, `prompt_cache_miss_tokens` and `completion_tokens`
(`prompt_tokens` = hit + miss) [6]. `completion_tokens_details.reasoning_tokens`
counts the thinking tokens [6].

- **Unconfirmed:** whether `reasoning_tokens` are already inside `completion_tokens`. The reference says `safety_tokens` are "already included in completion_tokens" but does not say the same of `reasoning_tokens` [6]. The smoke script bills `completion_tokens` only, and prints `reasoning_tokens` separately.
- **Unconfirmed:** the list of Chinese public holidays that count as off-peak. The smoke script uses the weekday and hour rule only, so on a holiday it overestimates.
- Other per-use prices on the same page: document parsing and OCR $0.225 per 1,000 pages; Search and Fetch API $0.75 per 1,000 requests [1].

## Tool calling format

OpenAI Chat Completions format [4]:

- Request: `tools: [{"type": "function", "function": {"name", "description", "parameters": <JSON Schema>}}]`.
- Response: `choices[0].message.tool_calls[]`, each with `id`, `type: "function"`, `function.name` and `function.arguments` (a JSON string).
- Reply with a message `{"role": "tool", "tool_call_id": <id>, "content": <result>}` and call again.
- **Thinking mode with tools:** every later request must send back the `reasoning_content` of all previous assistant turns, or the API returns 400 [2].
- **Strict mode (beta):** base URL `https://api.deepseek.com/beta` and `"strict": true` on every function; every object needs all properties `required` and `additionalProperties: false`; `minLength`, `maxLength`, `minItems` and `maxItems` are not supported [4].
- Chat Completions cannot insert tool calls the model did not make; the Anthropic and Responses APIs can [4].

## JSON output mode

`response_format: {"type": "json_object"}` [5]. The prompt must contain the
word "json" and should show an example of the shape. Set `max_tokens` high
enough. If the output is not valid JSON the API replaces it with spaces, so
the content can come back blank even with `finish_reason: "stop"`; handle that
and retry [5]. For a fixed schema, strict tool calls are the documented
alternative [4].

## Image input limits

From [3]:

| Limit | Value |
|---|---|
| Formats | JPEG, PNG, GIF, WebP (detected from the content, not the name) |
| How to send | `content` array with `{"type": "image_url", "image_url": {"url": "data:image/png;base64,..." or "https://..."}}`, or a Files API `file_id` |
| Request body | 48 MiB |
| One image, inline or URL | 32 MiB (URL at most 8,192 characters, downloaded within 60 s) |
| One image, Files API | 64 MiB |
| Images per request | 600 |
| Total image size per request | 64 MiB without `file_id` images; up to 200 MiB with them |
| Dimensions | 8,192 px per side; 4,096 px per side when a request has 15 or more images |
| Tokens per image | At most 1,024 (images are resized to about 1300×1300 pixels' worth, small ones up to about 544×544) |
| `detail` | `low` (downscaled to 512×512), `high`, `original`, `auto` (= original) |
| Where | `user`, `system` and `tool` messages; an image in an `assistant` message returns 400 |

## PDF and documents

Supported, through the Files API only [7], [8]:

1. `POST /files` with `purpose=text_recognition` (text only) or `rich_layout_recognition` (text and cropped figures), sent before the `file` field. The response arrives only after parsing.
2. Reference the `file_id` in a user message of a `deepseek-flash` request.

Limits: 100 MiB and 1,000 pages per file, upload within 120 s, parsing within 120 s, 20 documents and 8 MiB of text per request, 15 uploads in progress per account. Billed once per page at upload ($0.225 per 1,000 pages), then as input tokens in each chat that references it [8].

- **Unconfirmed:** the exact content-block shape for a document in the OpenAI Chat Completions format. The parsing page shows the Anthropic `document` block in full; the Chat Completions example sits behind a tab I could not read as text [8].

## Through AICredits

A key bought at aicredits.in is an AICredits key, not a DeepSeek key: DeepSeek's own API refuses
it (401), and it works only against AICredits' gateway. `config/model.aicredits.json` points Krevu
there; the shipped `config/model.json` stays on DeepSeek's own API.

| Field | Value |
|---|---|
| `baseUrl` | `https://aicredits.in/v1` (OpenAI format: `POST /v1/chat/completions`) |
| `model` | `deepseek/deepseek-v4.1-flash` ("DeepSeek: DeepSeek V4.1 Flash" in AICredits' list) |
| `thinkingParam` | `none`: DeepSeek's thinking switch is not sent through the gateway |
| Prices (USD per million tokens) | $0.30 input, $0.0044 cached input, $1.20 output, at every hour: AICredits has no off-peak discount, so both price tables in the file are the same, and Krevu's cost caps never under-count |

The model ID and prices were read from `https://aicredits.in/v1/models` (public, no key) on
2026-12-06. The key is still filed under the provider `DeepSeek`.

Still **unconfirmed** for the gateway (no call was made to check; the first real run worked without
needing to know):

- **Unconfirmed:** JSON mode. Whether AICredits passes `response_format: {"type": "json_object"}`
  through to the model. Krevu validates every JSON answer itself and asks again when one is wrong, so
  a gateway that drops it costs retries, not correctness.
- **Unconfirmed:** image input. AICredits' model list names `text` and `image` as input modalities for
  this model, but nothing shows the gateway accepting image parts in a chat completion. Both configs
  say `"images": false`, so Krevu never sends images (Phase 7's optional look at screenshots stays off).
- **Unconfirmed:** the thinking switch. Whether the gateway accepts DeepSeek's `thinking` parameter,
  or another name for it, and whether thinking is on by default through it. The config sends none
  (`thinkingParam: none`); the cost caps assume every allowed output token is used, so they hold
  either way.
- **Unconfirmed:** prompt caching. The first real run reported 0 cached tokens on every call.

Start Krevu with it (the API passes the file to the worker):

```
$env:KREVU_MODEL = 'deepseek'
$env:Krevu__Model__Config = 'D:\krevu\config\model.aicredits.json'
powershell -ExecutionPolicy Bypass -File D:\krevu\scripts\dev.ps1
```

Prompts and project code then pass through AICredits on their way to the model: one more party
sees them.

## Through OrcaRouter

The same model is available through OrcaRouter, an OpenAI-compatible router,
read on 2026-11-23 [9], [10]:

| Item | Value |
|---|---|
| Base URL | `https://api.orcarouter.ai/v1` (Chat Completions at `/chat/completions`, also `/responses` and `/messages`) |
| Model ID | `deepseek/deepseek-v4.1-flash` (tracks the latest V4.1 Flash) or `deepseek/deepseek-v4.1-flash-1017` (pinned to the 17 Oct snapshot, which DeepSeek serves as `deepseek-flash`) |
| Not this one | `deepseek/deepseek-v4-flash` is the older V4: text only, $0.22 / $0.66 |
| Input | Text and images; tools, JSON and structured output, reasoning |
| Price | Same as DeepSeek, zero markup: $0.15 input, $0.60 output, $0.003 cache read per 1M off-peak; ×2 in 01:00–04:00 and 06:00–10:00 UTC |
| Key | An OrcaRouter key (not a DeepSeek key), as `Authorization: Bearer` |

- **Unconfirmed:** whether OrcaRouter applies the peak windows on weekends; its model card lists the windows with no weekday rule, so the smoke script treats every day as peak in those hours (it can only overestimate).
- **Unconfirmed:** how to switch thinking off through OrcaRouter. Its card lists `reasoning` and `reasoning_effort`, not DeepSeek's `thinking` switch, so the smoke script sends no thinking setting through a router and leaves room for reasoning tokens.
- **Unconfirmed:** whether OrcaRouter returns DeepSeek's `prompt_cache_hit_tokens` / `prompt_cache_miss_tokens`; without them the script bills all prompt tokens as cache misses.
- Data goes through one more company on its way to DeepSeek. OrcaRouter offers Zero Data Retention routing [10].

### OrcaRouter free tier (`orcarouter/free`)

`orcarouter/free` is one endpoint over the workspace's free models, priced at $0
and limited by request rate per account, not by balance [11]. On 2026-11-23 it
routed to a single model, `deepseek/deepseek-v4-flash-free`: the **older V4
Flash, text only**. So through it the image call is refused, and the model is
not the V4.1 Flash Krevu is meant to use. Good for checking the connection, not
for judging the model. When the allowance is used up OrcaRouter answers HTTP 402
`free_quota_exhausted`.

### OrcaRouter free V4.1 Flash (`deepseek/deepseek-v4.1-flash-free`)

The real V4.1 Flash at $0, rate-limited, with images, tools, JSON and reasoning
[14]. **Locked until the OrcaRouter workspace owner links an established GitHub
account** in the profile settings (a newly created GitHub account does not
qualify); until then every call returns HTTP 429 `free_rate_limited`,
reason `err_free_access_denied` (seen 2026-11-23). This is the best free option
for testing Krevu: same model, same API, same key.

Other free routes found on 2026-11-23, not tried: Gonka Broker
(`deepseek-ai/DeepSeek-V4-Flash-0731`, older V4, text only, SMS verification),
Token Harbor (`deepseek-v4.1-flash:free`, little-known), OpenCode Zen (free
V4.1 Flash only inside the OpenCode app; direct API calls are refused).
OpenRouter had no free DeepSeek model.

## Through NVIDIA NIM

**Not usable for Krevu (checked 2026-11-23).** NVIDIA's model page for
`deepseek-ai/deepseek-v4.1-flash` lists *Free Endpoint: Deprecated*, *Partner
Endpoint: Not available*, *Download Available: Available* [12]. So the hosted
API (`https://integrate.api.nvidia.com/v1`) no longer serves it; it can only be
downloaded as a NIM container and run on your own GPUs (552B parameters, so
data-centre hardware). The older `deepseek-ai/deepseek-v4-flash` is the same:
free endpoint deprecated, available only through paid partner endpoints, text
only [13]. The settings below would work again only if NVIDIA brings a hosted
endpoint back.

## Choosing the provider (smoke test)

`scripts/model-smoke.py` reads three environment variables; the older names
still work as fallbacks.

| Variable | Default | Fallbacks |
|---|---|---|
| `LLM_BASE_URL` | `https://api.orcarouter.ai/v1` | `KREVU_MODEL_BASE_URL` |
| `LLM_MODEL` | `orcarouter/free` | `KREVU_MODEL_ID` |
| `LLM_API_KEY` | none | `KREVU_MODEL_API_KEY`, `KREVU_DEEPSEEK_API_KEY` |

| Provider | `LLM_BASE_URL` | `LLM_MODEL` | Key from |
|---|---|---|---|
| OrcaRouter, free | `https://api.orcarouter.ai/v1` | `orcarouter/free` | orcarouter.ai |
| OrcaRouter, paid | `https://api.orcarouter.ai/v1` | `deepseek/deepseek-v4.1-flash` | orcarouter.ai |
| NVIDIA NIM (hosted endpoint deprecated, see above) | `https://integrate.api.nvidia.com/v1` | `deepseek-ai/deepseek-v4.1-flash` | build.nvidia.com |
| DeepSeek direct | `https://api.deepseek.com` | `deepseek-flash` | platform.deepseek.com |

Each provider needs its own key; switch all three variables together.

## What Krevu should use

- OpenAI-format Chat Completions with `deepseek-flash`; thinking on for planning and healing, off for cheap classification.
- Keys only from the environment: `KREVU_DEEPSEEK_API_KEY`. Never in a file.
- Local first still holds for everything except the model call itself: prompts, code excerpts and images leave the machine when they are sent to DeepSeek.

## How Krevu calls it (Phase 3)

The agents talk to a model through one interface, `ModelClient`
(`worker/krevu_worker/model/`). There are two clients:

| `KREVU_MODEL` | Client | Used by |
|---|---|---|
| `scripted` (default) | `ScriptedModelClient` answers from a script keyed by agent and step. It can inject malformed JSON, an empty answer, a refusal, a timeout, a 429 or a 500 | every test, and runs that need no key |
| `deepseek` | `DeepSeekClient`, the OpenAI-compatible chat completions API | real runs and `scripts\live-test.ps1` |

The API reads the mode from `Krevu:Model:Mode` or `KREVU_MODEL` and passes it to
the worker it starts.

Nothing about the real model is written in code. Both the worker and the API
read **`config/model.json`**:

| Field | Meaning |
|---|---|
| `provider` | The provider name a stored key is filed under. The API passes the newest key with this provider, or else the newest key. |
| `baseUrl`, `model` | Where calls go and which model answers: `POST {baseUrl}/chat/completions` with `model`. To use a router, change both (see "Choosing the provider"). |
| `thinkingParam` | `deepseek` sends `"thinking": {"type": "enabled" or "disabled"}` (and `reasoning_effort`). `none` sends nothing, for routers that do not know the switch. |
| `gateway` | The gateway prompts pass through (`AICredits`), absent for the provider's own API. Settings shows one line when it is set. |
| `images` | `true` only when the model is known to take image parts through this route. Default and current value: `false`. |
| `timeoutSeconds` | The limit for one call. A call that runs over is cancelled and counts as a timeout. |
| `testTimeoutSeconds` | The limit for the "Test key" call. |
| `retry` | 429 and 5xx answers, and timeouts, are retried. There are at most `maxAttempts` attempts in all. The wait is `baseDelaySeconds × 2^n`, capped at `maxDelaySeconds`, plus jitter, or the server's `Retry-After`. Other 4xx answers are not retried. |
| `agents.<agent>` | `thinking` (only the Architect thinks; the Developer has it off), `reasoningEffort`, and `maxTokens` (the Developer 4,000: a sub-agent writes one file per call). `maxTokens` is sent as `max_tokens` on every call and is kept modest on purpose: the cost check before each call assumes all of it is used. |
| `prices`, `peakHoursUtc` | USD per `perTokens` tokens (cache hit, cache miss, output) at peak and off-peak, and when peak applies. Chinese public holidays are not known, so peak rates are charged then, which can only overestimate. |
| `reasoningTokensInCompletion` | `true`: `reasoning_tokens` are part of `completion_tokens` and are not added again. Unconfirmed (see above). Set it to `false` to bill them on top. |

Prices and peak hours were re-checked against the pricing page on 2026-12-02
and had not changed.

**Keys and logging.**

- The API reads the key from the credential store and passes it to the worker
  in its environment, as `KREVU_DEEPSEEK_API_KEY`. It is never put in a
  command, event, log line, file or prompt.
- Prompts and answers are not logged. `KREVU_MODEL_DEBUG_FILE=<path>` writes
  them to that local file for debugging. It is off by default, and the key is
  never written there.

## Sources

1. Models & Pricing: https://api-docs.deepseek.com/quick_start/pricing/
2. Thinking Mode: https://api-docs.deepseek.com/guides/thinking_mode/
3. Vision: https://api-docs.deepseek.com/guides/vision/
4. Tool Calls: https://api-docs.deepseek.com/guides/tool_calls/
5. JSON Output: https://api-docs.deepseek.com/guides/json_mode/
6. Chat Completions API reference (request and `usage` fields): https://api-docs.deepseek.com/api/create-chat-completion/
7. Files API: https://api-docs.deepseek.com/guides/files_api/
8. File Parsing: https://api-docs.deepseek.com/guides/document_parsing/
9. OrcaRouter model card, V4 Flash (base URL, code sample, comparison): https://www.orcarouter.ai/models/deepseek/deepseek-v4-flash
10. OrcaRouter model data, V4.1 Flash 1017: https://www.orcarouter.ai/api/public/models/deepseek/deepseek-v4.1-flash-1017
11. OrcaRouter Free: https://www.orcarouter.ai/models/orcarouter/free
12. NVIDIA build catalog, DeepSeek V4.1 Flash (Model Availability box): https://build.nvidia.com/deepseek-ai/deepseek-v4.1-flash
13. NVIDIA build catalog, DeepSeek V4 Flash: https://build.nvidia.com/deepseek-ai/deepseek-v4-flash
14. OrcaRouter, DeepSeek V4.1 Flash (Free): https://www.orcarouter.ai/models/deepseek/deepseek-v4.1-flash-free
