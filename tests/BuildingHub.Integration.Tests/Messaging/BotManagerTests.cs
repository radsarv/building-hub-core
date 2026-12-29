using System.Globalization;
using BuildingHub.Application.Messaging;
using BuildingHub.Contracts.Charges;
using BuildingHub.Contracts.Payments;
using BuildingHub.Contracts.People;
using BuildingHub.Contracts.Rules;
using BuildingHub.Contracts.Treasury;
using BuildingHub.Domain.Access;
using BuildingHub.Domain.Audit;
using BuildingHub.Domain.Identity;
using BuildingHub.Domain.Messaging;
using BuildingHub.Domain.Platform;
using BuildingHub.Integration.Tests.Access;
using BuildingHub.Integration.Tests.Infrastructure;
using BuildingHub.Tests.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SkiaSharp;
using static BuildingHub.Integration.Tests.Charges.ChargeData;
using static BuildingHub.Integration.Tests.Ledger.LedgerData;
using static BuildingHub.Integration.Tests.Payments.PaymentData;
using static BuildingHub.Integration.Tests.People.PeopleData;
using static BuildingHub.Integration.Tests.Treasury.TreasuryData;

namespace BuildingHub.Integration.Tests.Messaging;

/// <summary>
/// What the manager does in the bot and what auditors and past managers read there (R-0021 FR-9 to FR-11; M4B step B.5):
/// reviews of claims, records of money, and TOTP codes before both. The bot runs on the real use cases and database; only the
/// messenger is a fake. Runs on both engines. Synthetic data only.
/// </summary>
public sealed class BotManagerTests(DatabaseFixture database) : IAsyncLifetime
{
    private const long Manager = 7_000_901;
    private const long Resident = 7_000_902;
    private const long Auditor = 7_000_903;
    private const long Past = 7_000_904;

    private static readonly BotText Say = BotText.For(null);

    private readonly CancellationToken _token = TestContext.Current.CancellationToken;
    private readonly FakeMessenger _bale = new();
    private AppHost _host = null!;
    private ApiClient _manager = null!;
    private ApiClient _payer = null!;
    private long _tenant;
    private long _tenure;

    public async ValueTask InitializeAsync()
    {
        _host = await AppHost.StartAsync(
            database,
            new Dictionary<string, string?> { ["App:PublicBaseUrl"] = "https://hub.example/" },
            services =>
            {
                services.RemoveAll<IMessengerChannel>();
                services.AddSingleton<IMessengerChannel>(_bale);
            });
        _host.Clock.Advance(new DateTimeOffset(Today, new TimeOnly(8, 0), TimeSpan.Zero) - _host.Clock.GetUtcNow());
        var setup = await SetupData.RunAsync(_host);
        await SetupData.StartBooksAsync(_host, First1403);
        await SetupData.AddBankAccountAsync(_host, First1403);
        _manager = await ManagerAsync(_host);
        var home = await HomeAsync(_manager, "12", lived: false);
        var party = await PersonAsync(_manager, "Sample Resident", "09120000902");
        _tenure = await TenureAsync(_manager, Residency(home.Id, First1403, null, party));
        await _manager.PostOkAsync<HeadcountItem>(PeopleRoot + "/headcounts", new CreateHeadcountRequest(home.Id, First1403, null, 1));
        _payer = await PayerAsync(_host, party, "09120000902");
        _tenant = await _host.WithDbAsync(db => db.Buildings.Select(b => b.TenantId).SingleAsync(_token));
        await ChatAsync(Manager, setup.ManagerUserId);
        await ChatAsync(Resident, await UserOfAsync("+989120000902"), totp: false);
    }

    public async ValueTask DisposeAsync()
    {
        _payer.Dispose();
        _manager.Dispose();
        await _host.DisposeAsync();
    }

    [Fact]
    [Trait("AC", "R-0021.AC-3")]
    [Trait("AC", "R-0021.AC-5")]
    public async Task The_manager_approves_a_claim_once_and_types_a_code_when_the_last_one_is_too_old()
    {
        await IssueWaterAsync(1_500_000);
        var first = await ClaimAsync(1_500_000);
        await ClaimAsync(700_000);
        Assert.Equal(Say.Format("ClaimReceived", "Sample Tower", "12", Say.Rials(1_500_000), "1405/09/30"), (await NoticesAsync(Manager))[0]);
        _host.Clock.Advance(TimeSpan.FromMinutes(20));

        await TypeAsync("/claims");
        var list = Sent();
        Assert.Equal(Say.Format("ClaimsToReviewTitle", "Sample Tower", 2, Say.Rials(2_200_000)), list.Text);
        Assert.Equal(Claim(first), Buttons(list)[0].Data);
        await PressAsync(Manager, Claim(first));
        var card = Edited();
        Assert.Contains("Sample Resident", card.Text, StringComparison.Ordinal);
        Assert.Contains(Say.Format("PayerOwes", Say.Rials(1_500_000)), card.Text, StringComparison.Ordinal);
        Assert.Contains(Buttons(card), b => b.Url == new Uri($"https://hub.example/sample-tower/claims/{first}"));

        await PressAsync(Manager, Approve(first));
        Assert.Equal(Say["AskStepUp"], Edited().Text);
        await TypeAsync("000000");
        Assert.Equal(Say["TotpWrong"], Sent().Text);
        Assert.Equal(0, await PaymentsAsync());

        await TypeAsync(Code());
        Assert.StartsWith(Say["ReviewApproved"], Sent().Text, StringComparison.Ordinal);
        await PressAsync(Manager, Approve(first));
        Assert.StartsWith(Say["ReviewApproved"], Edited().Text, StringComparison.Ordinal);

        Assert.Equal(1, await PaymentsAsync());
        Assert.Equal(1, await _host.WithDbAsync(db => db.JournalEntries.CountAsync(e => e.Kind == Domain.Ledger.JournalEntryKind.Payment, _token)));
        Assert.Equal(0, (await AccountOfAsync(_manager, _tenure)).Balance.Owed);
        Assert.True(await _host.WithDbAsync(db => db.AuditEvents.AnyAsync(
            e => e.Action == "payments.claim_approved" && e.Channel == AuditChannel.Bale && e.ActingRole == "Manager", _token)));
        Assert.True(await _host.WithDbAsync(db => db.AuditEvents.AnyAsync(e => e.Action == "payments.claim_sent" && e.ActingRole == "Resident", _token)));
        Assert.Contains(Say.Format("ClaimApproved", Say.Rials(1_500_000), "1405/09/30", "Sample Tower", "12"), await NoticesAsync(Resident));
    }

    [Fact]
    [Trait("AC", "R-0021.AC-5")]
    public async Task Two_taps_at_the_same_moment_record_one_payment()
    {
        var claim = await ClaimAsync(400_000);

        await Task.WhenAll(PressAsync(Manager, Approve(claim)), PressAsync(Manager, Approve(claim)));

        Assert.All(_bale.Edited, e => Assert.StartsWith(Say["ReviewApproved"], e.Message.Text, StringComparison.Ordinal));
        Assert.Equal(2, _bale.Edited.Count);
        Assert.Equal(1, await PaymentsAsync());
    }

    [Fact]
    [Trait("AC", "R-0021.AC-8")]
    public async Task With_a_period_of_zero_every_action_needs_its_own_code()
    {
        await _host.WithDbAsync(db => db.PlatformSettings.ExecuteUpdateAsync(s => s.SetProperty(p => p.StepUpMinutes, 0), _token));
        var claims = new[] { await ClaimAsync(400_000), await ClaimAsync(500_000) };
        for (var i = 0; i < claims.Length; i++)
        {
            await PressAsync(Manager, Approve(claims[i]));
            Assert.Equal(Say["AskStepUp"], Edited().Text);
            Assert.Equal(i, await PaymentsAsync());
            await TypeAsync(Code());
            Assert.StartsWith(Say["ReviewApproved"], Sent().Text, StringComparison.Ordinal);
            Assert.Equal(i + 1, await PaymentsAsync());
        }

        // A form waits for its code with its answers.
        await PressAsync(Manager, $"kp:{_tenant}");
        await PressAsync(Manager, Buttons(Edited()).Single(b => b.Text.Contains("Sample Resident", StringComparison.Ordinal)).Data!);
        _bale.Edited.Clear();
        await TypeAsync("300000");
        await AnswerAsync("t");
        _bale.Edited.Clear();
        await AnswerAsync("s");
        Assert.Equal(Say["AskStepUp"], Edited().Text);
        await TypeAsync(Code());
        Assert.StartsWith(Say.Format("CashRecorded", "", "", "").Split('\n')[0], _bale.TakeFor(Manager).Last().Text, StringComparison.Ordinal);
        Assert.Equal(3, await PaymentsAsync());
    }

    [Fact]
    [Trait("Requirement", "R-0021.FR-9")]
    public async Task Another_amount_and_a_rejection_need_a_reason_that_the_payer_reads()
    {
        var corrected = await ClaimAsync(900_000);
        var rejected = await ClaimAsync(800_000);
        await PressAsync(Manager, $"ko:{_tenant}:{corrected}");
        Assert.Equal(Say["AskAmount.Correction"], Edited().Text);
        await TypeAsync("900000");
        Assert.StartsWith(Say["SameAmount"], Sent().Text, StringComparison.Ordinal);
        await TypeAsync("850,000");
        Assert.Equal(Say["AskReason"], Sent().Text);
        await TypeAsync("Less arrived");
        Assert.Contains(Say.Rials(850_000), Sent().Text, StringComparison.Ordinal);
        await AnswerAsync("s");
        Assert.Contains(Say.Format("ClaimState.Corrected", Say.Rials(850_000)), Edited().Text, StringComparison.Ordinal);

        await PressAsync(Manager, $"kr:{_tenant}:{rejected}");
        Assert.Equal(Say["AskReason"], Edited().Text);
        await TypeAsync("No such transfer");
        Sent();
        Assert.Null(await ReviewAsync(rejected));
        await AnswerAsync("s");
        Assert.StartsWith(Say["ReviewRejected"], Edited().Text, StringComparison.Ordinal);

        Assert.Equal((Domain.Payments.ClaimAction.Approved, 850_000L, "Less arrived"), await ReviewAsync(corrected));
        Assert.Equal((Domain.Payments.ClaimAction.Rejected, null, "No such transfer"), await ReviewAsync(rejected));
        var notices = await NoticesAsync(Resident);
        Assert.Contains(notices, n => n.Contains("Less arrived", StringComparison.Ordinal));
        Assert.Contains(notices, n => n.Contains("No such transfer", StringComparison.Ordinal));

        // What was reviewed takes no second review.
        await PressAsync(Manager, $"kr:{_tenant}:{rejected}");
        Assert.Equal(Say["NotAvailable"], Edited().Text);
        await PressAsync(Manager, Approve(rejected));
        Assert.StartsWith(Say["Refused.Reviewed"], Edited().Text, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Requirement", "R-0021.FR-9")]
    public async Task An_expense_with_its_receipt_is_recorded_once()
    {
        await PressAsync(Manager, $"ke:{_tenant}:1");
        var category = await CategoryAsync(_manager);
        Assert.NotEmpty(Buttons(Edited()));
        await PressAsync(Manager, $"kx:{_tenant}:{category}");
        Assert.Equal(Say["AskAmount.Expense"], Edited().Text);
        await TypeAsync("2500000");
        await AnswerAsync("y");
        await TypeAsync("Sample Shop");
        await TypeAsync("Garage pipe");
        _bale.Edited.Clear();
        await AnswerAsync("a0");
        Assert.Equal(Say["AskInvoice"], Edited().Text);
        _bale.TakeFor(Manager);
        await TypeAsync("not a file");
        Assert.Equal(Say["AskInvoice"], Sent().Text);
        _bale.Files["invoice"] = SampleImages.Encode(SKEncodedImageFormat.Png);
        await SendAsync(_bale.Photo(Manager, "invoice"));
        var summary = _bale.TakeFor(Manager).Last();
        Assert.Contains("Sample Shop", summary.Text, StringComparison.Ordinal);
        var send = Buttons(summary)[0].Data!;

        await PressAsync(Manager, send);
        Assert.StartsWith(Say.Format("ExpenseRecorded", "", "", "", "").Split(':')[0], Edited().Text, StringComparison.Ordinal);
        await PressAsync(Manager, send);
        Assert.Equal(Say["ClaimClosed"], Edited().Text);

        var expense = Assert.Single((await _manager.GetOkAsync<ExpenseList>(ExpensesPath)).Items);
        Assert.Equal(
            (2_500_000, new DateOnly(2026, 12, 20), "Sample Shop", "Garage pipe", PaidFrom.Bank, 1),
            (expense.Amount, expense.Date, expense.Payee, expense.Description, expense.PaidFrom, expense.FileCount));
    }

    [Fact]
    [Trait("Requirement", "R-0021.FR-9")]
    public async Task An_expense_the_manager_paid_needs_their_payment_details_on_the_site_first()
    {
        await PressAsync(Manager, $"kx:{_tenant}:{await CategoryAsync(_manager)}");
        await TypeAsync("100000");
        await AnswerAsync("t");
        await TypeAsync("Sample Shop");
        await TypeAsync("Lamp");
        await AnswerAsync("a2");
        await AnswerAsync("n");
        _bale.Edited.Clear();
        await AnswerAsync("s");
        Assert.Equal(Say["Refused.NoPaymentDetails"], Edited().Text);
        Assert.False(await _host.WithDbAsync(db => db.Expenses.AnyAsync(_token)));
    }

    [Fact]
    [Trait("Requirement", "R-0021.FR-9")]
    public async Task Cash_goes_to_the_cash_box_and_pays_the_oldest_debts_and_income_to_its_fund()
    {
        await IssueWaterAsync(1_000_000);
        await PressAsync(Manager, $"kp:{_tenant}");
        Assert.Equal(Say["AskPayer"], Edited().Text);
        await TypeAsync("nobody");
        Assert.Equal(Say["PayerNotFound"], Sent().Text);
        await TypeAsync("۱۲");
        var found = Sent();
        Assert.Equal(Say["ChoosePayer"], found.Text);
        await PressAsync(Manager, Buttons(found).Single(b => b.Data!.EndsWith($":p{_tenure}", StringComparison.Ordinal)).Data!);
        Assert.Equal(Say.Rials(1_000_000), Buttons(Edited())[0].Text);
        await TypeAsync("1200000");
        await AnswerAsync("t");
        _bale.Edited.Clear();
        await AnswerAsync("s");
        Assert.Contains(Say.Format("BecameCredit", Say.Rials(200_000)), Edited().Text, StringComparison.Ordinal);

        var account = await _host.WithDbAsync(db => db.Accounts.Where(a => a.Code == "4600").Select(a => a.Id).SingleAsync(_token));
        await PressAsync(Manager, $"ki:{_tenant}:1");
        Assert.Contains(Buttons(Edited()), b => b.Data == $"kn:{_tenant}:{account}");
        await PressAsync(Manager, $"kn:{_tenant}:{account}");
        await AnswerAsync("f2");
        await TypeAsync("5000000");
        await AnswerAsync("t");
        await TypeAsync("Antenna rent");

        // Income never comes in at the manager.
        _bale.Edited.Clear();
        await AnswerAsync("a2");
        Assert.Equal(Say["AskMoneyAccount.OtherIncome"], Edited().Text);
        await AnswerAsync("a0");
        await AnswerAsync("n");
        _bale.Edited.Clear();
        await AnswerAsync("s");
        Assert.StartsWith(Say.Format("IncomeRecorded", "", "", "").Split(':')[0], Edited().Text, StringComparison.Ordinal);

        var money = await MoneyAsync(_manager);
        Assert.Equal((5_000_000, 1_200_000), (money.BankBalance, money.CashBalance));
        await PressAsync(Manager, $"km:{_tenant}");
        var shown = Edited().Text;
        Assert.Contains(Say.Format("FundLine", Say["Fund.Reserve"], Say.Rials(5_000_000), Say.Rials(5_000_000), Say.Rials(0)), shown, StringComparison.Ordinal);
        Assert.Contains(Say.Format("FundLine", Say["AllFunds"], Say.Rials(6_200_000), Say.Rials(5_000_000), Say.Rials(1_200_000)), shown, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Requirement", "R-0021.FR-9")]
    public async Task The_unpaid_list_names_who_is_overdue()
    {
        await PressAsync(Manager, $"ku:{_tenant}:1");
        Assert.Equal(Say.Format("NobodyOverdue", "Sample Tower"), Edited().Text);
        await ChargeAsync(_manager, "Mehr", new DateOnly(2026, 9, 23), new DateOnly(2026, 10, 22), await WaterAsync(600_000));

        await PressAsync(Manager, $"ku:{_tenant}:9");

        var text = Edited().Text;
        Assert.StartsWith(Say.Format("UnpaidTitle", "Sample Tower", 1, Say.Rials(600_000)), text, StringComparison.Ordinal);
        Assert.Contains("Sample Resident", text, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Requirement", "R-0021.FR-10")]
    [Trait("Requirement", "R-0021.NFR-1")]
    public async Task Auditors_read_everything_and_past_managers_their_terms_and_neither_does_anything()
    {
        var claim = await ClaimAsync(400_000);
        await PostAsync(_manager, Expense(new DateOnly(2024, 5, 1), 111_000));
        await PostAsync(_manager, Expense(Today, 222_000));
        var auditor = await StaffAccounts.CreateAsync(_host, "botauditor", Role.Auditor);
        await ChatAsync(Auditor, auditor);
        await ChatAsync(Past, await PastManagerAsync(), totp: false);

        await PressAsync(Auditor, $"b:{_tenant}");
        Assert.Equal(
            [$"kl:{_tenant}:1", $"km:{_tenant}", $"ku:{_tenant}:1", $"kj:{_tenant}:1", $"u:{_tenant}:1", $"o:{_tenant}"], Buttons(Edited()).Select(b => b.Data));
        await PressAsync(Auditor, Claim(claim));
        Assert.DoesNotContain(Buttons(Edited()), b => b.Text == Say["Approve"] || b.Text == Say["Reject"] || b.Text == Say["OtherAmount"]);
        await PressAsync(Auditor, $"kj:{_tenant}:1");
        Assert.Contains(Say.Rials(222_000), Edited().Text, StringComparison.Ordinal);

        await PressAsync(Past, $"b:{_tenant}");
        Assert.Equal([Say["JournalButton"], Say["RulesButton"], Say["TotalsButton"]], Buttons(Edited()).Select(b => b.Text));
        await PressAsync(Past, $"kj:{_tenant}:1");
        var journal = Edited().Text;
        Assert.StartsWith(Say.Format("JournalOfTermsTitle", "Sample Tower"), journal, StringComparison.Ordinal);
        Assert.Contains(Say.Rials(111_000), journal, StringComparison.Ordinal);
        Assert.DoesNotContain(Say.Rials(222_000), journal, StringComparison.Ordinal);

        string[] reading = [Claim(claim), $"kl:{_tenant}:1", $"km:{_tenant}", $"ku:{_tenant}:1"];
        string[] managing = [Approve(claim), $"ko:{_tenant}:{claim}", $"kr:{_tenant}:{claim}", $"ke:{_tenant}:1", $"kx:{_tenant}:1", $"kp:{_tenant}", $"ki:{_tenant}:1", $"kn:{_tenant}:1"];
        foreach (var (chat, data) in managing.SelectMany(d => new[] { (Auditor, d), (Past, d), (Resident, d) })
            .Concat(reading.SelectMany(d => new[] { (Past, d), (Resident, d) }))
            .Append((Resident, $"kj:{_tenant}:1")))
        {
            await PressAsync(chat, data);
            Assert.True(Say["NotAvailable"] == Edited().Text, $"{chat}: {data}");
        }

        foreach (var chat in new[] { Past, Resident })
        {
            await SendAsync(_bale.Text(chat, "/claims"));
            Assert.Equal(Say["NoManagedBuildings"], Assert.Single(_bale.TakeFor(chat)).Text);
        }

        Assert.Equal(0, await PaymentsAsync());
        Assert.Equal(0, await _host.WithDbAsync(db => db.Conversations.CountAsync(c => c.Form != null, _token)));
    }

    [Fact]
    [Trait("Requirement", "R-0021.FR-5")]
    public async Task A_chat_linked_without_a_code_shows_nothing_of_the_role_until_one_is_typed()
    {
        await _host.WithDbAsync(db => db.MessengerAccounts.Where(a => a.ChatId == Manager).ExecuteUpdateAsync(s => s.SetProperty(a => a.TotpAt, (DateTimeOffset?)null), _token));

        await PressAsync(Manager, $"km:{_tenant}");
        Assert.Equal(Say["AskStepUp"], Edited().Text);
        await TypeAsync(Code());
        Assert.StartsWith(Say.Format("TotalsTitle", "Sample Tower"), Sent().Text, StringComparison.Ordinal);

        // An auditor who has not set up TOTP is sent to the site.
        await ChatAsync(Auditor, await StaffAccounts.CreateAsync(_host, "botauditor", Role.Auditor), totp: false);
        await PressAsync(Auditor, $"km:{_tenant}");
        Assert.Equal(Say["EnrolTotpFirst"], Edited().Text);
    }

    [Fact]
    [Trait("Requirement", "R-0021.FR-11")]
    public async Task New_claims_are_told_to_the_manager_who_wants_to_know_and_hide_bank_numbers()
    {
        var claim = await ClaimAsync(400_000, "Card 6099-9900-0000-0019 to 1002003001, 400,000 rials on 1405/09/30 12:45");
        Assert.Single(await NoticesAsync(Manager));
        await PressAsync(Manager, Claim(claim));
        var card = Edited().Text;
        Assert.Contains("Card …0019 to …3001, 400,000 rials on 1405/09/30 12:45", card, StringComparison.Ordinal);

        // What the manager records for a payer is no news to them, and neither is anything once they turned messages off.
        await _manager.PostOkAsync<ClaimDetails>(Claims, Paid(_tenure, 500_000), Guid.NewGuid());
        Assert.Single(await NoticesAsync(Manager));
        await PressAsync(Manager, "t:off");
        await ClaimAsync(600_000);
        Assert.Single(await NoticesAsync(Manager));
    }

    [Fact]
    [Trait("Requirement", "R-0021.FR-9")]
    public async Task A_closed_year_and_a_building_that_can_only_be_read_take_nothing()
    {
        var old = (await _payer.PostOkAsync<OwnClaim>(Own + "/claims", Paid(_tenure, 400_000) with { PaidOn = new DateOnly(2024, 5, 1) }, Guid.NewGuid())).Id;
        await CloseAsync(_host, _manager, await YearIdAsync(_manager, "1403"));
        await PressAsync(Manager, Approve(old));
        Assert.StartsWith(Say["Refused.YearClosed"], Edited().Text, StringComparison.Ordinal);

        // A form begun before the building was suspended ends there.
        await PressAsync(Manager, $"kr:{_tenant}:{old}");
        await TypeAsync("Too late");
        await _host.WithDbAsync(async db =>
        {
            var tenant = await db.Tenants.SingleAsync(t => t.Id == _tenant, _token);
            Assert.True(tenant.Suspend("Unpaid", 7, _host.Clock.GetUtcNow()).IsSuccess);
            return await db.SaveChangesAsync(_token);
        });
        _bale.Edited.Clear();
        await AnswerAsync("s");
        Assert.Equal(Say["BuildingReadOnly"], Edited().Text);
        await PressAsync(Manager, Approve(old));
        Assert.Equal(Say["BuildingReadOnly"], Edited().Text);
        await PressAsync(Manager, Claim(old));
        Assert.DoesNotContain(Buttons(Edited()), b => b.Text == Say["Approve"]);
        Assert.Null(await ReviewAsync(old));
    }

    private string Claim(long claim) => $"kc:{_tenant}:{claim}";

    private string Approve(long claim) => $"ka:{_tenant}:{claim}";

    private string Code() => StaffAccounts.TotpCode(_host, "manager");

    private async Task<long> ClaimAsync(long rials, string? receipt = null)
    {
        await PressAsync(Resident, $"c:{_tenant}:{_tenure}");
        await SendAsync(_bale.Text(Resident, rials.ToString(CultureInfo.InvariantCulture)));
        await AnswerAsync("t", Resident);
        await AnswerAsync("m0", Resident);
        await (receipt is null ? AnswerAsync("n", Resident) : SendAsync(_bale.Text(Resident, receipt)));
        await AnswerAsync("s", Resident);
        Assert.StartsWith(Say["ClaimSent"], _bale.Edited.Last().Message.Text, StringComparison.Ordinal);
        _bale.Edited.Clear();
        _bale.TakeFor(Resident);
        return await _host.WithDbAsync(db => db.PaymentClaims.MaxAsync(c => c.Id, _token));
    }

    private async Task<SaveChargeLine> WaterAsync(long rials) => new(await CategoryAsync(_manager, "Water"), rials, Settings: Split(SplitMethod.Equal));

    private async Task IssueWaterAsync(long rials) => await IssueAsync(_manager, await WaterAsync(rials));

    private Task<int> PaymentsAsync() => _host.WithDbAsync(db => db.Payments.CountAsync(_token));

    private async Task<(Domain.Payments.ClaimAction Action, long? Rials, string? Reason)?> ReviewAsync(long claim) =>
        await _host.WithDbAsync(db => db.ClaimReviews.AsNoTracking().SingleOrDefaultAsync(r => r.ClaimId == claim, _token)) is { } review
            ? (review.Action, review.ApprovedRials, review.Reason)
            : null;

    /// <summary>A manager whose term ended on 1403/06/31.</summary>
    private async Task<long> PastManagerAsync()
    {
        var past = await StaffAccounts.CreateAsync(_host, "botpast", null);
        await _host.WithDbAsync(db => db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "Access"."ManagementTerm" ("TenantId", "UserId", "StartedAt", "EndedAt", "CreatedAt")
            VALUES ({_tenant}, {past}, {new DateTimeOffset(2024, 3, 21, 8, 0, 0, TimeSpan.Zero)}, {new DateTimeOffset(2024, 9, 21, 12, 0, 0, TimeSpan.Zero)}, {DateTimeOffset.UtcNow})
            """, _token));
        await _host.WithDbAsync(async db =>
        {
            var phone = await db.Users.Where(u => u.Id == past).Select(u => u.PhoneNumber!).SingleAsync(_token);
            await StaffAccounts.MemberAsync(db, past, phone, "Sample", "Past", _host.Clock.GetUtcNow());
            return 0;
        });
        return past;
    }

    private Task<long> UserOfAsync(string mobile) =>
        _host.WithDbAsync(db => db.VerifiedPersons.Where(p => p.Mobile == mobile).Select(p => p.UserAccountId!.Value).SingleAsync(_token));

    /// <summary>Links the chat of an account, as sharing the contact does; with TOTP, a code was just typed.</summary>
    private Task<int> ChatAsync(long sender, long userId, bool totp = true) => _host.WithDbAsync(async db =>
    {
        var person = await db.VerifiedPersons.SingleOrDefaultAsync(p => p.UserAccountId == userId, _token);
        if (person is null)
        {
            var phone = await db.Users.Where(u => u.Id == userId).Select(u => u.PhoneNumber!).SingleAsync(_token);
            person = VerifiedPerson.Create(phone, "Sample", "Manager", _host.Clock.GetUtcNow()).Value;
            person.AttachAccount(userId);
            db.VerifiedPersons.Add(person);
            await db.SaveChangesAsync(_token);
        }

        var link = MessengerAccount.Link(Messenger.Bale, sender, sender, person.Id, person.Mobile!, _host.Clock.GetUtcNow());
        if (totp)
        {
            link.NoteTotp(_host.Clock.GetUtcNow());
        }

        db.MessengerAccounts.Add(link);
        return await db.SaveChangesAsync(_token);
    });

    private Task PressAsync(long sender, string data) => SendAsync(_bale.Callback(sender, data));

    private Task TypeAsync(string text) => SendAsync(_bale.Text(Manager, text));

    /// <summary>Presses a button of the form being written.</summary>
    private async Task AnswerAsync(string answer, long chat = Manager)
    {
        var form = await _host.WithDbAsync(db => db.Conversations.Where(c => c.ChatId == chat).Select(c => c.FormUpdateId).SingleAsync(_token));
        await PressAsync(chat, $"v:{form}:{answer}");
    }

    private async Task SendAsync(string update)
    {
        await using var scope = _host.Factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<PlatformBot>().HandleAsync(Messenger.Bale, _bale.Parse(update)!, _token);
    }

    private OutgoingMessage Sent() => Assert.Single(_bale.TakeFor(Manager));

    private OutgoingMessage Edited()
    {
        var message = Assert.Single(_bale.Edited).Message;
        _bale.Edited.Clear();
        return message;
    }

    private static List<Choice> Buttons(OutgoingMessage message) => [.. Assert.IsType<ChoiceKeyboard>(message.Keyboard).Rows.SelectMany(r => r)];

    private Task<List<string>> NoticesAsync(long chat) =>
        _host.WithDbAsync(db => db.OutboundMessages.AsNoTracking().Where(m => m.ChatId == chat).OrderBy(m => m.Id).Select(m => m.Text!).ToListAsync(_token));
}
