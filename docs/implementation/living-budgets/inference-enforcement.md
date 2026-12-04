# Enforcing paid inference budgets

In **Approvals → Paid inference budgets**, the CEO can appoint a separate current employee as CFO. A human CFO selects the business or project, enters a new total USD limit and sends it to the CEO. An agent CFO has a native first-spend rule that proposes the minimum whole-cent increase needed to cover one bounded request. Its recommendation runs without calling a model. The CEO reviews each scope and can approve or decline independently.

A business or project starts with no spending limit. Paid providers can bill for usage until the CEO sets a limit. An explicitly approved $0 limit blocks paid work. Local inference can continue at either setting. The CFO can propose a monthly or lifetime USD limit for the business, a project or an individual employee. Employees inherit the applicable project and business limits until given their own ceiling. A single reservation counts toward every applicable limit. Monthly limits renew at midnight UTC on the first of the month. Settlement belongs to the original reservation month, even when the provider receipt arrives later. Approval checks the current assignments, budget revision and committed exposure for the proposed period.

## When a paid model reaches its limit

In **Approvals → Paid inference budgets → When a paid model runs out of budget**, the CEO can instruct all agents or one employee to pause for funding, use a selected local provider and model, or let the CFO choose a compatible local model. The employee instruction takes precedence until the CEO selects **Follow the business instruction**. Choosing a local route leaves the preferred paid provider and its budget intact. The next request tries the paid route again. An increase still needs the CEO’s approval.

For example, an employee whose $100 DeepSeek allowance is spent can continue on a verified office model. Local routing in the agent broker requires a budget denial before the first physical paid send. The selected model must support the request’s tools, media and structured output. A named model is bound to the reviewed provider configuration. Delegated selection requires a current CFO and considers enabled, verified local endpoints, prioritizing providers with successful connection checks. A benchmark stays on its assigned model. Missing prices, lost paid responses and revoked permissions follow their usual recovery paths.

The default is to ask. With automatic fallback, leave switch notifications off for exceptions only. With notifications enabled, repeated switches under one instruction to the same provider generate one CFO notice per UTC day. Usage receipts still record every local call, its $0 incremental charge, the original denied request and the CEO instruction. Finance can inspect the same standing instructions after a restart. A warning defaults to 80% of spent plus reserved funds and can be changed in the budget proposal.

With CFO 0.2.0, the CEO can say **“Use a local model when the budget runs out and only notify me if work stops”** in a private conversation with Priya. **“Use a local model when the budget runs out and notify me when you switch”** enables switch notices. **“Ask me before switching models when the budget runs out”** restores the default. Headquarters verifies the original message, participants and current officers before recording the instruction. Picking a specific fallback model or overriding an individual employee uses the Approvals screen.

## Provider coverage

Choosing a local runtime preset with a loopback or private-network endpoint identifies a self-hosted provider. For other owned endpoints, configure the complete base URL in the API and AgentHost. Only list endpoints under your control that incur zero incremental provider charges, including their upstreams. Public Models.dev billers always follow the paid path.

```json
{
  "CSweet": {
    "InferenceBudgets": {
      "OwnedEndpoints": ["http://my-ollama-server:11434/v1"],
      "ProviderLimits": {
        "<provider profile GUID>": {
          "Endpoint": "https://api.deepseek.com/v1",
          "SecretName": "<profile secret reference>",
          "Models": [
            {
              "Model": "<exact billed model>",
              "MaximumUsd": 0.25,
              "ValidUntil": "<UTC expiry of verified terms>",
              "VerifiedTariff": "<optional ModelPriceVersion.Id>"
            }
          ]
        }
      }
    }
  }
}
```

The amount above illustrates the configuration format. Obtain an **all-inclusive supplier-enforced or contractual maximum per physical request** for the specified account and model. An estimate, a typical call cost, a spending alert or an output-token setting does not establish that maximum. An account or model without verified terms stays blocked. Set `VerifiedTariff` only when the supplier agreement bills the complete request according to that specific catalog version and the reported token dimensions. Omit the key if this has not been verified. Catalog changes require a new verification before token receipts can release unused funds. The provider setup screen can verify model discovery without generating paid tokens.

## Reviewing a waiting job

For a saved direct DeepSeek account, **Agent spending** verifies the selected model against the supplier's published peak and off-peak text rates and the imported Models.dev tariff. It reserves enough for the entire input and output windows, including reasoning, before sending one text completion. The smaller **Test one request** maximum applies only to its fixed prompt and output limit. Unknown prices, stale terms, files and provider-hosted tools require another verified billing route. Each physical attempt retains its approved tariff version. [DeepSeek pricing](https://api-docs.deepseek.com/quick_start/pricing/)

With a compatible local fallback, work can continue when the next paid request exceeds a ceiling. When switch notifications are enabled, the appointed CFO proposes enough to cover the request under each affected ceiling. Subsequent requests try the preferred provider again after the CEO approves sufficient funds.

`ModelsDevTariff` resolves the Chinese public holiday condition from the published 2026 and 2027 schedules. An uncovered year leaves a range. Finance can use **Recheck saved usage** on an earlier hold after calendar coverage becomes available. When an interrupted employee assignment returns to the queue, it gets priority over that employee’s background memory enrichment. [2026 schedule](https://en.bjhd.gov.cn/workinginhaidian/supportingservices/publicholidays/202512/t20251211_4797062.shtml) · [2027 schedule](https://english.www.gov.cn/policies/latestreleases/202611/06/content_WS6aed74dcc6d00ca5f9a0e22e.html)

In **Approvals**, open the job’s spending request. The card identifies the employee, business, project, provider account and model. It shows the maximum for the next provider request alongside the funds currently available. A finance leader can also reach the card from the work item.

- **Review one request** lets the human CEO approve a single physical provider attempt. The approval records the request fingerprint, scope revisions, billing account, price version, maximum and expiry. The original assignment returns to its queue. A changed request or rate needs a fresh review. Settlement releases unused funds. The one-time approval creates no additional allowance for other work.
- **Use a local model** lists compatible models on verified, owned endpoints. Choosing one applies to this job. The receipt links the local call to the denied paid call and the decision. Standing fallback and notification preferences remain available below the budget table.
- **Review a broader budget** establishes a business ceiling and an optional project share through the first of next month at 00:00 UTC. The CEO reviews the amounts before approving. An insufficient project share leaves the job waiting. Changes to an ongoing budget follow the CFO amendment flow.
- **Keep waiting** leaves the work available for later review. When a paid model lacks a confirmed maximum or supported price, the card links to provider settings and offers compatible local choices.

`InferenceBudgetService.DecideRequestAsync` and `ReserveAsync` serialize decisions and admissions per business. `ReviewedFirstSpendResumesOriginalAssignmentOnce` follows a real agent callback through the inbox, broker, provider transport, ledger and receipt. [Browser walkthrough](../../../tests/CSweet.Finance.AcceptanceHarness/README.md)

## Dispatch, audit and recovery

- `InferenceBudgetService.ReserveAsync` loads the platform receipt, checks both limits inside one PostgreSQL transaction and commits one `InferenceSpend` before the transport sends. Separate AgentHost processes share the business advisory lock. Each retry is another physical attempt. Missing scope, terms or a listed text price blocks dispatch.
- Each reservation links the business, project, employee, run receipt, physical attempt, maximum and frozen price version. A completed response with exact usage under verified billing terms settles the final attempt. An earlier retry requires its own supplier evidence. Uncertain sends, missing usage and ambiguous prices retain the full reservation.
- In Approvals, select a reserved balance to see the attempts in that budget period. “Review charges across all periods” also finds older holds and disputed charges. Finance can inspect the evidence, recheck saved usage, or propose an invoice-backed amount. A different, currently appointed CEO approves or declines. A new receipt supersedes a pending decision. Routine settlements appear in Priya’s reports. A receipt that contradicts an earlier recorded charge gets a separate review.
- For trusted billing adapters, `POST /api/finance/receipts/{organizationId}/{providerId}/{holdId}` accepts JSON with `supplierReference`, `model`, `inputTokens`, `outputTokens` and optional `cachedTokens` and `reasoningTokens`. Both totals must be present, including explicit zeros. Correlate the supplier reference to the physical request before submitting. The adapter authenticates over TLS with its own high-entropy bearer token. Configure its SHA-256 hex digest in `CSweet:InferenceBudgets:ReceiptSources:{organizationId}:{providerId}:TokenSha256`. This opt-in endpoint requires a separately integrated adapter. Configuring a DeepSeek model alone supplies no billing feed.
- `AcceptSupplierReceiptAsync` saves the receipt, original rate-based settlement and eligible work wake in one transaction. Repeating the same supplier reference and usage returns the current recorded amount. Conflicting evidence is rejected. `LateSupplierReceiptReleasesEightyCentsOnceAcrossRestartAndConcurrentReplay` qualifies this flow on disposable PostgreSQL.
- On insufficient funds before the first send, leased agent work enters `WaitingForBudget`. The blocked attempt closes. The CFO receives a funding notification, or the CEO receives an appointment prompt. Approval or a settled receipt that releases reserved funds rechecks both scopes, returns eligible jobs to their original queue and commits a wake event with the change. Ordinary claim processing recovers the job even if the event is missed. It receives a fresh lease and repeats the checks before sending. Direct interactive calls can be retried after approval.
- `InferenceBudgetTests.ConcurrentConnectionsCannotOverspendEitherCeiling` requires `CSWEET_BUDGET_TEST_POSTGRES` to reference a disposable loopback PostgreSQL server. It creates, migrates and removes its own database, races independent clients at an instrumented provider transport and checks both the ledger and the number of sends. `FundingApprovalResumesOriginalWorkOnOneFreshLease` exercises both approval orders, replacement hosts and stale delivery through the SDK callback.
