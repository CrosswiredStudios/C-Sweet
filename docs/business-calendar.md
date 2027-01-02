# Business calendar

Each business has a shared calendar under business navigation. Month, week and agenda routes preserve the selected view when switching businesses. Configure the business time zone in Calendar settings; existing businesses default to UTC.

Active members can read. Contributors can create and edit their own events; managers and the CEO can edit all events. Scheduling authority follows the reporting hierarchy, with CEO access to all active workers. Agent manifest requests require the existing installation upgrade permission review; installing an update does not silently approve new access.

Events support local timed or all-day boundaries, attendees, reminders and daily/weekly/monthly/yearly recurrence. Monthly and yearly recurrence skips invalid dates. Spring-forward gaps advance to the first valid minute; ambiguous fall-back times use the earlier instant. An occurrence exception retains its original local recurrence key. All-day end dates are exclusive.

Work instructions create one assignment per occurrence. Existing backlog personal items can be activated once. Scheduling does not grant execution authority: work uses the canonical personal work service and its approvals, outbox and runtime activation. Unsupported agent work remains blocked through the existing work lifecycle. Blocked scheduling appears on the calendar; correct the cause and save the event to retry. Editing a dispatched one-time event retains its assignment link without replaying it.

Recovery executes missed one-time work. Recurring instructions create separate assignments for the latest period and up to 32 earlier periods per pass that fell due under the current schedule. Each period has its own dispatch receipt and work key. Recovery rechecks current authority before assigning work. Earlier dates that predate creation or the latest edit stay skipped. An existing work item scheduled for activation still activates only for the latest due period. Historical dispatch records keep their recorded status.

Reminders coalesce overdue notices per event and recipient. Already-created assignments remain managed in Work. Calendar cancellations retain tombstones, revisions and transactional change records for future synchronization adapters.

HTTP routes are under `/api/organizations/{organizationId}/calendar`. The SDK exposes typed operations through `context.Platform.Calendar`; capability names and reminder event contracts are in `CSweet.WorkManagement.Contracts`. Calendar creation uses a caller-supplied idempotency key; edits and cancellations require an expected revision.

The additive `AddBusinessCalendar` migration provisions existing calendars. New business creation provisions a UTC calendar. Run the normal application migration/deployment workflow. The AgentHost calendar worker polls every 15 seconds; the UI polls reminders every 30 seconds.

Release packages: WorkManagement.Contracts 3.20.0 and Agent.SDK 3.40.0. The populated SDK checkout is `../CSweet.Agent.Sdk`; the legacy `../CSweetAgentSdk` location is only a fallback. First-party agent manifests, model tools, reminder handling, versions and permission tests are updated together.

Validation: 17 calendar unit tests, two HTTP authentication tests, and a PostgreSQL scenario covering fresh migrations, six competing schedulers, restart recovery, both work trigger types, durable targeted reminder/work outbox events, cancellation races and simultaneous edits. An additional calendar-to-inbox test verifies targeted delivery, deduplication and runtime activation requests through the existing dispatcher. The full unit run reports 1,696 passed, two failed and nine skipped; the failures concern optional Command Center briefing settings and an empty agent manifest fixture, outside calendar. SDK/contracts suites, agent tests/self-tests, template generation, local NuGet packing and all 23 final agent release-note/package identities were verified. Live month/week/agenda views and the event form were inspected without creating business data. Actual provider execution by a live installed agent was not invoked.

The relational tests exposed a wrapped PostgreSQL deadlock that could be mistaken for blocked work. Database transaction conflicts now roll back and retry on the next scheduler pulse; calendar mutation conflicts return the normal refresh-and-retry response. Permission and eligibility failures remain actionable blocked work.

To repeat relational validation, set `CSWEET_CALENDAR_TEST_POSTGRES` to a dedicated PostgreSQL database whose name starts with `calendar_validation`, then run `dotnet test tests/CSweet.IntegrationTests --filter FullyQualifiedName~Calendar`. The test applies migrations and writes synthetic data; never point it at a business database. Without that environment variable the relational test is explicitly skipped. The temporary validation container used during implementation was removed.
