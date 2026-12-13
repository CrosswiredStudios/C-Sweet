# Annual tax rules and form checks

The agent owns calculations and evidence. Finance owns the private preview, checks on the reply and local downloads. Each release pairs a reviewed edition with a compatible client. The [filing guide](finance-filing.md) covers the interview and limitations.

## Updating a year

1. In TaxPrep, follow `docs/annual-rules.md`. Use `python scripts/tax-edition.py stage 2026 2027` for a separate candidate and checklist. Compare the edited candidate with `python scripts/tax-edition.py compare 2026 artifacts/rule-review/2027/2027.json`. Verify every continuing, expiring or new rule against official publications for the new year. Keep prior years reproducible.
2. Use the TaxPrep `Rules/<year>.json` edition for limits and conventional brackets. Add explicit calculation code and eligibility tests for new programs or unusual bases. Cover inception and expiration, amended limits, boundary cases, prior year replay and corrected records. Increment the revision for a change to behavior. Never enable a candidate from downloaded text or model output.
3. Run `scripts/sync-return-checks.py` on the reviewed edition. It checks the generated `TaxLimits2026.g.cs` by default. Use `--write` to update after review. Inspect the diff. The fingerprint binds the agent reply to the reviewed rule data including the California table digest. Regenerate drafts when editions change.
4. For changed forms, verify agency, year, revision, SHA-256, field names, page geometry and the official line instructions. Keep hashes and widget mappings in `scripts/return-forms/<year>.json`. Check line producers in TaxPrep, reconciliation in `ReturnSchedules2026` and the PDF writer in `ReturnForms2026`. Use `python scripts/build-return-forms.py <folder>` to rebuild after review. Update `ReturnForms2026.Pin` only after inspecting the result. Verify rendered pages as well as fields.
5. Register supported years explicitly. The release check currently targets 2026. A new year requires a reviewed interview, form implementation, release script entry and synthetic handoff tests. Keep regional comparisons, state-specific calculations, official forms and agency filing approval separate in coverage reports.

## Running the 2026 pipeline

Use PowerShell 7, .NET 10, restored C-Sweet dependencies and Python 3.13 with pypdf 6.21.4 and ReportLab 4.4.9. Put blank IRS forms named according to the first element of each `Sources` entry plus `.pdf` and the [California table](https://www.ftb.ca.gov/forms/2026/2026-540-taxtable.pdf) named `540-taxtable.pdf` in a local folder. Keep taxpayer documents out of this folder.

```powershell
$agent = 'D:/Repositories/CSweet.Agent.Finance.TaxPrep'
python scripts/sync-return-checks.py "$agent/src/CSweet.Agent.Finance.TaxPrep/Rules/2026.json" --year 2026
./scripts/Test-TaxEdition.ps1 -TaxPrepRoot $agent -PublicForms ./artifacts/public-forms -Python python
```

The check stops on differences in the generated checks, state table or templates. It isolates the agent build under the agent repository, passes fresh synthetic replies to the client tests and independently inspects the resulting PDF archives. Find the test reports and synthetic examples under `artifacts/tax-editions/2026/<run>`. Run the live vision and public source checks separately. Repeat the gate before release without `-SkipClientBuild`.

A passing run verifies the supported draft paths. Remaining work includes federal schedules for additional credits and business activity, state-specific adjustments and official returns, authorized versioned schemas, agency tests, signing, submission and acknowledgments. See [e-file application](finance-efile-application.md).
