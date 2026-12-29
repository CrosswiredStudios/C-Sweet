# Ready-to-review ticket benchmark

## Retained QA recovery

`AutonomousQaRecoveryTests.Autonomous_qa_result_reaches_done_once` runs the isolated inbox and
`IntegratedQaTests.Independent_QA_assesses_the_integrated_commit` together. The archived-result test
checks delivery only. The scripted restart test checks platform invariants only.

Build GameRoleWorkflow and TicketReplay in Release. Set `CSWEET_QA_WORKER` to a fresh copy of the
TicketReplay output, `CSWEET_QA_IMAGE` to the Office replay image, and `CSWEET_REVIEW_MODEL_URL`
and `CSWEET_REVIEW_MODEL` to the approved local endpoint and model. Set `CSWEET_QA_LIVE_OUTPUT`
to a new directory alongside these private fixture folders.

* `input/ticket.json` contains the approved planning, original delivery, second assignment and stop.
  `input/state.json` contains its operating state records.
* `qa/integration.json` contains the review, repository, source, target and integrated commit.
  `qa/source.zip` is the exact Git archive. `cache` contains offline dependencies.

Run GameRoleWorkflow with `--filter FullyQualifiedName~Autonomous_qa_result_reaches_done_once`.
The third lease starts the worker. The model chooses tools, writes and critiques the test, submits
the report and audits evidence. The worker has no live board access. Check `requests.jsonl`, the
executed script and checks in `recovery.json`, the verdict in `qa.json` and the workflow result.
Completion requires one publication, integration and validation. To check delivery separately,
set `CSWEET_QA_REPLAY_RESULT` to an existing result and run `Archived_qa_result_reaches_done_once`.

## Developer replay

`TicketReplayTests.Assigned_engineer_publishes_from_the_recorded_ticket` delivers the assigned work to Adrian through `AgentTestHost`. A real model drives his production tools, project commands and submission checks. The fixture supplies the work item, checkpoint storage and disposable Git publication. The synthetic Git base contains the exact captured starting tree. The historical base SHA is retained separately in the review handoff.

## Inputs

Use a fresh input directory per ticket. Put a Git archive of its pre-implementation target at `base.zip`. Put the captured title, description, full planning specification and original target SHA in `ticket.json`, under `title`, `description`, `planning` and `target`. Exclude later implementations and review findings from both inputs. A treatment directory can contain `brief.txt`, which is appended to the implementation instructions. Victor receives the original planning specification for both arms.

Build the test project in Release. Populate an npm cache for the same Linux image and architecture using the ticket's package lock. The trial runs a clean offline install before starting the callback. The container uses the production command environment's cache and home paths and the image's Chromium executable.

```powershell
dotnet build tests/CSweet.TicketReplay.Tests -c Release -p:UseAppHost=false
$bench = 'artifacts/prism-sprint2-benchmark'
python tests/CSweet.TicketReplay.Tests/run-replay.py --input "$bench/input" --cache "$bench/npm-cache" --output "$bench/next-original" --url $env:CSWEET_REPLAY_URL --model $env:CSWEET_REPLAY_MODEL
python tests/CSweet.TicketReplay.Tests/run-replay.py --input "$bench/input" --cache "$bench/npm-cache" --output "$bench/next-treatment" --variant tests/CSweet.TicketReplay.Tests/variants/scenario-contract --url $env:CSWEET_REPLAY_URL --model $env:CSWEET_REPLAY_MODEL
```

Use an unused output directory. The runner requires Docker and the local `csweet/chromium-ci-verification:local` image (or an equivalent image supplied with `--image`). It mounts the inputs read-only. A loopback relay inside the offline container forwards model requests to a single host-configured endpoint. For a protected provider, `--key-variable` names the host environment variable holding its key.

Each completed callback writes its outcome and elapsed seconds to `result.json`. A publication also writes the exact snapshot and a reviewer fixture containing the candidate SHA, target SHA, patch and validation receipts. Run the existing Technical Director test `Replay_published_ticket_with_local_model` with `CSWEET_REVIEW_FIXTURE` set to this fixture and `CSWEET_REVIEW_MODEL_URL` and `CSWEET_REVIEW_MODEL` set to the judge endpoint and model. A first publication, a technical approval, an independent QA pass and a completed ticket are distinct measurements.

To benchmark recovery, pass `--resume <draft-source.zip>` with the same original input directory. This starts a fresh assignment with the retained source and empty broker state. Git inspection and the reviewer diff still use the original target. Record the initial failure and its elapsed time alongside the recovery. The host relay enforces the trial time limit. The client permits long individual generations, matching the platform's default.

For the executable-plan trial, use the `variants/executable-contract` treatment and pass `--check tests/CSweet.TicketReplay.Tests/check-submission.mjs`. The developer receives a read-only script at `/planner/check-submission.mjs` and can run it before publishing. The gate is visible training evidence in this arm. Victor still receives the full submitted patch and the original acceptance criteria.

## Historical controls

`check-history.mjs` exercises the six reviewed #16 archives in real Chromium. It assumes the recorded hook and runner interface. It installs a non-default fixture, performs partial updates, emits an event, resets and widens the paddle. It also runs each candidate's own verifier on a clean page and three pages with one injected defect apiece, using the browser's request log. A parser check distinguishes a missing directory argument from a later file-open failure. Rejected historical revisions supplied the cases, so this is retrospective coverage.

`check-baseline.mjs` exercises #15's verifier with the WebGL2 guard inverted. `check-audio.mjs` serves the #17 builds with extensionless same-origin and cross-origin audio responses and counts the requests. `check-scene.mjs` reads the paddle's colored pixels on #18. Run these scripts inside the offline image with extracted revisions as positional arguments after restoring their locked dependencies.

`check-submission.mjs` challenges a fresh #16 publication independently of its internal verifier functions. Extract its candidate archive to a disposable directory, restore the lockfile, and run the script from that directory with the documented window hook key and one valid event argument. For example, `prismBreakScenario wall-bounce` emits a string. `__prismScenario collision kind ok-state` emits `{kind:'collision'}` and preserves the reset method's documented success envelope during the no-op check. The script builds a clean wrapper and four faulty variants. A separate Chromium session records whether each injected fault executes. Read the reported command diagnostic before counting a nonzero exit as a detected defect.

Add `--gate` to return a failing command when a planted defect cannot be exercised or the submitted verifier accepts it. This permits running the check in the developer workspace before technical review. The historical board and its workflow do not depend on this benchmark.

`--alternate-media` changes the late fetch to a different path and extension. `--boot-probe` adds a request at initial page load and counts the browser's request event. These two follow-up probes were withheld from the executable-plan trial.

## Run #16 through independent QA

The automatic-gate variant publishes a Git bundle. A second offline worker checks out its exact HEAD, runs the clean build and tests, then challenges the submitted verifier in Chromium. The gate records all six observations in `pre-review.log`, plus its exit status, time and commit pair in `pre-review.json`. A failed challenge returns exit code 2 and retains the candidate.

```powershell
$runner = 'tests/CSweet.TicketReplay.Tests'
$assembly = "$runner/bin/Release/net10.0"
docker build --pull=false --network none -t csweet/ticket-replay-qa:local -f "$runner/Dockerfile.qa" $runner
python "$runner/run-replay.py" --input "$bench/input" --cache "$bench/npm-cache" --output "$bench/author" --assembly-dir $assembly --variant "$runner/variants/automatic-gate" --pre-review prismBreakScenario wall-bounce --url $env:CSWEET_REPLAY_URL --model $env:CSWEET_REPLAY_MODEL --minutes 120
python "$runner/run-journey.py" --author "$bench/author" --input "$bench/input" --cache "$bench/npm-cache" --output "$bench/journey" --assembly-dir $assembly --url $env:CSWEET_REPLAY_URL --model $env:CSWEET_REPLAY_MODEL
```

Use fresh output directories. The journey returns observed gate, review or QA failures to Adrian with the retained source (up to three repairs by default). Victor receives the real publication outcome, the original planning specification and earlier review outcomes. After approval, the journey verifies both commit IDs, creates a two-parent merge with the approved tree and sends the archive and Victor's complete outcome to Rohan. The isolated `stage.json` records Done only after his production callback returns a passing verdict on that merged SHA. No live board is attached.

The technical-review input also includes an independent validation receipt with the published SHA, verifier exit codes, observed fault hits and forbidden URL diagnostics. The original author outcome remains available verbatim. To compare evidence on the same change, give `--review-history` the previous `review-input.json` for that candidate and set `--max-repairs 0`. The runner verifies both commit IDs before adopting that prior review history.

For a plan that explicitly calls for a named npm scenario, run the developer replay on the original plan. Pass `--published-scenario wall-reflection` to `run-journey.py` for #21. This path reads the developer's measured receipt and checks the published archive hash, scenario name, successful execution and induced failing exit before sending the publication to Victor. It can return an independent review or QA finding to the developer for repair.

After independent QA passes, the opt-in `Accepted_replay_QA_releases_the_dependent_ticket_worker_lease` test exercises the scheduler. Set `CSWEET_PRISM_REPLAY_BOARD` to the original board export, `CSWEET_PRISM_REPLAY_SUBMISSION` to the passing submission directory and `CSWEET_PRISM_REPLAY_NEXT` to the dependent ticket identifier. Run the test in `CSweet.GameRoleWorkflow.Tests`. It restores the two tickets in an isolated staffed sprint, replays the saved QA result on the reviewed repository and commit, and checks the dependent worker's lease before and after the platform accepts that result.

## Verification memory transfer

`run-replay.py` saves the developer's SQLite memory store and a receipt for each memory read or write. The assigned developer calls the normal SDK memory interface. The test host binds those calls to a fixed fixture employee and organization. Platform grants, ingestion and live-board delivery are outside this replay.

Run the original #21 plan with `--resume` pointing to the retained source checkpoint. Pass the resulting candidate to `run-journey.py --published-scenario wall-reflection` for independent review. To compare developer versions, use the same checkpoint, ticket, model, tool image and harness in both runs. Keep timed inference runs sequential.

Generate the independent ledger-export ticket with `python export-holdout.py --prepare <new-input-directory>`. Run the developer on those inputs, supplying `--memory <previous-output>/employee-memory.sqlite` to carry the first ticket's observations into a fresh host. Repeat with an empty memory store for the control. The holdout uses a different public command, engine entry point and runner. Score its original archive and both publications with `python export-holdout.py --assess <archive>` in the same offline Linux runner. Keep the grading script outside the developer container. The grade includes a fresh marker and a forced failure in the legacy CSV handler.
