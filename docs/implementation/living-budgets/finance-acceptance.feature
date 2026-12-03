Feature: Living budgets for CEO and CFO oversight
  Proposed acceptance contract. Bind these examples to real C-Sweet entry points by delivery gate.

  @BOOT
  Scenario Outline: BOOT <case> - Decide whether a new business may incur cost
    Given a new business with an enforced USD 0 budget and <route>
    When the user requests <action>
    Then the result is <outcome> and additional paid supplier sends equal <sends>

    Examples:
      | case | route | action | outcome | sends |
      | BOOT-01 | verified local | generate text | local usage recorded | 0 |
      | BOOT-02 | local address backed by paid proxy | generate text | waiting for funds or classification | 0 |
      | BOOT-03 | paid customer API key | generate text | waiting for budget | 0 |
      | BOOT-04 | included seat with enforced no overage | generate text | included usage recorded | 0 |
      | BOOT-05 | seat with automatic paid overflow | generate text | waiting for budget | 0 |
      | BOOT-06 | unknown billing mode | run setup probe | review pricing | 0 |
      | BOOT-07 | documented free capability endpoint | verify connection | connection verified | 0 |
      | BOOT-08 | paid-only model | open native CFO guidance | native wizard displayed | 0 |
      | BOOT-09 | no provider | approve first native proposal | approved revision persisted | 0 |
      | BOOT-10 | existing prepaid credits with no governed allocation | consume credits | waiting for allocation | 0 |
      | BOOT-11 | customer key on a self-hosted Office | make paid embedding call | waiting for budget | 0 |

  @ROLE
  Scenario Outline: ROLE <case> - Route the first request to a decision maker
    Given <staffing> and an unfunded paid request
    When the authorized owner or agent performs <event>
    Then <effect> with <count> new staffing recommendations

    Examples:
      | case | staffing | event | effect | count |
      | ROLE-01 | no CFO | first denial | one CFO suggestion linked to original task | 1 |
      | ROLE-02 | one open CFO suggestion | second task needs spend | same suggestion lists both waits | 0 |
      | ROLE-03 | active eligible human CFO | first denial | advisory task assigned to CFO | 0 |
      | ROLE-04 | active eligible agent CFO | first denial | advisory callback delivered to active installation | 0 |
      | ROLE-05 | report-only agent | attempt to approve budget | approval denied | 0 |
      | ROLE-06 | free CFO package with paid-only inference | request guidance at zero | native form available and no paid call | 0 |
      | ROLE-07 | marketplace offline | select manual setup | CEO can submit native review | 0 |
      | ROLE-08 | accepted CFO hire | replay confirmation | one CFO assignment and one advisory request in total | 0 |
      | ROLE-09 | CEO declined recommendation | same denied event redelivered | waiting task retained without a new suggestion | 0 |
      | ROLE-10 | dismissed CFO | submit pending decision under old grant | stale authority rejected and owner informed | 0 |

  @REV
  Scenario Outline: REV <case> - Apply an exact budget amendment
    Given a current approved plan and <condition>
    When a user submits <change>
    Then <result>

    Examples:
      | case | condition | change | result |
      | REV-01 | current revision 4 | CEO approves reviewed revision 4 | one revision 5 becomes active |
      | REV-02 | current revision 5 | approve draft based on revision 4 | show new comparison and require fresh approval |
      | REV-03 | pending change | request changes | old authority remains active |
      | REV-04 | pending change | decline | old authority remains active and decision recorded |
      | REV-05 | pending change | withdraw | no active change |
      | REV-06 | expired proposal | approve | decision rejected |
      | REV-07 | future effective date | approve | scheduled revision activates once at boundary |
      | REV-08 | approved revision | duplicate same approval | same result and one outbox effect |
      | REV-09 | same idempotency key | send different amounts | conflict without mutation |
      | REV-10 | CFO without delegation | raise business total | authority denied |
      | REV-11 | CEO-backed transfer delegation covers 5 USD | transfer 3 USD within allowed lines | single balanced transfer recorded |
      | REV-12 | delegation period limit 5 USD and 3 used | transfer another 3 USD | aggregate limit prevents approval |
      | REV-13 | delegation revoked after review | apply transfer | authority denied |
      | REV-14 | limit below open liabilities | reduce now | offer new-spend freeze and preserve liability |
      | REV-15 | one-use exception already consumed | authorize second operation | second request denied |
      | REV-16 | no new month allowance | expired one-time approval | future operations wait |
      | REV-17 | manual freeze existing | approve larger amount | freeze remains in force |

  @FUNDS
  Scenario Outline: FUNDS <case> - Count one economic obligation in every applicable cap
    Given the business and project have <balances>
    When <event>
    Then <expected>

    Examples:
      | case | balances | event | expected |
      | FUNDS-01 | 10 available in both | two Offices request 7 concurrently | exactly one authorization and 3 available |
      | FUNDS-02 | 10 business and 5 project available | request 6 | no scope charged and no dispatch |
      | FUNDS-03 | 20 total with 8 earmarked | other project requests 13 | denied with 12 available outside earmark |
      | FUNDS-04 | 20 total with 8 earmarked | Launch reserves 2 and settles 1.20 | 18.80 business and 6.80 Launch available |
      | FUNDS-05 | 2 held on one attempt | cumulative live cost reaches 1.40 | 2 outstanding exposure |
      | FUNDS-06 | 2 held on one attempt | cumulative live cost reaches 2.40 | 2.40 exposure and an overrun review |
      | FUNDS-07 | 3 hold with 1 posted partial | final cumulative receipt is 2.50 | 2.50 total posted and zero remaining hold |
      | FUNDS-08 | 5 ceiling fully required | reserve exactly 5 | one accepted hold and zero remaining |
      | FUNDS-09 | 5 ceiling fully held | replay original reservation | same hold and zero available |
      | FUNDS-10 | 0.01 available | bound exceeds 0.01 by one accounting unit | denied |
      | FUNDS-11 | 1 business headroom and 1 employee headroom | request 2 | both controls reject one operation without a partial mutation |
      | FUNDS-12 | 8 Launch cap with 6 posted and 1 held | move 2 in from unallocated funds | 10 Launch cap and 3 Launch headroom |
      | FUNDS-13 | donor has 1 free | try to transfer 2 | both allocations unchanged |
      | FUNDS-14 | business and independent project currencies differ | admit without approved conversion | denied with currency reason |

  @SEND
  Scenario Outline: SEND <case> - Control every paid transport and replay
    Given a counted supplier stub and <setup>
    When <event>
    Then <expected>

    Examples:
      | case | setup | event | expected |
      | SEND-01 | queue only | cancel before first enumeration | zero paid sends and released unsent hold |
      | SEND-02 | valid grant when queued | revoke before send | zero sends |
      | SEND-03 | provider configuration changes | dispatch original quote | stale quote rejected |
      | SEND-04 | confirmed no send | retry with valid authority | one paid send for the admitted attempt |
      | SEND-05 | provider processed first attempt and response lost | recover with provider idempotency | same supplier operation and one charge |
      | SEND-06 | provider outcome unknown without supplier idempotency | restart Office | no resend and named review owner |
      | SEND-07 | provider reports billed failure | close failed task | charge retained |
      | SEND-08 | a paid format repair is needed | no remaining funds | no second paid send and typed wait |
      | SEND-09 | local fallback would use paid gateway | attempt fallback at zero | no paid send |
      | SEND-10 | parent inference already funded | request paid browser action | separate obligation and bound required |
      | SEND-11 | background memory or embedding request | paid account at zero | no supplier send |
      | SEND-12 | unattributed setup or benchmark job | use paid shared key | unfunded sponsor/request blocked |
      | SEND-13 | old Office missing monetary protocol | dispatch after cutover | paid call denied |
      | SEND-14 | role reports progress repeatedly | no new paid attempt | no additional reservation |

  @BOOK
  Scenario Outline: BOOK <case> - Post, price and correct receipts
    Given <evidence>
    When <delivery>
    Then <expected>

    Examples:
      | case | evidence | delivery | expected |
      | BOOK-01 | 100 input including 40 cached | price both classes | 60 uncached and 40 cached priced once |
      | BOOK-02 | separate output and reasoning counts with overlap | apply provider tariff | price according to recorded meter semantics once |
      | BOOK-03 | two models in one run | distinct rated components | component totals equal exact run total |
      | BOOK-04 | session cumulative counts 100 then 160 | resume | second run contributes 60 |
      | BOOK-05 | source sequence 4 then 3 | late lower observation | known exposure preserved |
      | BOOK-06 | same receipt key and digest | redeliver twice | one charge |
      | BOOK-07 | same key with changed payload | redeliver | conflict and audit review |
      | BOOK-08 | last known charge 4.00 | approve supplier correction to 4.20 | one 0.20 adjustment and original retained |
      | BOOK-09 | stale expected amount | approve competing correction | conflict |
      | BOOK-10 | rate version changed this week | rebuild old month | original rate version applied |
      | BOOK-11 | missing final price | finish run | unknown visible and governed obligation retained |
      | BOOK-12 | priced partial evidence only | publish summary | lower bound labeled |
      | BOOK-13 | accrued 0.0001 USD per call | 100 verified receipts | 0.01 USD posted in aggregate |
      | BOOK-14 | explicit zero price | complete included run | record known zero and tokens |
      | BOOK-15 | late final receipt after archived employee | ingest receipt | attribute to historical identity |
      | BOOK-16 | late final receipt exceeds hold | post actual | negative headroom visible and further paid starts blocked |

  @TIME
  Scenario Outline: TIME <case> - Keep the budget current through time and interruption
    Given <state>
    When the clock or delivery changes by <event>
    Then <expected>

    Examples:
      | case | state | event | expected |
      | TIME-01 | soft threshold 80 of 100 | move from 79 to 80 | one warning and work remains eligible |
      | TIME-02 | warning already open | duplicate and reordered wakes | same incident |
      | TIME-03 | advisory project limit and hard company limit | reach child threshold only | child warning and parent enforcement retained |
      | TIME-04 | hard limit reached | new paid work requested | new start denied and scoped incident visible |
      | TIME-05 | project A stopped | same employee assigned funded project B | B stays eligible |
      | TIME-06 | cancellation sent | delay provider acknowledgement | stop pending and hold retained |
      | TIME-07 | budget raised but another cap binds | resume | waiting task identifies remaining cap |
      | TIME-08 | manual pause exists | new funding approved | manual pause remains |
      | TIME-09 | halted task with valid owner | fresh hosts replay decision twice | one eligible continuation with current worker lease |
      | TIME-10 | halted task reassigned or cancelled | old continuation arrives | no obsolete execution |
      | TIME-11 | scheduled revision and missed outbox notification | restart | due revision applied once |
      | TIME-12 | outstanding December obligation | midnight then late January receipt | original period referenced and cross-period exposure relieved once |
      | TIME-13 | business uses Los Angeles time | UTC changes month before local midnight | prior local month remains active |
      | TIME-14 | DST transition and two workers | same effective instant | one activation |
      | TIME-15 | positive nonrecurring plan | new period | new paid authority zero |
      | TIME-16 | explicitly recurring plan | period changes | approved recurrence only and no unapproved carryover |
      | TIME-17 | aged incident discharged by correction | rebuild projections | actual balance and incident agree |

  @CONN
  Scenario Outline: CONN <case> - Grant and reconcile external accounts
    Given <provider state>
    When <action>
    Then <expected>

    Examples:
      | case | provider state | action | expected |
      | CONN-01 | enterprise plugin installed only | list business account details | no bank data returned |
      | CONN-02 | two clients with equal provider account IDs | import for client A | no client B reads or writes |
      | CONN-03 | two connections in one business | equal source account IDs | connection-qualified identities remain distinct |
      | CONN-04 | limited account grant | provider returns extra accounts | only granted accounts exposed |
      | CONN-05 | grant revoked | sync or execute | access denied and last authorized snapshot dated |
      | CONN-06 | partial bank sync | one account times out | show freshness per account |
      | CONN-07 | pending bank transaction becomes posted | overlapping import window | one linked economic event |
      | CONN-08 | existing access removed | reconnect | consent ceiling and account choice reviewed |
      | CONN-09 | bank account read only | request money movement | zero provider writes |
      | CONN-10 | approved budget only | create Ramp card or pay vendor | separate exact-action approval required |
      | CONN-11 | valid action approval | payee or amount changes | new approval required |
      | CONN-12 | same paid seat registered twice | link accounts | one monthly fee and preserved usage |
      | CONN-13 | personal seat | viewer from another audience edits | access denied |
      | CONN-14 | annual fee of 120 USD | view month | 10 USD equivalent separate from marginal usage |
      | CONN-15 | track one USD and one EUR seat | summarize monthly fees | separate currency totals |
      | CONN-16 | tracked seat | end tracking | provider cancellation never invoked |
      | CONN-17 | provider quota exhausted with known reset | reset arrives while budget exhausted | paid work still waits |
      | CONN-18 | provider quota endpoint unavailable | refresh | show unavailable or dated prior reading |

  @MATCH
  Scenario Outline: MATCH <case> - Reconcile provider bills, cash and reporting
    Given <input>
    When <operation>
    Then <result>

    Examples:
      | case | input | operation | result |
      | MATCH-01 | USD invoice line with exact event ID | match | one event identified |
      | MATCH-02 | two candidates for a provider line | import | ambiguous review without automatic adjustment |
      | MATCH-03 | unknown supplier request ID | import | unmatched line retained |
      | MATCH-04 | nonmatching currency | compare | original currency retained and conversion required |
      | MATCH-05 | provider credit and fee | import invoice twice | one credit and one fee |
      | MATCH-06 | identical invoice identity changed contents | import | conflict |
      | MATCH-07 | OpenAI project and Anthropic workspace | import bounded daily costs | account and day scoped snapshots |
      | MATCH-08 | daily supplier total revised from 6 to 7 | import twice | comparison increases by 1 once |
      | MATCH-09 | 100 sale and 3 fee with 97 bank deposit | reconcile Stripe payout | one sale one fee one settlement |
      | MATCH-10 | 4.20 provider charge card payment and bank debit | match evidence | one expense of 4.20 |
      | MATCH-11 | credit purchase and later usage | income and expense summary | prepayment and consumption retained separately |
      | MATCH-12 | supplier statement includes outside work | view variance | outside spend explicitly unallocated |
      | MATCH-13 | unavailable receipt | retry saved accounting | zero additional provider calls |
      | MATCH-14 | old projection repair fingerprint | repair | stale repair rejected |
      | MATCH-15 | mixed-kind finance events in EUR and USD | sum by biller and kind | two currency totals with signed values |

  @VIEW
  Scenario Outline: VIEW <case> - Present actionable and authorized information
    Given <context>
    When <action>
    Then <outcome>

    Examples:
      | case | context | action | outcome |
      | VIEW-01 | CEO opens current month | drill to a charge | task attempt model biller and rate traceable |
      | VIEW-02 | CFO opens closed month | view adjusted report | as-of versions and source evidence visible |
      | VIEW-03 | agent with task access only | read company finance summary | company report denied |
      | VIEW-04 | ordinary agent | report another worker's cost | rejected |
      | VIEW-05 | user with limited business grants | export | only authorized business and columns |
      | VIEW-06 | CEO on phone using keyboard | approve from task detail | exact scope period amount and focus preserved |
      | VIEW-07 | owner using screen reader | receive duplicated incident wake | one meaningful announcement |
      | VIEW-08 | concurrent approval from another device | approve stale card | show refreshed comparison |
      | VIEW-09 | subscription confidence missing | inspect totals | unknown and zero distinguished |
      | VIEW-10 | import-only external purchase | read coverage | monitored-only label |
      | VIEW-11 | need CFO but hire declined | open Overview or Communications | same accessible native decision and current work status |
      | VIEW-12 | sponsored starter allowance exhausted | connect customer model at zero | customer spending still waits for CEO |
      | VIEW-13 | existing active local business on upgrade | continue verified zero-cost work | no paid authorization required |
      | VIEW-14 | legacy hold missing scope lineage | rebuild twice | one conservative hold and review owner |
      | VIEW-15 | recover backup after external send | replay receipt then outbox | one posted charge and one continuation at most |
