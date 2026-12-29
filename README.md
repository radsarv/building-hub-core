# BuildingHub Core

BuildingHub Core is open-source software for running a residential building or community: managers collect contributions from owners and residents, record common expenses and reserve funds, and publish clear financial reports. Every amount is kept in a double-entry ledger, so the books always balance and every change can be traced.

> **Status: before the first release.** Milestones M0 to M4B of the [plan](docs/plan/implementation-plan.md) are complete, the last being the bot for the messenger Bale.
>
> **Do not keep a real building's data in it yet.** Until release 1.0 data is not converted between versions, so an update may need a new, empty database.

## What works today

- **Buildings:** one installation serves many buildings, each with its own address, managers, data and subscription. A building may have several blocks.
- **People:** apartments, owners and residents with full history; residents are counted per period rather than listed by name; roles for managers, auditors, owners and residents.
- **Rules:** the decisions of the building and the rules that follow from them, with their documents.
- **Charges:** monthly or custom periods, split equally, by area, by resident count, by custom ratio or as fixed amounts, with vacancy and exemption rules backed by recorded building decisions.
- **Payments:** owners and residents claim payments with a receipt; the manager approves, corrects or rejects them; overpayments become credit; debts left behind are moved, written off or deactivated.
- **Spending:** expenses, other income, service providers, the bank account and the cash box.
- **Accounting:** a standard chart of accounts, a double-entry general ledger with funds (owner, resident operating, reserve, shortfall coverage), opening balances, and financial years on the Solar Hijri calendar.
- **Bot for Bale:** people verify their mobile number, answer invitations, get sign-in links and approve sign-ins. Owners and residents read their balance and debts and claim payments with a receipt; managers approve, correct or reject claims and record expenses, cash and other income after an authenticator code; auditors and past managers read; messages tell of new charges, new claims and their outcome.
- **Persian first:** right-to-left Persian and English interface, Jalali and Gregorian dates.

## Planned for 1.0

- **Statements and reports:** each apartment's debts as a messenger-friendly image, an A4 PDF, text or CSV; financial reports for any period (M5).
- **Bank data:** import of the building bank account's statements; bank SMS messages pasted on the site or in the bot become expenses and payments (M5).
- **Handover:** a signed-off snapshot of every balance when management changes (M6).
- **Import, export and backup:** history from earlier years, export of all data, backup and restore of one building (M6).
- **Toman display** (amounts are shown in rials today) and a **user guide** in Persian and English.

## Technology

ASP.NET Core 10 and EF Core 10 on PostgreSQL or SQL Server; a Blazor WebAssembly client with Fluent UI; Docker Compose for development and production, or Windows shared hosting (IIS). See [docs/architecture](docs/architecture/README.md).

## Getting started

Requirements: .NET SDK 10.0.405 or later in the 10.0 band, and Docker for integration tests.

```sh
git config core.hooksPath build/hooks        # pre-push runs ./build/ci.sh --fast
dotnet build BuildingHub.slnx
dotnet test BuildingHub.slnx                 # integration tests start PostgreSQL in Docker
./build/ci.sh                                # every check, as the release gate runs it
docker compose --env-file deploy/dev.env -f deploy/compose.yaml -f deploy/compose.dev.yaml up --build   # http://127.0.0.1:8085
```

Production deployment and releases: [docs/deployment](docs/deployment/README.md).

## Documentation

| Topic | Where |
| --- | --- |
| Implementation plan | [docs/plan](docs/plan/implementation-plan.md) |
| Requirements | [requirements](requirements/README.md) |
| Architecture, domain, database, API, security, testing, deployment | [docs](docs/README.md) |
| Decision records | [docs/decisions](docs/decisions/README.md) |

## Contributing

Read [CONTRIBUTING.md](CONTRIBUTING.md) and [AGENTS.md](AGENTS.md). Contributions are accepted under the Developer Certificate of Origin: sign off every commit with `git commit -s`.

## License

BuildingHub Core is licensed under the [GNU Affero General Public License v3.0 only](LICENSE) (AGPL-3.0-only). If you run a modified version as a network service, you must offer its source code to its users. See [NOTICE](NOTICE) for third-party notices.

"BuildingHub" is a trademark of the project maintainer; the license does not grant rights to it. See [TRADEMARKS.md](TRADEMARKS.md).
