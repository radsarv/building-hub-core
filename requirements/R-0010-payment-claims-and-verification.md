# R-0010 — Payment claims and verification

- **Status:** agreed
- **Owner:** Project owner
- **Related:** R-0011, R-0013, R-0017, ADR 0010

## Problem

Residents and owners pay by bank transfer or cash and tell the manager through messenger apps; the manager has to check each payment against bank SMS messages and remember what it was for. Mistakes and lost messages cause disputes. Source: planning interview, 2026-12-11.

## Goal

Every payment claim is reviewed once, with a recorded outcome, and an approved claim is in the ledger in the same step.

## Functional requirements

- **FR-1:** A user linked to a tenure must be able to submit a payment claim with amount, payment date, method (bank transfer, card, cash), optional reference, and either a receipt image or pasted receipt text, optionally pointing at specific obligations.
- **FR-2:** The manager must be able to record a claim on behalf of a person without an account.
- **FR-3:** The manager must be able to approve a claim, approve it with a corrected amount (reason required), or reject it (reason required).
- **FR-4:** On approval the manager must be able to split the payment across several obligations, each fully or partly; by default the oldest obligations are settled first; any remainder becomes credit on the tenure. The manager splits by charge, not by cost line; inside a charge the lines are settled in the order of the charge, its collection buffer last.
- **FR-5:** Approval, payment creation, allocation and ledger posting must happen in one transaction.
- **FR-6:** Every review action must be kept in the claim's history; claims are never deleted.
- **FR-7:** The submitter must be able to withdraw a claim while it is pending.
- **FR-8:** An approved payment must only be cancelled by a reversing entry with a reason, which reopens the settled obligations.
- **FR-9:** Pasted receipt text must be parsed with the bank templates (R-0013) to prefill amount, date and reference, which the user confirms.

## Acceptance criteria

- **AC-1 (FR-3):** Given a claim of 5,000,000 IRR, when the manager approves 4,800,000 with reason "bank shows 4.8M", then the payment is 4,800,000 and the history shows both amounts.
- **AC-2 (FR-4):** Given obligations of 3,000,000 (Farvardin) and 3,000,000 (Ordibehesht) and a payment of 4,000,000 with no allocation chosen, when approved, then Farvardin is settled and Ordibehesht has 1,000,000 paid.
- **AC-3 (FR-4):** Given obligations totalling 3,000,000 and a payment of 3,500,000, when approved, then the tenure has 500,000 credit.
- **AC-4 (FR-5, error):** Given two managers' sessions approving the same claim at the same time, when both submit, then exactly one succeeds and the other gets `payments.claim_already_reviewed`.
- **AC-5 (idempotency):** Given an approval request retried with the same `Idempotency-Key`, when it arrives again, then the stored response is replayed and no second payment exists.

## Non-functional requirements

- **NFR-1 (usability):** Submitting a claim from a phone takes at most 3 screens.

## Constraints

- Payment gateways are out of scope (commercial product).

## Assumptions

- A claim without receipt image or text is allowed; a warning is shown if the admin enabled it (R-0017).

## Out of scope

- OCR of receipt images.

## Open questions

- None.

## Revision history

| Date | Change | Reason | Agreed by |
| --- | --- | --- | --- |
| 2026-12-11 | Created | Planning interview | Project owner |
| 2026-12-11 | Status agreed | Implementation plan accepted | Project owner |
| 2026-12-27 | FR-4: a payment is split by charge | Review of the M4 prototypes (`prototypes/m4/index.html`, question 6) | Project owner, 2026-12-27 |
| 2026-12-27 | FR-4: debts are paid by due date over all funds, debts not yet due included; on the same day an opening debt first, then the charge, then its buffer. The rest is credit in the payer's own fund | Question 5 of the steps of M4, built in step 4.1 | Project owner, 2026-12-27 (merge of PR #54) |
| 2026-12-27 | FR-4: a charge is shown as one debt with its cost lines and funds under it; inside a charge the lines are paid in their order and the collection buffer last | Questions 1 and 6 of the M4 prototypes (`prototypes/m4/index.html`), built in step 4.1 | Project owner, 2026-12-27 (question 1 with the merge of PR #55) |
| 2026-12-27 | FR-9: until the bank templates of M5, the pasted text is kept with the claim and the payer types amount, date and reference | Question 2 of the steps of M4, built in step 4.2 | Project owner, 2026-12-27 (merge of PR #54) |
| 2026-12-27 | FR-1, FR-3, FR-7: every co-owner and the contact of a residency see and send the claims of their tenure, also after it ended; only the sender withdraws one. The manager is warned of another claim or payment of the tenure with the same reference, or the same amount and day. Managers may approve their own claims, marked for the auditor. No code is needed | Questions 9, 10 and 11 of the steps of M4, built in step 4.2 | Project owner, 2026-12-27 (merge of PR #54) |
| 2026-12-27 | FR-1, FR-4: a claim may name charges or opening debts; they are paid first, then the oldest. The payer sees the reasons of a rejection, a corrected amount and a reversal | Questions 3 and 7 of the M4 prototypes (`prototypes/m4/index.html`), built in step 4.2 | Project owner, 2026-12-27 (merge of PR #55) |
| 2026-12-27 | Choices of step 4.2 for the owner's review: a claim takes a receipt file, pasted text, both or neither; payers do not see the note, the receipt or the name on a payment the manager recorded without a claim, nor the manager's name on a claim; co-owners see each other's receipts and pasted text; the manager withdraws only the claims they recorded, and rejects the others; a reason is refused when the approved amount is the payer's; a claim recorded for a payer has no note of its own, the note is written at the approval | Implementation | Owner's review of the pull request |
| 2026-12-27 | Choices of step 4.1 for the owner's review: several charges due on one day are paid in the order they were made; when a payment is split by hand, what is not named becomes credit and is not spread over other debts; a reversed payment stays in the list with what it had paid | Implementation | Owner's review of the pull request |
| 2026-12-28 | Choices of step 4.6 for the owner's review: (1) the claims that wait are shown first, the oldest on top; (2) for a payment the manager types, "Have you seen this money?" stands before the account and the split, which are not asked when the answer is no, and the payment then waits among the claims; (3) the reason for another amount is a field that appears with the difference; (4) the day of the journal entry is asked only when the year of the payment is closed; (5) after a decision the page offers the next claim that waits; (6) the number of waiting claims in the menu is read again when a page opens, at most every 30 seconds, and after each decision | Implementation | Owner's review of the pull request |
| 2026-12-28 | Choices of step 4.7 for the owner's review: (1) "I have paid" is offered for every apartment a person owns or lives in now, also when nothing is owed, and for one they left while something is still owed; the prototype hid it when nothing was owed; (2) with one such apartment the button is at the top, with several there is one for each and the form asks which; (3) the last rejection stays on "My apartments" until something newer is sent for that apartment or nothing is owed; (4) five payments are shown, then all; (5) "Send again" fills the form with what was sent, except the receipt file; (6) a missing receipt is mentioned under the buttons once an amount is typed, as the building's setting says, and never stops the claim; (7) withdrawing asks for confirmation, not for a reason | Implementation | Owner's review of the pull request |
| 2027-01-01 | FR-9 on the server: the pasted message of a known bank gives the day, the amount and whether it is a withdrawal; Bank Mellat sends no reference. The amount of a withdrawal may include the bank's fee, so the form asks the payer to check it (step 5.11). Messages of other banks are typed in as before | Step 5.8, choices for the owner's review | Proposed with the pull request of step 5.8 |
