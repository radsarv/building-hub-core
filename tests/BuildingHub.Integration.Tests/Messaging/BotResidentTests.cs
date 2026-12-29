using System.Globalization;
using BuildingHub.Application.Messaging;
using BuildingHub.Contracts.Charges;
using BuildingHub.Contracts.Messaging;
using BuildingHub.Contracts.Payments;
using BuildingHub.Contracts.People;
using BuildingHub.Contracts.Rules;
using BuildingHub.Domain.Common;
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
/// What owners and residents do in the bot (R-0021 FR-8, FR-11; M4B step B.4): balance and debts, payment claims with
/// their receipt, rules and totals, notices and the settings of the chat, each only within their own data (NFR-1). The bot runs
/// on the real use cases and database; only the messenger is a fake. Runs on both engines. Synthetic data only.
/// </summary>
public sealed class BotResidentTests(DatabaseFixture database) : IAsyncLifetime
{
    private const long Resident = 7_000_801;
    private const long Neighbour = 7_000_802;

    private static readonly BotText Say = BotText.For(null);

    private readonly CancellationToken _token = TestContext.Current.CancellationToken;
    private readonly FakeMessenger _bale = new();
    private AppHost _host = null!;
    private ApiClient _manager = null!;
    private ApiClient _payer = null!;
    private long _tenant;
    private long _party;
    private long _tenure;
    private Home _other = null!;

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
        await SetupData.RunAsync(_host);
        await SetupData.StartBooksAsync(_host, First1403);
        await SetupData.AddBankAccountAsync(_host, First1403);
        _manager = await ManagerAsync(_host);
        var home = await HomeAsync(_manager, "1", lived: false);
        _party = await PersonAsync(_manager, "Sample Resident", "09120000801");
        _tenure = await TenureAsync(_manager, Residency(home.Id, First1403, null, _party));
        await _manager.PostOkAsync<HeadcountItem>(PeopleRoot + "/headcounts", new CreateHeadcountRequest(home.Id, First1403, null, 1));
        _other = await HomeAsync(_manager, "2");
        _payer = await PayerAsync(_host, _party, "09120000801");
        _tenant = await _host.WithDbAsync(db => db.Buildings.Select(b => b.TenantId).SingleAsync(_token));
        await ChatAsync(Resident, "+989120000801");
    }

    public async ValueTask DisposeAsync()
    {
        _payer.Dispose();
        _manager.Dispose();
        await _host.DisposeAsync();
    }

    [Fact]
    [Trait("Requirement", "R-0021.FR-8")]
    public async Task An_apartment_shows_its_balance_and_open_debts_and_never_a_bank_number()
    {
        await IssueWaterAsync(3_000_000);
        await PressAsync(Resident, "h");
        var listed = Assert.Single(_bale.TakeFor(Resident));
        var button = Assert.Single(Buttons(listed));
        Assert.Equal(Apartment(_tenure), button.Data);

        await PressAsync(Resident, button.Data!);
        var card = Edited();
        Assert.Contains(Say.Format("Owed", Say.Rials(1_500_000)), card.Text, StringComparison.Ordinal);
        Assert.Contains("• Azar: " + Say.Rials(1_500_000), card.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(Say["Credit"].Split('{')[0], card.Text, StringComparison.Ordinal);
        Assert.Contains(Buttons(card), b => b.Url == new Uri("https://hub.example/sample-tower/my-home/pay"));
        var numbers = await _host.WithDbAsync(db => db.MoneyAccountNumbers.Select(n => n.Value).ToListAsync(_token));
        Assert.NotEmpty(numbers);
        Assert.All(numbers, n => Assert.DoesNotContain(n, card.Text, StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Requirement", "R-0021.NFR-1")]
    public async Task Buttons_with_somebody_elses_data_show_nothing()
    {
        await IssueWaterAsync(3_000_000);
        var stranger = await StrangerAsync(Neighbour, "+989120000802");
        foreach (var data in new[] { Apartment(_other.Resident), Apartment(_other.Owner), $"c:{_tenant}:{_other.Resident}", $"b:{_tenant + 999}", $"h:{_tenant + 999}:{_tenure}" })
        {
            await PressAsync(Resident, data);
            Assert.Equal(Say["NotAvailable"], Edited().Text);
        }

        await PressAsync(Resident, $"l:{_tenant}:{_other.Resident}:1");
        Assert.Equal(Say["NoClaims"], Edited().Text);

        // Someone who belongs to no building gets nothing of this one.
        foreach (var data in new[] { Apartment(_tenure), $"l:{_tenant}:{_tenure}:1", $"c:{_tenant}:{_tenure}", $"b:{_tenant}", $"u:{_tenant}:1", $"x:{_tenant}:1:1", $"o:{_tenant}" })
        {
            await PressAsync(Neighbour, data);
            Assert.Equal(Say["NotAvailable"], Edited().Text);
        }

        await PressAsync(Neighbour, "b");
        Assert.Equal(Say["NoBuildings"], Assert.Single(_bale.TakeFor(Neighbour)).Text);
        Assert.NotEqual(0, stranger);
        Assert.False(await _host.WithDbAsync(db => db.PaymentClaims.AnyAsync(_token)));
    }

    [Fact]
    [Trait("Requirement", "R-0021.FR-8")]
    [Trait("Requirement", "R-0021.FR-11")]
    public async Task A_payment_is_told_step_by_step_with_a_photo_and_sent_once()
    {
        await IssueWaterAsync(3_000_000);
        await ForgetNoticesAsync();
        _bale.Files["photo-1"] = SampleImages.PhotoWithLocation();
        _bale.Files["photo-2"] = SampleImages.Encode(SKEncodedImageFormat.Png);

        await PressAsync(Resident, $"c:{_tenant}:{_tenure}");
        var asked = Edited();
        Assert.Contains(Say["AskAmount.Claim"], asked.Text, StringComparison.Ordinal);
        Assert.Contains(Buttons(asked), b => b.Text == Say.Rials(1_500_000));
        await TypeAsync("۱٬۲۰۰٬۰۰۰");
        Assert.Contains(Say.Rials(1_200_000), Sent().Text, StringComparison.Ordinal);
        await AnswerAsync("y");
        Assert.Equal(Say["AskClaimMethod"], Edited().Text);
        await AnswerAsync("m1");
        Assert.Equal(Say["AskReceipt"], Edited().Text);
        await SendAsync(_bale.Photo(Resident, "photo-1", "Sample bank", "album-1"));
        var answers = _bale.TakeFor(Resident);
        Assert.Equal(Say["ReceiptReceived"], answers[0].Text);
        Assert.Contains("1405/09/29", answers[1].Text, StringComparison.Ordinal);
        await SendAsync(_bale.Photo(Resident, "photo-2", null, "album-1"));
        Assert.Equal(Say["ReceiptAlreadyKept"], Sent().Text);

        var send = Buttons(answers[1])[0].Data!;
        await PressAsync(Resident, send);
        Assert.StartsWith(Say["ClaimSent"], Edited().Text, StringComparison.Ordinal);
        await PressAsync(Resident, send);
        Assert.Equal(Say["ClaimClosed"], Edited().Text);

        var claim = Assert.Single((await _payer.GetOkAsync<Contracts.Common.PagedList<OwnClaim>>(Own + "/claims")).Items);
        Assert.Equal((1_200_000, new DateOnly(2026, 12, 20), PaymentMethod.Card, "Sample bank"), (claim.Amount, claim.PaidOn, claim.Method, claim.ReceiptText));
        Assert.NotNull(claim.Receipt);
        Assert.True(await _host.WithDbAsync(db => db.AuditEvents.AnyAsync(e => e.Action == "payments.claim_sent" && e.Channel == Domain.Audit.AuditChannel.Bale, _token)));

        // The manager corrects it: the sender is told, and the list says so with the reason.
        await _manager.PostOkAsync<ClaimDetails>($"{Claims}/{claim.Id}/approve", new ApproveClaimRequest(1_000_000, "Bank shows less"), Guid.NewGuid());
        var notice = Assert.Single(await NoticesAsync(Resident));
        Assert.Contains(Say.Rials(1_000_000), notice, StringComparison.Ordinal);
        Assert.Contains("Bank shows less", notice, StringComparison.Ordinal);
        await PressAsync(Resident, $"l:{_tenant}:{_tenure}:1");
        var list = Edited().Text;
        Assert.Contains(Say.Format("ClaimState.Corrected", Say.Rials(1_000_000)), list, StringComparison.Ordinal);
        Assert.Contains("Bank shows less", list, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Wrong_answers_are_asked_again_and_old_buttons_do_nothing()
    {
        await PressAsync(Resident, $"c:{_tenant}:{_tenure}");
        Edited();
        var old = await ClaimIdAsync();
        foreach (var amount in new[] { "0", "-5", "12.5", "much", "99999999999999999999" })
        {
            await TypeAsync(amount);
            Assert.StartsWith(Say["ClaimAmountInvalid"], Sent().Text, StringComparison.Ordinal);
        }

        await TypeAsync("500,000");
        Sent();
        foreach (var (day, answer) in new[] { ("1405/13/01", Say["ClaimDateInvalid"]), ("1405/10/01", Say["ClaimDateFuture"]), ("1402/12/29", Say.Format("ClaimDateTooEarly", "1403/01/01")) })
        {
            await TypeAsync(day);
            Assert.StartsWith(answer, Sent().Text, StringComparison.Ordinal);
        }

        await TypeAsync("1405/09/01");
        Sent();
        await AnswerAsync("m0");
        Edited();

        // A receipt that is no picture and no PDF, and one over the building's limit.
        _bale.Files["text"] = "plain text"u8.ToArray();
        await SendAsync(_bale.Document(Resident, "text", "receipt.txt"));
        Assert.StartsWith(Say["ReceiptUnreadable"], _bale.TakeFor(Resident)[1].Text, StringComparison.Ordinal);
        await SendAsync(_bale.Document(Resident, "missing", "receipt.pdf"));
        Assert.StartsWith(Say["ReceiptNotDownloaded"], _bale.TakeFor(Resident)[1].Text, StringComparison.Ordinal);
        _bale.Files["large"] = [.. SampleImages.Pdf(), .. new byte[600 * 1024]];
        await SendAsync(_bale.Document(Resident, "large", "receipt.pdf"));
        Assert.StartsWith(Say.Format("ReceiptTooLarge", "512"), _bale.TakeFor(Resident)[1].Text, StringComparison.Ordinal);

        // Starting again leaves the first claim behind; its buttons do nothing.
        await PressAsync(Resident, $"c:{_tenant}:{_tenure}");
        Edited();
        await PressAsync(Resident, $"v:{old}:500000");
        Assert.Equal(Say["ClaimClosed"], Edited().Text);
        await AnswerAsync("x");
        Assert.Equal(Say["ClaimCancelled"], Edited().Text);
        await SendAsync(_bale.Document(Resident, "text", "receipt.txt"));
        Assert.Equal(Say["FileOutsideClaim"], Sent().Text);
        Assert.False(await _host.WithDbAsync(db => db.PaymentClaims.AnyAsync(_token)));
    }

    [Fact]
    public async Task A_payment_with_the_banks_message_is_rejected_with_its_reason()
    {
        await ClaimWithTextAsync("Transfer 700,000 rials");
        var claim = Assert.Single((await _payer.GetOkAsync<Contracts.Common.PagedList<OwnClaim>>(Own + "/claims")).Items);
        Assert.Equal((700_000, Today, PaymentMethod.BankTransfer, "Transfer 700,000 rials", null), (claim.Amount, claim.PaidOn, claim.Method, claim.ReceiptText, claim.Receipt));

        await _manager.PostOkAsync<ClaimDetails>($"{Claims}/{claim.Id}/reject", new RejectClaimRequest("Not in the bank"), Guid.NewGuid());

        Assert.Contains("Not in the bank", Assert.Single(await NoticesAsync(Resident)), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Requirement", "R-0021.FR-11")]
    public async Task A_charge_is_told_once_per_person_unless_the_chat_turned_notices_off()
    {
        // The same person has apartment 3 too.
        var third = await HomeAsync(_manager, "3", lived: false);
        await MoveInAsync(third);
        await IssueWaterAsync(3_000_000);
        var notice = Assert.Single(await NoticesAsync(Resident));
        Assert.Equal(2, notice.Split("• ").Length - 1);
        Assert.Contains("Sample Tower", notice, StringComparison.Ordinal);

        await ForgetNoticesAsync();
        var link = Assert.Single((await _payer.GetOkAsync<AccountMessengersResponse>("access/account/messengers")).Messengers);
        Assert.True(link.Notices);
        await PressAsync(Resident, "t:off");
        Assert.Equal(Say["SettingsNoticesOff"], Edited().Text);
        Assert.False(Assert.Single((await _payer.GetOkAsync<AccountMessengersResponse>("access/account/messengers")).Messengers).Notices);
        await IssueAsync(_manager, new SaveChargeLine(await CategoryAsync(_manager, "Water"), 900, Settings: Split(SplitMethod.Equal)));
        Assert.Empty(await NoticesAsync(Resident));

        // The site turns them on again, for one's own chats only.
        Assert.True(Assert.Single((await _payer.PostOkAsync<AccountMessengersResponse>($"access/account/messengers/{link.Id}/notices", new ChooseNoticesRequest(true))).Messengers).Notices);
        await ApiClient.AssertProblemAsync(
            await _manager.PostAsync($"access/account/messengers/{link.Id}/notices", new ChooseNoticesRequest(false)), System.Net.HttpStatusCode.NotFound, "http.not_found");
    }

    [Fact]
    [Trait("Requirement", "R-0021.FR-8")]
    public async Task The_language_chosen_in_the_chat_is_the_one_of_the_account_and_its_notices()
    {
        await PressAsync(Resident, "t:en");
        var english = BotText.For("en");
        Assert.Equal(english["SettingsNoticesOn"], Edited().Text);
        await PressAsync(Resident, "m");
        Assert.Equal(english["Menu"], Sent().Text);

        await IssueWaterAsync(3_000_000);

        Assert.StartsWith("New charge in Sample Tower: Azar", Assert.Single(await NoticesAsync(Resident)), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Requirement", "R-0021.FR-8")]
    public async Task Members_read_the_rules_and_the_totals_without_any_persons_debts()
    {
        await RecordAsync(_manager, await NewExpenseAsync(_manager, 250_000));
        await IssueWaterAsync(3_000_000);
        await PressAsync(Resident, "b");
        Assert.Equal($"b:{_tenant}", Assert.Single(Buttons(Sent())).Data);
        await PressAsync(Resident, $"b:{_tenant}");
        Assert.Equal([$"u:{_tenant}:1", $"o:{_tenant}"], Buttons(Edited()).Select(b => b.Data));

        await PressAsync(Resident, $"u:{_tenant}:1");
        Assert.Equal(Say["NoRules"], Edited().Text);

        await PressAsync(Resident, $"o:{_tenant}");
        var totals = Edited().Text;
        Assert.Contains(Say.Format("SpentTitle", "1405"), totals, StringComparison.Ordinal);
        Assert.Contains(Say.Rials(250_000), totals, StringComparison.Ordinal);
        Assert.DoesNotContain(RialText.Format(1_500_000), totals, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Requirement", "R-0021.NFR-1")]
    public async Task One_who_left_keeps_reading_their_own_and_a_read_only_building_takes_no_claim()
    {
        await IssueWaterAsync(3_000_000);
        await EndAsync(_manager, _tenure, Today.AddDays(-1));
        await PressAsync(Resident, "h");
        Assert.Contains(Say.Format("ApartmentLeftLine", "Sample Tower", "1", Say["Role.Resident"], "1405/09/29"), Sent().Text, StringComparison.Ordinal);
        await PressAsync(Resident, Apartment(_tenure));
        Assert.Contains(Say.Rials(1_500_000), Edited().Text, StringComparison.Ordinal);

        await _host.WithDbAsync(async db =>
        {
            var tenant = await db.Tenants.SingleAsync(t => t.Id == _tenant, _token);
            Assert.True(tenant.Suspend("Unpaid", 7, _host.Clock.GetUtcNow()).IsSuccess);
            return await db.SaveChangesAsync(_token);
        });
        await PressAsync(Resident, Apartment(_tenure));
        Assert.DoesNotContain(Buttons(Edited()), b => b.Text == Say["TellPayment"]);
        await PressAsync(Resident, $"c:{_tenant}:{_tenure}");
        Assert.Equal(Say["BuildingReadOnly"], Edited().Text);

        // Once the read-only days are over, the building is closed to its members in the bot too.
        _host.Clock.Advance(TimeSpan.FromDays(8));
        await PressAsync(Resident, Apartment(_tenure));
        Assert.Equal(Say["NotAvailable"], Edited().Text);
    }

    private string Apartment(long tenure) => $"h:{_tenant}:{tenure}";

    private async Task IssueWaterAsync(long rials) =>
        await IssueAsync(_manager, new SaveChargeLine(await CategoryAsync(_manager, "Water"), rials, Settings: Split(SplitMethod.Equal)));

    /// <summary>Makes the resident of apartment 1 the resident of <paramref name="home"/> too.</summary>
    private async Task MoveInAsync(Home home)
    {
        await TenureAsync(_manager, Residency(home.Id, First1403, null, _party));
        await _manager.PostOkAsync<HeadcountItem>(PeopleRoot + "/headcounts", new CreateHeadcountRequest(home.Id, First1403, null, 1));
    }

    private async Task ClaimWithTextAsync(string receipt)
    {
        await PressAsync(Resident, $"c:{_tenant}:{_tenure}");
        await TypeAsync("700000");
        await AnswerAsync("t");
        await AnswerAsync("m0");
        await TypeAsync(receipt);
        await AnswerAsync("s");
        Assert.StartsWith(Say["ClaimSent"], _bale.Edited.Last().Message.Text, StringComparison.Ordinal);
    }

    /// <summary>Links the chat of the person who holds <paramref name="mobile"/>, as sharing the contact does.</summary>
    private Task<int> ChatAsync(long sender, string mobile) => _host.WithDbAsync(async db =>
    {
        var person = await db.VerifiedPersons.SingleAsync(p => p.Mobile == mobile, _token);
        db.MessengerAccounts.Add(MessengerAccount.Link(Messenger.Bale, sender, sender, person.Id, mobile, _host.Clock.GetUtcNow()));
        return await db.SaveChangesAsync(_token);
    });

    /// <summary>A verified person with an account and a chat, and no building.</summary>
    private async Task<long> StrangerAsync(long sender, string mobile)
    {
        await SendAsync(_bale.Contact(sender, mobile, sender));
        await SendAsync(_bale.Text(sender, "Sample"));
        await SendAsync(_bale.Text(sender, "Stranger"));
        _bale.TakeFor(sender);
        return await _host.WithDbAsync(db => db.VerifiedPersons.Where(p => p.Mobile == mobile).Select(p => p.Id).SingleAsync(_token));
    }

    private Task PressAsync(long sender, string data) => SendAsync(_bale.Callback(sender, data));

    private Task TypeAsync(string text) => SendAsync(_bale.Text(Resident, text));

    /// <summary>Presses a button of the claim being written.</summary>
    private async Task AnswerAsync(string answer) => await PressAsync(Resident, $"v:{await ClaimIdAsync()}:{answer}");

    private async Task<string> ClaimIdAsync() => (await _host.WithDbAsync(
        db => db.Conversations.Where(c => c.ChatId == Resident).Select(c => c.FormUpdateId).SingleAsync(_token)))!.Value.ToString(CultureInfo.InvariantCulture);

    private async Task SendAsync(string update)
    {
        await using var scope = _host.Factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<PlatformBot>().HandleAsync(Messenger.Bale, _bale.Parse(update)!, _token);
    }

    private OutgoingMessage Sent() => Assert.Single(_bale.TakeFor(Resident));

    private OutgoingMessage Edited()
    {
        var message = Assert.Single(_bale.Edited).Message;
        _bale.Edited.Clear();
        return message;
    }

    private static List<Choice> Buttons(OutgoingMessage message) => [.. Assert.IsType<ChoiceKeyboard>(message.Keyboard).Rows.SelectMany(r => r)];

    private Task<List<string>> NoticesAsync(long chat) =>
        _host.WithDbAsync(db => db.OutboundMessages.AsNoTracking().Where(m => m.ChatId == chat).OrderBy(m => m.Id).Select(m => m.Text!).ToListAsync(_token));

    private Task<int> ForgetNoticesAsync() => _host.WithDbAsync(db => db.OutboundMessages.ExecuteDeleteAsync(_token));
}
