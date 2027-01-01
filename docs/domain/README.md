# Domain model

Status: accepted in planning, 2026-12-11. Decisions: ADR 0004, 0005, 0009, 0014.

## Glossary

| Term | Meaning |
| --- | --- |
| Building | The single building or community of this installation. |
| Apartment | A unit with number, floor, area, parking spaces, storage and custom ratio. Attribute values have effective dates. |
| Block | A part of the building with its own apartments. Every building has at least one; with only one, it is never shown (R-0028). |
| Person | Someone known to the system (owner, resident, contractor, company); name required, contact optional. |
| Bank identifier | A card number, account number, IBAN or name alias a person uses in bank transactions; used to suggest who a transaction belongs to. |
| Tenure | One ownership or residency of one apartment for a date range. Debts and credit belong to tenures. |
| Ownership tenure | A tenure with one or more co-owners and share percentages. |
| Residency tenure | A tenure for the occupants, with an optional known contact person. |
| Headcount | Number of residents of an apartment for a date range. |
| Vacancy | A day on which an apartment has no active residency, or an explicit vacancy period. |
| Fund | Owner, Resident operating, Reserve, Shortfall coverage reserve. Every journal line has one; entries balance per fund. |
| Obligation | A debt of one tenure: amount, due date, what was paid, written off and moved to another tenure. One more than two years overdue can be deactivated: it stays in the ledger but is not counted as owed (R-0011 FR-10). |
| Charge batch | A set of charge lines for a period that, when issued, creates obligations and one journal entry. |
| Split method | Equal, area, residents, custom ratio, fixed per apartment, manual list. |
| Collection buffer | Optional 0–10% extra on a charge line, credited to the shortfall coverage reserve. |
| Claim | A payer's statement that they paid; reviewed by the manager. |
| Payment | Money received from a tenure, recorded by the manager or approved from a claim, allocated to obligations; remainder is credit. |
| Credit | Money held for a tenure in an advances account. It pays debts of the tenure, is paid back, or moves to another tenure of the same people. |
| Decision | A recorded building-meeting or manager decision with attachments. |
| Rule version | A dated version of a building rule enacted by a decision. |
| Reserve | What the bank keeps from the opening of the account; it belongs to the account's holder (R-0029). |
| Personal balance | The holder's own withdrawable money in the building's account, kept beside the ledger. Below zero it is a shortage: building money was used. |
| Building's money | Bank balance less reserve less personal balance; it should equal the ledger balance of the account. |
| Project | A large work with its own totals, for the building or one block; a label on records (R-0031, after release 1.0). |
| Management term | The period one manager is active. |
| Handover | The accepted snapshot that ends one term and starts the next. |
| Go-live date | The start day of the books: from this day the system is the book of record. Earlier history is imported, before or after the start (R-0015, R-0032). |
| Initial period | The first period, from the start day to the end of that fiscal year; imported months extend it to the past (R-0032). |
| Opening balance | The money, debts, credits and payables of each fund on the start day. |
| History draft | Past data being entered. It becomes effective when the manager finishes it; until then no balance changes (R-0015). |
| Fiscal year | Default 1 Farvardin to last day of Esfand; can be closed. Months, seasons and gap-filler periods are reporting boundaries only. |

## Feature areas

| Area | Records | Invariants |
| --- | --- | --- |
| Building | `Building` (single row), `Block`, `Apartment`, `ApartmentAttributeValue` | One building; at least one block; apartment numbers unique per block; area > 0. |
| People | `BuildingParty`, `ServiceCategory`, `PartyContact`, `PaymentDetail` (R-0027), `Person`, `PartyBankIdentifier` (card, account, IBAN or name alias; R-0020), `OwnershipTenure`, `CoOwner`, `ResidencyTenure`, `Headcount`, `VacancyPeriod` | No overlapping tenures of one kind per apartment; co-owner shares total 100%; no overlapping headcounts; one default payment detail per provider and per management term; a bank identifier belongs to one record. |
| Access | `UserAccount` (Identity), `RoleAssignment`, `ManagementTerm`, `InvitationCode`, `ResetCode` | Exactly one open management term; privileged roles require TOTP. |
| Rules | `Decision`, `DecisionFile`, `Rule`, `RuleVersion` | Versions of a rule do not overlap: each ends at its own decided end or the day before the next one, whichever comes first; versions used by issued charges are immutable, and so are their decisions except for added files. |
| Ledger | `Account`, `Fund`, `FiscalYear`, `JournalEntry`, `JournalLine`, `EntryNumberCounter` | Per-fund balance; immutable after posting; gap-free numbers per year; no posting into closed years; fiscal years without overlap or hole. |
| Charges | `CostCategory`, `ChargeBatch`, `ChargeLine`, `ChargeLineApartment`, `ChargeLineShare`, `Obligation`, `RecurringCharge`, `ChargeEstimate` (after release 1.0) | A used category keeps its payer, fund and accounts; shares add up to the line total; batch issue and reversal are atomic; an issued line keeps its settings and what its shares were worked out from. |
| Payments | `PaymentClaim`, `ClaimReview`, `Payment`, `PaymentAllocation`, `CreditApplication`, `CreditTransfer`, `Refund`, `WriteOff`, `WriteOffPart`, `DebtStatusChange`, `DebtMove`, `DebtMovePart` | Allocations ≤ payment; paid, written off and moved ≤ obligation amount; an offer is answered or withdrawn once; credit of a tenure never below zero in any fund; one review outcome per claim. |
| Treasury | `Bank`, `MoneyAccount` (bank, cash box), `MoneyAccountNumber`, `Expense`, `OtherIncome`, `Transfer`, `ManagerReimbursement`, `PaidTo` | One active bank account; a replaced one is empty; every record has one journal entry; a reimbursement is not above what is owed; a deposit or move between funds takes no more than the fund has there; payable to manager cleared or carried over at handover. |
| Bank import | `BankTransaction`, `BankStatementImport`; `BankMovement` and `BankChain` (no tables) | An account has each movement once, by minute, direction, amount and balance after; the balances decide the order within a day, and where they do not follow there is a gap. |
| Handover | `Handover`, `HandoverSnapshot` | No pending claims (unless forced); immutable after acceptance. |
| Files | `StoredFile`; owners: `TicketAttachment`, `DecisionFile`, link columns on feedback and subscription claim, link columns on payment and claim, `ExpenseFile`, `OtherIncomeFile` | One owner per file; access through the owner record only; an owned file is never deleted. |
| Import | `ImportBatch`, `ImportSheet`, `ImportRow`, `ImportIssue` | Dated before the go-live date; nothing effective until the manager finishes; finishing is one transaction and changes no balance from the start day on. |
| Audit and system | `AuditEvent`, `JobLease`, `JobRun`, `IdempotencyRecord`, `DataExport`, `BackupVerification` | Audit is append-only with a hash chain. |

## Entity relationships

```mermaid
erDiagram
  APARTMENT ||--o{ OWNERSHIP_TENURE : "owned via"
  OWNERSHIP_TENURE ||--|{ CO_OWNER : has
  PERSON ||--o{ CO_OWNER : is
  APARTMENT ||--o{ RESIDENCY_TENURE : "occupied via"
  PERSON |o--o{ RESIDENCY_TENURE : "known contact"
  APARTMENT ||--o{ HEADCOUNT : "counted by"
  APARTMENT ||--o{ VACANCY_PERIOD : has
  PERSON |o--o| USER_ACCOUNT : "logs in as"
  USER_ACCOUNT ||--o{ ROLE_ASSIGNMENT : holds
  USER_ACCOUNT ||--o{ MANAGEMENT_TERM : serves
  MANAGEMENT_TERM ||--o| HANDOVER : "ends with"
  HANDOVER ||--|| HANDOVER_SNAPSHOT : freezes
  DECISION ||--o{ RULE_VERSION : enacts
  RULE ||--|{ RULE_VERSION : versions
```

```mermaid
erDiagram
  FISCAL_YEAR ||--o{ JOURNAL_ENTRY : contains
  JOURNAL_ENTRY ||--|{ JOURNAL_LINE : "balanced per fund"
  ACCOUNT ||--o{ JOURNAL_LINE : posts
  FUND ||--o{ JOURNAL_LINE : tags
  TENURE |o--o{ JOURNAL_LINE : "sub-ledger"
  JOURNAL_ENTRY |o--o| JOURNAL_ENTRY : reverses
  CHARGE_BATCH ||--|{ CHARGE_LINE : has
  CHARGE_LINE }o--|| COST_CATEGORY : for
  CHARGE_LINE }o--o| RULE_VERSION : follows
  CHARGE_LINE }o--o| EXPENSE : recovers
  CHARGE_LINE ||--|{ OBLIGATION : "allocates to"
  OBLIGATION }o--|| TENURE : "owed by"
  PAYMENT_CLAIM ||--o{ CLAIM_REVIEW : "reviewed by"
  PAYMENT_CLAIM |o--o| PAYMENT : "approved into"
  PAYMENT ||--o{ PAYMENT_ALLOCATION : splits
  PAYMENT_ALLOCATION }o--|| OBLIGATION : settles
  PAYMENT }o--|| MONEY_ACCOUNT : into
  EXPENSE }o--|| MONEY_ACCOUNT : "paid from"
  BANK_TRANSACTION |o--o| PAYMENT : matched
  BANK_TRANSACTION |o--o| EXPENSE : matched
```

`TENURE` is either an ownership or a residency tenure; the database stores both in one `People.Tenure` table with a `Kind` column (see [database](../database/README.md)).

## Fixed chart of accounts (seeded with each building)

Codes are stable; names are seeded in Persian and English from `src/BuildingHub.Domain/Ledger/ChartOfAccounts.csv` and `Funds.csv`, which hold the same rows as these tables. The groups are the account types; the building's manager may add accounts under any group but the fund balances, which belong to the four funds (R-0007 FR-1).

| Code | Account | Persian name | Type | Posted by the system |
| --- | --- | --- | --- | --- |
| 1100 | Bank account | حساب بانکی | Asset | yes |
| 1110 | Cash box | صندوق نقدی | Asset | yes |
| 1200 | Receivables from residents (sub-ledger by tenure) | بدهی ساکنان | Asset | yes |
| 1210 | Receivables from owners (sub-ledger by tenure) | بدهی مالکان | Asset | yes |
| 2100 | Advances from residents (credit, by tenure) | پیش‌پرداخت ساکنان | Liability | yes |
| 2110 | Advances from owners (credit, by tenure) | پیش‌پرداخت مالکان | Liability | yes |
| 2200 | Payable to manager (by term) | طلب مدیر | Liability | yes |
| 2900 | Other payables | پرداختنی‌های دیگر | Liability |  |
| 3100 | Owner fund balance | ماندهٔ صندوق مالکان | Fund balance | yes |
| 3200 | Resident operating fund balance | ماندهٔ صندوق جاری ساکنان | Fund balance | yes |
| 3300 | Reserve fund balance | ماندهٔ صندوق ذخیره | Fund balance | yes |
| 3400 | Shortfall coverage reserve balance | ماندهٔ ذخیرهٔ پوشش کسری | Fund balance | yes |
| 3900 | Opening balances (import) | ماندهٔ آغازین (ورود اطلاعات) | Fund balance | yes |
| 4100 | Fixed monthly charges | شارژ ماهانهٔ ثابت | Income | yes |
| 4210 | Water recovery | سهم آب | Income | yes |
| 4220 | Gas recovery | سهم گاز | Income | yes |
| 4230 | Electricity recovery | سهم برق | Income | yes |
| 4290 | Other shared-cost recovery | سهم هزینه‌های مشترک دیگر | Income | yes |
| 4300 | Owner contributions for major works | سهم مالکان در کارهای اساسی | Income | yes |
| 4400 | Reserve contributions | واریز به صندوق ذخیره | Income | yes |
| 4500 | Collection buffer contributions | افزودهٔ پوشش کسری | Income | yes |
| 4600 | Other income | درآمدهای دیگر | Income |  |
| 4900 | Rounding differences | تفاوت گرد کردن | Income | yes |
| 5100 | Water | آب | Operational expense |  |
| 5110 | Gas | گاز | Operational expense |  |
| 5120 | Electricity | برق | Operational expense |  |
| 5200 | Cleaning | نظافت | Operational expense |  |
| 5300 | Elevator maintenance | نگه‌داری آسانسور | Operational expense |  |
| 5400 | Minor repairs | تعمیرهای جزئی | Operational expense |  |
| 5500 | Caretaker and staff | سرایدار و کارکنان | Operational expense |  |
| 5600 | Bank fees | کارمزد بانکی | Operational expense | yes |
| 5900 | Other operational | هزینه‌های جاری دیگر | Operational expense |  |
| 6100 | Building improvements | بهسازی ساختمان | Capital expense |  |
| 6200 | Major repairs | تعمیرهای اساسی | Capital expense |  |
| 6300 | Equipment | تجهیزات | Capital expense |  |
| 6900 | Write-offs of uncollectable debts | بدهی‌های بخشیده | Exceptional expense | yes |

Accounts posted by the system can be renamed but not deactivated (R-0007 FR-1).

| Fund | Persian name |
| --- | --- |
| Owner | صندوق مالکان |
| Resident operating | صندوق جاری ساکنان |
| Reserve | صندوق ذخیره |
| Shortfall coverage reserve | ذخیرهٔ پوشش کسری |

## Fiscal years

The first period starts on the go-live date, the start day of the books. The next years open by themselves, when an entry is first posted to them, one year beyond the current one at most, so a mistyped date opens nothing far ahead. A date outside these years is refused with `ledger.no_fiscal_year`, a date in a closed year with `ledger.period_closed`. Earlier periods come with the historical import (M6).

**Initial period** (R-0032, `OpeningBalances`). The first period runs from the start day to the end of that fiscal year. While the opening balances are a draft, it follows the start day and the first month of the fiscal year, and nothing can be posted (`Building.IsLive` is false, `ledger.books_not_started`). Confirming them posts one opening entry per fund on the start day: debit 1100, 1110 and 1200/1210 (tenure), credit 2100/2110 (tenure), 2200 (term) and, for the rest, 3900 (debited when the fund owes more than it has). Each debt becomes an `Obligation` of kind `Opening`. The bank money of the funds equals the building's part of the bank account's opening balance; a correction keeps them equal. A correction reverses the entry of each fund it changes and posts a new one, on the start day, while the period is open; a debt keeps its record, so what was paid of it stays.

**Start day.** The building keeps the start day of the years that are not open yet (R-0007 FR-5). When it differs from the day after the last open year, the next period is the gap-filler: from that day to the eve of the first new start, shorter than a year. The change can be cancelled until then; earlier years keep their own start.

**Closing** (FR-7). Years close in order, after their last day. Each fund with income or expenses gets one entry on that day, which brings those accounts to zero and moves the difference to the fund's balance account (3100 to 3400). Reopening goes backwards from the last closed year and reverses the entries on the same day; closing again posts new ones. Both also use accounts that were deactivated since.

## Standard journal entries

| Event | Fund | Debit | Credit |
| --- | --- | --- | --- |
| Charge issued (resident cost) | Resident operating | 1200 (tenure) | 41xx/42xx |
| Resident cost of an apartment without a residency | the cost's fund | 1210 (ownership tenure) | 41xx/42xx |
| Former resident's debt moved | each debt's fund | 1200/1210 (receiving tenure) | 1200 (ended tenure) |
| Money moved between funds (with a decision) | each fund | giving fund: 3x00; receiving fund: 1100 or 1110 | giving fund: 1100 or 1110; receiving fund: 3x00 |
| Collection buffer | Shortfall reserve | 1200 (tenure) | 4500 |
| Owner contribution | Owner | 1210 (tenure) | 4300 |
| Payment settling obligations | obligation's fund and block | 1100 or 1110 | 1200/1210 (tenure) |
| Overpayment | payer's fund | 1100 or 1110 | 2100/2110 (tenure) |
| Credit applied | same fund | 2100/2110 (tenure) | 1200/1210 (tenure) |
| Credit applied to a debt of another fund | each fund | credit's fund: 2100/2110 (tenure); debt's fund: 1100 or 1110 | credit's fund: 1100 or 1110; debt's fund: 1200/1210 (tenure) |
| Credit transferred between tenures of one kind | same fund | 2100/2110 (giving tenure) | 2100/2110 (receiving tenure) |
| Credit transferred between owner and resident | each fund | giving fund: 2100/2110 (giving tenure); receiving fund: 1100 or 1110 | giving fund: 1100 or 1110; receiving fund: 2100/2110 (receiving tenure) |
| Refund | same fund | 2100/2110 (tenure) | 1100 or 1110 |
| Expense from bank or cash | expense's fund | 5xxx/6xxx | 1100 or 1110 |
| Expense paid by manager | expense's fund | 5xxx/6xxx | 2200 (term) |
| Manager reimbursed | same fund | 2200 (term) | 1100 or 1110 |
| Cash deposited to bank | same fund | 1100 | 1110 |
| Other income (R-0012 FR-3) | income's fund | 1100 or 1110 | 46xx |
| Bank account replaced | each fund | 1100 (new account) | 1100 (old account); a fund below zero the other way round |
| Write-off | each fund | debt's fund: 1100 or 1110; shortfall reserve: 6900 | debt's fund: 1200/1210 (tenure); shortfall reserve: 1100 or 1110 |
| Write-off of a debt to the shortfall reserve (collection buffer) | Shortfall reserve | 6900 | 1200/1210 (tenure) |
| Start of the books (R-0032) | each fund | 1100, 1110, 1200/1210 (tenure) | 2100/2110 (tenure), 2200 (term), 3900 for the rest |
| Fiscal-year close | each fund | income accounts / fund balance | fund balance / expense accounts |

In a write-off the shortfall coverage reserve pays the debt: its money goes to the debt's fund, which loses nothing, and the reserve is lower by the expense 6900. What the reserve is owed itself needs no money.

Lines carry the block of the record behind them, or none for the whole building; a block's balance is its labelled income less its labelled expenses, without closing entries (ADR 0023).

An expense is operational or capital by its account. A fund is short when its bank and cash money less what it owes to managers is below zero.

Money is held per fund on paper; the bank and cash box are shared. The fund report shows each fund's share of 1100 and 1110.

## Key workflows

### Charge batch

```mermaid
sequenceDiagram
  actor M as Manager
  participant UI as Web.Client
  participant API as Api
  participant AE as AllocationEngine
  participant LP as LedgerPostingService
  M->>UI: Create batch, add lines
  UI->>API: POST charges/batches/{id}/preview
  API->>AE: inputs (areas, headcounts, days, rules)
  AE-->>API: shares per tenure (sum = total)
  API-->>UI: preview with inputs per apartment
  M->>UI: Issue
  UI->>API: POST charges/batches/{id}/issue (Idempotency-Key)
  API->>LP: obligations + one balanced entry
  LP-->>API: entry number
  API-->>UI: issued
```

### Payment

One payment is one entry: a line pair for each fund and block of the debts it paid, and one for the credit, which has no block. It pays by due date over all funds, debts not yet due included; on one day an opening debt first, then charge by charge the cost lines in their order and the collection buffer last (`TenureDebt.InOrder`). The manager may split it by charge instead (R-0010 FR-4). What is left is credit, in the owner fund for an ownership and in the resident operating fund for a residency. It is recorded under the building's lock, so two at once never pay the same rial of a debt; reversing it opens the debts again, in the transaction of the reversing entry.

### Credit

The manager uses credit for open debts, pays it back or transfers it (`CreditApplication`, `Refund`, `CreditTransfer`), one entry each; it is never used by itself. Credit is one sum per tenure and fund, whichever payment it came from. It pays the debts of its fund first and then those of other funds, the oldest first each time. When it leaves its fund, its money goes along without a decision, because it is the payer's: from the bank first and then from the cash box, and no more than the fund has there. A transfer needs exactly the same known people on both sides. Every use, and every reversal that takes credit away (of a payment, a transfer or an opening credit), runs under the building's lock and is refused when it would leave the credit below zero; the uses are taken back first. Reversing a use does not check the money of the funds, like the reversals of the treasury.

### Balances left behind

The tenures to settle are worked out, not stored: ended tenures that still owe something or have credit (R-0002 FR-7). Their debts can be written off (`WriteOff`, R-0011 FR-7), the oldest first or only named ones, with a reason and one entry. The reserve's money goes from the bank first and then from the cash box, and never more than it has there. What was written off is kept apart from what was paid, so the "collected" of a block does not count it. A charge is reversed only after its write-offs were taken back.

A debt more than two years overdue, counted in Solar Hijri years, can be deactivated and made effective again (`DebtStatusChange`, R-0011 FR-10), a charge with all its cost lines at once. Nothing is posted: the ledger still has the debt, but it is not counted as owed, takes no payment, credit or write-off, and its debtor does not see it. A deactivated debt alone does not keep a tenure among those to settle.

The unpaid debts of a residency that ended can move to the owner of today at once, or be offered to the resident of today (`DebtMove`, R-0011 FR-8, FR-9). An offer changes nothing until it is answered: accepted, the new resident owes the debts; denied, the owner does. No more moves than was open when it was offered, and less when some of it was settled meanwhile. What moves becomes debts of the receiver with the same funds, cost lines and due dates, which name the move; the first debts keep their history and have the moved amount apart from what was paid. One entry moves the receivables, in each fund and block, so no fund is owed more or less. A move is taken back, by a reversing entry, until something of what it moved was paid, written off or moved on. A charge is reversed only after its moves were taken back.

```mermaid
stateDiagram-v2
  [*] --> ToOwner: moved to the owner
  [*] --> Offered: new resident asked
  Offered --> Accepted: resident owes the debts
  Offered --> Denied: owner owes the debts
  Offered --> Withdrawn: manager, with reason
```

All of this runs under the building's lock, like payments, and is refused while a claim waits that could pay the debt: one for that debt, or one that names no debts.

### Claim review

```mermaid
stateDiagram-v2
  [*] --> Submitted
  Submitted --> Withdrawn: submitter withdraws
  Submitted --> Approved: approve / approve corrected (allocations, ledger entry, one transaction)
  Submitted --> Rejected: reject with reason
  Approved --> Reversed: reversing entry with reason
```

The review is one row, `ClaimReview`, which never changes; the claim keeps what the payer sent. `Reversed` is not a status: the payment's entry has a reversing entry. Approving, rejecting and withdrawing take the building's lock, so a claim ends once. An approval pays the debts the claim is meant for first and then the oldest, unless the manager splits it. A claim of the manager's own tenure may be approved by them and is marked for the auditor.

### Handover

```mermaid
stateDiagram-v2
  [*] --> Draft: outgoing manager starts / admin starts forced
  Draft --> Submitted: no pending claims (unless forced), bank balance entered, snapshot hashed
  Submitted --> Accepted: incoming manager accepts (terms switch, one transaction)
  Submitted --> Rejected: incoming manager rejects with comments
  Rejected --> Draft
  Accepted --> [*]
```

## Allocation algorithm

`AllocationEngine` (`src/BuildingHub.Domain/Charges/Allocation/`) splits one line. It gets the facts of each active apartment for the period (`ApartmentFacts`), worked out once for all lines of a batch, and only calculates. Weights are whole numbers (area and ratio in hundredths, percentages in hundredths of a percent), so nothing is lost before the split.

1. For each apartment of the line's block, or of the building, compute the weight for the line's method over the period: equal 1; area (value valid on each day); resident-days (headcount × days); custom ratio. With period-end proration only the last day of the period counts, for every value. A fixed or manual amount is split within its own apartment only: a fixed amount is reduced for vacant days, to the nearest rial, and a manual amount is charged as entered. A value that was not recorded for a day that costs something stops the line (`charges.value_missing`); a vacant apartment without a headcount counts as nobody.
2. Apply exemptions (weight 0) and vacancy treatment (full, percentage of weight, or 0) per day. If no weight is left, the line is refused (`charges.nobody_pays`).
3. Split each apartment's weight among tenures by days (day-based) or give it to the tenure at period end. A resident cost goes to the ownership tenure where no residency runs (R-0008 FR-13). Where nobody owes a day with a weight, the line is refused with the apartments and days (`charges.no_payer`).
4. Share of a tenure = total × weight / total weight, floored to whole rials; distribute the remaining rials one by one to the largest fractional remainders, ties broken by apartment number (2 before 10), then block, then the earlier tenure (deterministic).
5. Optional rounding of each tenure's share up to the unit; the total difference goes to 4900.
6. Optional buffer: separate share = round(share after rounding up × buffer%) per tenure, half a rial up, to the shortfall fund.
