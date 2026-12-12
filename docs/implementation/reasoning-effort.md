# Reasoning effort for agent inference

## Configure a model

In **Settings → LLM Providers**, edit the profile and refresh its model catalog. Choose a provider
reasoning default, or leave **Automatic** selected. Expand **Per-model reasoning settings** to
choose another default for one model. Save the profile. First-run setup offers the same controls.

C-Sweet recognizes Basalt's Qwen4 35B A3B when a Custom or OpenAI-compatible catalog reports
`owned_by=basalt` and `qwen4-35b-a3b`. Refresh and save an existing profile once to retain
that engine identification. The supported settings are Off, Low, High, and Extra high.
The same model ID on another server can have different controls.

With LM Studio or Ollama, select a model and use **Read model settings from engine** to inspect
native metadata. This requests only the selected model's metadata on Ollama and looks up the
selected key in LM Studio's inventory. It does not run inference. Review the format and levels
before saving. An engine may expose different controls through its native and compatible APIs.

For aliases or other engines, select a request format and check only the levels accepted by the
server. Choose **Automatic** for the format to restore the built-in mapping or **disabled** to
suppress effort controls for a known incompatible model. Changing the format clears the previous
per-model default. A disabled mapping and an explicit Off request have different effects. Off
asks the model to disable thinking, while a disabled mapping sends no effort control.

## Choose defaults for agents

Set an agent default in its configuration or an instance default in employee settings. Use
**Use default** to remove an instance override. A selected level stays pinned even if the agent
default currently matches it. Changing the agent default normally affects all inheriting instances.

**Migrate agents** supports provider and model, reasoning effort alone, or both. Review the
selection and skipped agents before applying. Including existing instances removes their overrides
for the changed settings. Leaving them out preserves their previous choices, including automatic
provider inheritance. Other settings are retained. Effort-only edits preserve each model. A
model-only move keeps the stored effort preference and resolves compatibility on the new route.

## Runtime contract

`ReasoningCapabilityResolver.Resolve` tries the following values in order.

1. The developer's explicit SDK request for the current call
2. Instance default
3. Agent definition default
4. Provider's per-model default
5. Provider-wide default
6. Native engine behavior when no effort field is sent

Agent developers should leave `ChatOptions.Reasoning.Effort` unset for routine use. Set it for
a specific task with a known need, for example `new ReasoningOptions { Effort = ReasoningEffort.High }`.
The next call resolves independently. `ReasoningOptions.Output` remains independent.
High and Extra high can increase latency and token consumption within the existing output capacity.

A known unsupported level falls through with a diagnostic. The platform never rounds a requested
level to a different level. Unknown mappings keep legacy SDK requests working and ignore configured
defaults until mapped. Inspect `AgentRunLog.InferenceSettingsJson` for the requested, configured
and effective effort, source and warning. This records request intent. A provider can still ignore
a field it accepts.

`ReasoningRoute.Apply` emits the selected format before provider dispatch and billing checks.
The supported request formats are `reasoning_effort`, `reasoning.effort`, `thinking.type` with
optional effort, and `chat_template_kwargs.enable_thinking`. The resolver contains the model
allowlists. Any new mapping needs an outgoing request regression for the actual engine.
Catalog discovery and saved overrides are separate from inference. No catalog call is required
during generation.

## Rollout

Apply the `LlmReasoningSettings` EF migration through normal deployment. Existing profiles have
no configured effort. The optional `llmReasoningEffort` field belongs to Headquarters and stays
out of agent runtime settings. Existing SDK packages continue working. Publish agent changes
and update them through Installed Agents to receive the new per-call preferences.
