# First-spend customer walkthrough

Run `dotnet run --project tests/CSweet.Finance.AcceptanceHarness -c Release` from the C-Sweet repository and open [provider setup](http://127.0.0.1:5298/settings/llm-providers). This loopback fixture uses the product’s provider editor, budget panel, receipt page and API endpoints. It supplies an in-memory Studio business, a signed-in test CEO, simulated provider discovery and simulated inference responses. Use a synthetic value for the API key.

1. Add a DeepSeek provider, retrieve the model list, choose the model and connect. Inspect the missing-maximum notice. Open **Studio paid account** to inspect an account with verified example terms and a local alternative.
2. Open **CEO approvals**. For **Draft the launch brief**, review one request and approve up to $2 once. Follow **View work receipts** to inspect the tokens, reserved amount, recorded charge and release. Expand **Audit details** for the price version and approval reference.
3. Return to **CEO approvals**. For **Prepare the team update**, choose **Use a local model**, select **Office · office-local** and confirm the job-specific choice. Open its receipt and inspect the local authorization and provider charge.

The fixture exercises the same agent and work-queue flow as `PlatformLlmCapabilityHandlerTests.ReviewedFirstSpendResumesOriginalAssignmentOnce`. Restarting the harness creates a fresh test business.
