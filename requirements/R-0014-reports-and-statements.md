# R-0014 — Reports and shareable statements

- **Status:** agreed
- **Owner:** Project owner
- **Related:** R-0004, R-0007, R-0008, ADR 0008

## Problem

Owners and residents want to know what they owe now and where the building's money went; managers share this through messenger apps and on paper. Accountants need standard ledger reports per financial period. Source: planning interview, 2026-12-11.

## Goal

Clear statements anyone can read on a phone, and standard reports for any period.

## Functional requirements

- **FR-1:** The system must produce a statement per tenure showing obligations due now (due date on or before today and not fully paid), upcoming obligations, credit, and recent payments.
- **FR-2:** Statements must be downloadable as a 1080-pixel-wide PNG for messenger apps, an A4 PDF for printing, plain text, and CSV, each with a QR code or short link to the live version.
- **FR-3:** The system must provide: building summary (income and expense by category, fund balances, bills paid not yet recovered, shortfall reserve collected and used), general ledger, trial balance per fund, income statement and balance sheet per fund, account ledger, tenure ledger, unpaid obligations list, bank reconciliation (R-0029 FR-10), handover report and active rules. With more than one block, reports can be filtered by block, and a block summary shows what each block was charged, paid, spent and has left (R-0028).
- **FR-4:** Every report must accept a period: month, season, fiscal year, gap-filler period or custom dates, shown in Jalali or Gregorian.
- **FR-5:** All owners and residents must see building-level reports; owners and residents must see only their own tenures; manager and auditor see all. Two exceptions: other blocks' reports are shown to owners and residents as summaries unless the manager opens them (R-0028 FR-10), and the owner and resident of an apartment see each other's debt status (R-0004 FR-10).
- **FR-6:** The unpaid list must be hidden from owners and residents unless an active rule allows it, and then show apartment numbers only.
- **FR-7:** The manager must be able to produce statements for all tenures at once (one PNG per tenure and one combined PDF).

## Acceptance criteria

- **AC-1 (FR-1):** Given obligations due 1404/02/10 (unpaid) and 1404/03/10, when the statement is produced on 1404/02/20, then the first is under "due now" and the second under "upcoming".
- **AC-2 (FR-2):** Given a statement with Persian names and IRT display, when exported as PNG, then the image is 1080 px wide, Persian text is correctly joined and ordered, and amounts use thousands separators (golden-image test).
- **AC-3 (FR-6):** Given no rule allows the unpaid list, when a resident requests it, then the response is 403.
- **AC-4 (FR-2):** Given a forwarded statement image, when its QR code is opened by a logged-in user with access, then the live statement is shown; without access, a login page.

## Non-functional requirements

- **NFR-1 (performance):** A single PNG or PDF statement renders in under 2 seconds; a batch of 100 in under 2 minutes as a background job.

## Constraints

- Rendering uses SkiaSharp and HarfBuzzSharp (ADR 0008).

## Assumptions

- None.

## Out of scope

- Custom report designer.

## Open questions

- None.

## Revision history

| Date | Change | Reason | Agreed by |
| --- | --- | --- | --- |
| 2026-12-11 | Created | Planning interview | Project owner |
| 2026-12-11 | Status agreed | Implementation plan accepted | Project owner |
| 2026-12-22 | FR-3, FR-5: blocks, and the debt status between owner and resident | Owner's decisions on the steps of M3 | Project owner, 2026-12-22 |
| 2026-12-23 | FR-3: the bank reconciliation follows R-0029 | R-0029 | Project owner, 2026-12-23 |
| 2026-12-29 | Accepted answers built in step 5.1. Months and seasons are always those of the Solar Hijri calendar, and Gregorian is a way to show dates and to choose own ones (FR-4). The unpaid list and the statement have no period: they are about today. The balance sheet has no filter by block, because money and funds are shared (ADR 0023), and shows money moved between funds in the open year on a line of its own | Prototypes of step 5.0 | Project owner, 2026-12-29 (merge of PR #71) |
| 2026-12-29 | Choices of step 5.1: a running month, season or year is shown up to today; a period is cut to the books, and for a past manager to the latest of their terms it touches; trial balance, general ledger and account ledger show closing entries, only the income statement leaves them out; a past manager also sees opening balances, which sum up the time before their term; a payer's own ledger leaves out the unpaid part of deactivated debts and the reasons of entries other than charges, and stays readable after they left | Step 5.1 of M5 | For the owner's review |
| 2026-12-30 | Accepted answers built in step 5.2. Owners and residents get the building summary, block summary, income statement, balance sheet and expense list, and who left gets the periods of their tenures; an expense shows its company but no person, receipt or bank number (FR-5). A yes-or-no setting on versions of non-financial rules opens the list of apartments with overdue debts (FR-6). Bills not yet recovered are what was spent less what was charged per category since the start of the books, for categories charged on their own at least once (FR-3) | Open questions 3, 4 and 8 of M5; prototypes of step 5.0 | Project owner, 2026-12-29 (merges of PR #70 and #71) |
| 2026-12-30 | Choices of step 5.2: current owners and residents see every period, also before they came; past managers and who left get no debts of today; a rule of one block opens the list of that block only, and the list names only apartments whose owner or resident of today owes; a payee without a provider record is not named, because it may be a person; an expense taken back in the same period is left out, a later one lowers the later period; with a block filter the summary has no funds and no debts; what a category was charged includes rounding | Step 5.2 of M5 | For the owner's review |
| 2026-12-31 | Accepted answers built in step 5.3 (FR-1, FR-2). A statement is about today and has no period. It shows all open debts, the credit and the last five payments, without deactivated debts, in the language, currency unit, digits and calendar of who downloads it. The picture has the debts, the credit and three payments in large text; cost lines and rule versions are on the page, in the PDF and in the CSV. The building's account number is on none of them. The QR code holds the address of the statement's page only | Open question 7 of M5; prototypes of step 5.0 (questions 3, 8 and 9) | Project owner, 2026-12-29 (merges of PR #70 and #71) |
| 2026-12-31 | Choices of step 5.3: a debt is due on its due date, so "due now" can be more than "overdue", which begins a day later; payments taken back are left out; past managers get no statement, because it is about today; a moved debt says when it moved and when the resident left, not how the share was worked out for them; the picture shows up to eight debts due and eight upcoming and sums up the rest; the CSV has a row per debt, credit and payment, with the cost lines in its last column; the names of the files have no apartment or person; without a public address of the site or a route of the building there is no QR code | Step 5.3 of M5 | For the owner's review |
| 2026-12-31 | Accepted answers built in step 5.4 (FR-7). A batch is in Persian with the building's currency unit and digits, has the owners and residents of today and those who left and still owe or have credit, and its files are deleted after 7 days. It is made for all or only for who owes, of one block or all, and only the active manager makes, sees and downloads it. The pictures are named by apartment and role | Open question 7 of M5; prototype of step 5.0 | Project owner, 2026-12-29 (merges of PR #70 and #71) |
| 2026-12-31 | Choices of step 5.4: "who owes" counts debts that are not due yet; a building makes one batch at a time and keeps the files of its five newest; stopping gives a batch up, and only one that failed is continued; a batch that goes on another day begins again, so all of its statements are about one day; the record that a batch was made stays after its files; making, stopping and continuing are in the audit log, downloads are not; in the PDF each statement begins on a page of its own and counts its own pages | Step 5.4 of M5 | For the owner's review |
| 2026-12-31 | Accepted answers built in step 5.5 (FR-1 to FR-7). One page lists the reports by what they are about, instead of a long menu; the period goes along from one report to the next and starts with the current fiscal year. A statement is shared as a picture first, and also seen, printed, copied as text or saved as CSV. Whether owners and residents see the reports of other blocks in full is a setting of the building, and whether they see which apartments have overdue debts is a field of a rule that is not about money | Prototypes of step 5.0 | Project owner, 2026-12-29 (merge of PR #71) |
| 2026-12-31 | Choices of step 5.5: a browser that cannot share files downloads the picture and says so; the choices of a report are in its address, so a link and the back button keep them; owners and residents see no links to accounts and entries, and whoever reads everything gets from a sum to the full list of expenses; someone who both manages and lives in the building sees their own statement as a payer; the statement page says that a payment waiting for review is not taken off yet; every page prints as on a wide screen, not as on a phone; the expense form asks not to write the names of people in the description, because owners and residents read it | Step 5.5 of M5 | For the owner's review |
