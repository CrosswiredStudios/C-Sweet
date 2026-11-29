# Detected model capabilities and structured output (plan, 2026-11-28)

Status: proposed for team review. Not implemented.

## Problem

Owners describe each model provider with four checkboxes on the provider page: streaming, structured output, tool calling and vision. Owners can't know these answers, and the boxes cause real problems:

- **The connection test only checks what's ticked, and doesn't test the real feature.** `LlmConnectionTester` runs the structured-output check only when the box is ticked. Even then it asks for JSON in the prompt and never sends `response_format`, so DeepSeek passes the test and still rejects real schema requests with HTTP 400 "This response_format type is unavailable now".
- **Wrong defaults.** Onboarding saves structured output, tool calling and vision as off. The local presets (LM Studio, Unsloth Studio, Ollama, vLLM) hard-code structured output off, although those servers support schema-constrained decoding.
- **Only the default model is tested.** Agents can run on a different model set per agent (`llmModel`), and nobody tests that model.
- **Structured output is now off for everyone.** After DeepSeek's rejection broke the GDD review, commit `2b45021b` (November 25) stopped sending `response_format` to any provider. Headquarters writes the schema into the instructions instead, and `AgentModelJson` validates and corrects the reply. That's safe everywhere, but no provider enforces the schema now, even the ones that can. Constrained decoding helps small models most.

## Goal

Headquarters finds out what each model supports and records it. Owners never answer capability questions. Every agent request uses the strongest structured-output mode the model accepts, and falls back safely when a provider changes its mind.

## Design

### 1. Probe each model and record the result

Add a table `LlmModelCapabilities`, one row per provider profile and model:

| Column | Meaning |
|---|---|
| `ProviderProfileId`, `Model` | Unique key |
| `StructuredOutput` | `Unknown`, `PromptOnly`, `JsonObject` or `JsonSchema` |
| `SupportsStreaming`, `SupportsToolCalling`, `SupportsVision` | Probe results |
| `ProfileFingerprint` | Base URL, provider type and key reference at probe time; a change makes the row stale |
| `TestedAt`, `LastFailure` | When and why |

The probes use the existing raw OpenAI-compatible client, extended to send `response_format`. Each probe is a few tokens and has a short timeout.

| Capability | Probe | Recorded when |
|---|---|---|
| Schema | A plain-text prompt ("Say hello") with a strict schema requiring `{"answer":"ok"}`. Only an enforcing server can return matching JSON. | 2xx and the reply matches → `JsonSchema`. A 2xx plain-text reply means the field was silently ignored, which counts as unsupported. |
| JSON mode | `response_format: json_object` with a prompt that contains the word "json" (DeepSeek requires it) | 2xx and the reply parses as a JSON object → `JsonObject` |
| Neither | | `PromptOnly` |
| Streaming | Existing streaming check, no longer gated by a checkbox | |
| Tool calling | Existing tool-call check, no longer gated | |
| Vision | A tiny generated image of one solid color; ask for the color | Correct answer → supported |

**When probes run:**

- **When a provider is saved** (create, or a change to URL, key or default model): probe the default model. Today the test is a separate button.
- **When an agent's model is set or changed**: probe that model in the background.
- **At dispatch with no current record**: use `PromptOnly` for that request, which is today's behavior, and queue a probe.
- **After a run-time rejection** (section 3), and from a "Re-test" button.
- **Staleness:** treat a row as stale when the fingerprint no longer matches. Possibly also after 7 days, since DeepSeek's message ("unavailable now") suggests support can change.

### 2. Use the strongest mode at dispatch

In `PlatformLlmCapabilityHandler`, when an agent sends `ResponseSchema`:

| Recorded mode | Request sent |
|---|---|
| `JsonSchema` | `ChatResponseFormat.ForJsonSchema(schema, name)`, plus today's schema instruction |
| `JsonObject` | `ChatResponseFormat.Json`, plus the schema instruction. The instruction must contain lowercase "json". |
| `PromptOnly` or `Unknown` | Today's behavior: schema instruction only |

Keep the schema instruction in every mode. It costs a few hundred tokens and keeps behavior identical when a mode is downgraded.

Agents don't change. They keep asking for a schema, and `AgentModelJson` keeps validating, so a reply that misses the schema is still caught.

**To verify during implementation:** whether Microsoft.Extensions.AI's OpenAI adapter sends `strict: true` by default. OpenAI's strict mode rejects schemas without `additionalProperties: false` or with optional properties, and some agent schemas may not meet that. If it does, send non-strict, or check each schema against the strict rules first.

### 3. Fall back on run-time rejections

A provider can reject a mode the probe accepted: support changes, or one schema hits a provider limit. When a request that carried a `response_format` gets HTTP 400 before any content has streamed:

1. Retry that request once with the next weaker mode (`JsonSchema` → `JsonObject` → `PromptOnly`). Nothing reached the agent yet, so the retry is invisible to it.
2. Queue a re-probe of the model. Change the stored mode only if the re-probe agrees, so one awkward schema doesn't downgrade the model for every agent.
3. Record the failure and the retry on the run log, so live-run analysis can see it.

### 4. Remove the checkboxes

- **Provider page:** show the detected capabilities read-only for the default model and each model in use, with a "Re-test" button.
- **Onboarding** stops sending capability values. The local presets stop hard-coding them.
- **API contracts:** `Supports*` fields on the create and update requests become ignored and are marked obsolete. They stay in responses, derived from the default model's row, for compatibility.
- `LlmProviderProfile.Supports*` columns stay for one release, filled from the default model's row. Then they're removed. The only run-time use found is `SupportsStreaming`, which picks streaming or non-streaming calls in `OpenAiCompatibleLlmProviderFactory`; read it from the model row. The flags also feed the dispatch fingerprint and `AgentMemoryService`'s provider summary, so check those during implementation.

## Phases

Each phase can be released and tested on its own.

1. **Detect and record.** Add the table and migration, the per-model probes (no checkbox gating), probing on provider save and on agent model change, and the read-only capability display with Re-test. No change to dispatch yet.
   - Test: connect DeepSeek and see `JsonObject`. Connect OpenAI or a local vLLM and see `JsonSchema`. Point at a server that ignores `response_format` and see `PromptOnly`.
2. **Use it at dispatch.** Mode selection, the run-time fallback and the re-probe.
   - Test: the GDD review on `deepseek-flash` succeeds in `JsonObject` mode. A simulated 400 on a `JsonSchema` model retries once in `JsonObject` and delivers one reply. The run log records both attempts.
3. **Remove the checkboxes.** UI, onboarding, presets and contract deprecation. Then, one release later, drop the profile columns.

## Tests

- **Probe classification** against fake HTTP servers: an enforcing server, a server that ignores `response_format`, DeepSeek's 400, JSON mode only, timeouts.
- **Handler, one test per mode:** the `ResponseFormat` sent and the instruction text, including lowercase "json" for `JsonObject`.
- **Fallback:** a 400 before streaming retries once and delivers a single reply. A 400 after content has streamed is not retried. A re-probe that disagrees leaves the stored mode unchanged.
- **Keep `2b45021b`'s tests,** including the DeepSeek 400 replay, for `PromptOnly`.
- **Testing framework:** the checkpoint model endpoint should report the mode it was given, so live-model scenarios record which mode they ran under.

## Open questions

1. Re-probe on a schedule (for example, every 7 days) as well as on change and failure?
2. Probe every model a provider lists, or only the default model and models assigned to agents? This plan uses the second, to avoid cost on metered providers with large catalogs.
3. Is vision detection wanted now, or should the vision flag stay until an agent uses images?
