# R-0011 — Payments, allocation, credit and refunds

- **Status:** agreed
- **Owner:** Project owner
- **Related:** R-0002, R-0007, R-0010, R-0012

## Problem

People pay more or less than they owe, pay in cash to the manager, and move out with money left over. The manager must track all of it without mixing owner and resident money. Source: planning interview, 2026-12-11.

## Goal

Every rial received is either settling an obligation or held as credit on a tenure, and credit is never lost.

## Functional requirements

- **FR-1:** The manager must be able to record a payment directly (without a claim), into the bank account or the cash box.
- **FR-2:** Credit must belong to a tenure and be held in an advances (liability) account per fund.
- **FR-3:** The manager must be able to apply credit to open obligations of the same tenure.
- **FR-4:** The manager must be able to refund credit from the bank or cash box.
- **FR-5:** The manager must be able to transfer credit to another tenure of the same person (for example when moving to another apartment).
- **FR-6:** The manager must be able to record a cash deposit from the cash box to the bank as a transfer.
- **FR-7:** An unpaid obligation of an ended tenure must be settleable by write-off against the shortfall coverage reserve, with a reason.
- **FR-8:** After a residency has ended, the manager must be able to move its whole unpaid debt, with a reason, to the ownership tenure or, by agreement, to the running residency of the same apartment. Only the unpaid part moves; it keeps its due dates, the original debts keep their history and are marked as moved, and the receiver sees where the debt came from: the unpaid amount, its cost lines, days and due date, but not the former resident's name or payments, nor the manager's reason. It is audited, refused while a claim on the debt is pending, and can be taken back until something is paid on it.
- **FR-9:** A move to the new resident must wait for their answer. Until then the debt stays with the former resident and is not counted as the new resident's. If they accept, it moves to them; if they deny it, it moves to the ownership tenure. The manager may withdraw the request before the answer. For a resident without an account, the manager records the answer, with a note or a signed file. Each request and answer is kept and audited.
- **FR-10:** The manager must be able to deactivate a debt whose due date is more than two years past, and make it effective again, with a reason each time. Debts stay effective until the manager deactivates them. A deactivated debt is not counted as owed or overdue, takes no payment or credit and is not moved; it stays in the ledger and its history, and reports show such debts on a line of their own. The debtor does not see it while it is deactivated. It is not a write-off (FR-7). It is audited, and refused while a claim on the debt is pending.
- **FR-11:** An opening debt (R-0032) must be paid, credited, moved and deactivated like any other debt. Its due date is the day since when it is owed, or the start day if none was entered.

## Acceptance criteria

- **AC-1 (FR-3):** Given credit of 500,000 and an open obligation of 800,000, when the manager applies credit, then the obligation has 300,000 outstanding and credit is 0.
- **AC-2 (FR-4, error):** Given credit of 500,000, when a refund of 600,000 is entered, then it is refused with `payments.refund_exceeds_credit`.
- **AC-3 (FR-6):** Given 3,000,000 in the cash box, when 3,000,000 is deposited, then the cash box is 0 and the bank is 3,000,000 higher; fund balances are unchanged.
- **AC-4 (FR-8):** Given a resident who left owing 2,000,000 IRR of a 3,000,000 debt, when the manager moves the debt to the owner, then the owner owes 2,000,000 marked with its origin, the former resident owes 0, and the fund's receivables are unchanged in total.
- **AC-5 (FR-8, error):** Given a running residency, when the manager moves its debt, then it is refused with `payments.residency_not_ended`.
- **AC-6 (FR-9):** Given a former resident's debt of 2,000,000 IRR offered to the new resident, when the new resident denies it, then the owner owes it and the new resident owes nothing; had they accepted, they would owe it.
- **AC-7 (FR-10):** Given a debt due 1402/01/10, when the manager deactivates it on 1404/02/01, then it is no longer in the amount owed and the trial balance is unchanged; when it is made effective again, it is owed again.
- **AC-8 (FR-10, error):** Given a debt that is one year overdue, when the manager deactivates it, then it is refused with `payments.debt_too_recent`.

## Non-functional requirements

- No change from R-0019.

## Constraints

- Credit cannot move between owner and resident roles without a reversing entry and reason.

## Assumptions

- None.

## Out of scope

- Interest on credit.

## Open questions

- None.

## Revision history

| Date | Change | Reason | Agreed by |
| --- | --- | --- | --- |
| 2026-12-11 | Created | Planning interview | Project owner |
| 2026-12-11 | Status agreed | Implementation plan accepted | Project owner |
| 2026-12-22 | FR-8, AC-4, AC-5: moving a former resident's debt | Owner's decisions on the steps of M3 | Project owner, 2026-12-22 |
| 2026-12-22 | FR-8, FR-9, AC-6: a move to the new resident needs their agreement, and a denied debt goes to the owner; FR-10, AC-7, AC-8: debts over two years old can be deactivated and made effective again | Owner's review of the steps of M3 | Project owner, 2026-12-22 |
| 2026-12-24 | FR-11: opening debts | R-0032 | Project owner, 2026-12-24 |
| 2026-12-27 | FR-8: what the receiver of a moved debt sees; FR-10: the debtor does not see a deactivated debt | Review of the M4 prototypes (`prototypes/m4/index.html`, questions 5 and 8) | Project owner, 2026-12-27 |
| 2026-12-27 | FR-1: cash goes to the cash box and everything else to the bank unless the manager changes it; the entry has the day of payment, and if that year is closed the manager chooses a later day while the payment keeps its real one; a day in the future or before the start of the books is refused; no code is needed | Questions 7, 8 and 11 of the steps of M4, built in step 4.1 | Project owner, 2026-12-27 (merge of PR #54) |
| 2026-12-27 | Choices of step 4.1 for the owner's review: a payment takes one receipt file; a later entry date is refused while the year of the payment is open; a payment is also taken from a tenure without debts, and is then all credit; the list of debts shows only tenures that owe something or have credit | Implementation | Owner's review of the pull request |
| 2026-12-27 | FR-3: credit of one fund may pay a debt of another, those of its own fund first, and its money goes along if it is there; it is not used by itself, but the manager can use the credit of everyone with one action. FR-5: also between owner and resident, with a reason, as an entry of its own, when both tenures have the same people. FR-4: a refund keeps date, amount, bank or cash box, a note and an optional file. A payment is reversed only after the uses of its credit were taken back. No code is needed | Questions 3, 4, 6, 11, 12 and 14 of the steps of M4, built in step 4.3 | Project owner, 2026-12-27 (merge of PR #54) |
| 2026-12-27 | Choices of step 4.3 for the owner's review: (1) credit is one sum per tenure and fund, so a payment can be reversed while enough credit from others is left; (2) when the credit's fund has less money than a debt of another fund needs, only that much is used, and naming a larger amount is refused; (3) the money goes from the bank first and then from the cash box; (4) using and transferring credit have the day they are recorded, a refund has its own; (5) a refund or transfer takes from one fund, which the manager names only when the tenure has credit in several; (6) every transfer needs a reason, not only those between owner and resident; (7) "the same people" are the co-owners, whatever their shares, or the contact of a residency, and a residency without a known contact can neither give nor receive; (8) the file of a refund is not shown to the payer; (9) payers see in their debts and credit what was used, but no list of the uses yet | Implementation | Owner's review of the pull request |
| 2026-12-28 | FR-7: the reserve pays the debt, so the debt's fund loses nothing and the reserve is lower by it; no more than the reserve has, so part of a debt may be written off; a reason is enough, without a decision. FR-7, FR-10: no code is needed, and a waiting claim of the tenure stops both unless it names other debts | Questions 1, 11 and 12 of the steps of M4, built in step 4.4 | Project owner, 2026-12-27 (merge of PR #54) |
| 2026-12-28 | Choices of step 4.4 for the owner's review: (1) a write-off names an amount and takes the oldest debts first, or only the debts the manager names; (2) the money goes from the bank first and then from the cash box; a debt to the reserve itself (a collection buffer) needs no money; (3) debts of an ended ownership are written off like those of a residency; (4) the two years are counted in Solar Hijri years, and the day after them is the first on which a debt can be deactivated; (5) a charge is deactivated as a whole, with all its cost lines; (6) a charge with debts written off is reversed only after the write-offs, but a deactivated debt does not stop it; (7) reversing a write-off does not check whether the funds still have the money, like other reversals; (8) the payer sees how much was written off, but not the reason | Implementation | Owner's review of the pull request |
| 2026-12-28 | FR-8, FR-9: no code is needed, and a waiting claim of the tenure stops a move, an offer and its answer unless it names other debts; neither the owner nor the new resident sees the manager's reason | Questions 11 and 12 of the steps of M4 and question 7 of the prototypes, built in step 4.5 | Project owner, 2026-12-27 (merges of PR #54 and PR #55) |
| 2026-12-28 | Choices of step 4.5 for the owner's review: (1) the receivers are the owner and the resident of today, also when the apartment was sold since; without one the move is refused; (2) everything open moves, not single debts, and deactivated debts stay; (3) no more moves than was offered, and less when some of it was paid meanwhile; (4) a moved debt is a debt of its own beside the receiver's share of the same charge, so it is paid and claimed separately; (5) a move has the day it is recorded; (6) an offer to someone who moved out meanwhile is withdrawn by the manager, or denied; (7) withdrawing an offer needs a reason; (8) a denial is kept also when the apartment has no owner now, and the debt then stays with who left; (9) a move is not taken back while a claim of the receiver waits that could pay it, nor after something of it was written off or moved on; (10) a debt that moved twice shows the days of who owed it first; (11) only debts of a residency move, not those of an ended ownership | Implementation | Owner's review of the pull request |
| 2026-12-28 | Choices of step 4.6 for the owner's review: (1) the debts list is filtered by who owes or has credit, overdue, credit, former and deactivated debts, without "everyone"; (2) using credit, refunds, transfers, write-offs and moves each have a small page of their own, which the journal links to; (3) every "take back" asks for a day and a reason; (4) a refund is taken back too, with the warning that this is only for money that was not paid back; (5) the write-off dialog asks for an amount and takes the oldest debts first, without a choice of debts, which the API still allows; (6) the page of a payer leads to all of it, and "To settle" is a list only; (7) a debt moved here is marked "(moved here)" beside the payer's own share of the same charge | Implementation | Owner's review of the pull request |
| 2026-12-28 | Choices of step 4.7 for the owner's review: (1) what waits for the manager is told once for each apartment, not for each debt, since a claim need not name debts; (2) accepting and denying an offered debt both ask for confirmation, as neither can be taken back by the resident, and the confirmation of accepting says how much is overdue already; (3) an accepted debt is marked "(moved here)" with the day it came and the day the former resident left | Implementation | Owner's review of the pull request |
