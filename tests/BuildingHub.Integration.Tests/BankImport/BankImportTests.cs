using System.Net;
using System.Text;
using BuildingHub.Contracts.BankImport;
using BuildingHub.Contracts.Common;
using BuildingHub.Contracts.People;
using BuildingHub.Domain.Access;
using BuildingHub.Domain.Treasury;
using BuildingHub.Integration.Tests.Access;
using BuildingHub.Integration.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using static BuildingHub.Integration.Tests.Ledger.LedgerData;
using static BuildingHub.Integration.Tests.People.PeopleData;
using BankNumberKind = BuildingHub.Domain.People.BankNumberKind;

namespace BuildingHub.Integration.Tests.BankImport;

/// <summary>Messages, statements and typed transactions of the bank account (R-0013), on the anonymised samples of
/// <c>tests/Fixtures</c>.</summary>
public sealed class BankImportTests(DatabaseFixture database) : IAsyncLifetime
{
    private const string Bank = "buildings/sample-tower/bankimport";
    private const string Messages = Bank + "/messages";
    private const string Statements = Bank + "/statements";
    private const string Transactions = Bank + "/transactions";

    /// <summary>19 Mehr 1403, the first day of the sample statement, and the balance before its first row.</summary>
    private static readonly DateOnly FirstDay = new(2024, 10, 10);
    private const long Opening = 36_900_300;

    /// <summary>The second row of the sample statement as a message.</summary>
    private const string SecondRow = "حساب1234567890\nواریز500,000\nمانده34,900,000\n03/07/20-11:21";

    private AppHost _host = null!;
    private ApiClient _manager = null!;

    public async ValueTask InitializeAsync()
    {
        _host = await StartAsync(database, bankAccount: false);
        _manager = await ManagerAsync(_host);
    }

    public async ValueTask DisposeAsync()
    {
        _manager.Dispose();
        await _host.DisposeAsync();
    }

    [Fact]
    [Trait("AC", "R-0013.AC-2")]
    [Trait("AC", "R-0013.AC-4")]
    [Trait("AC", "R-0013.AC-6")]
    public async Task A_statement_is_checked_then_imported_once_and_nothing_is_posted()
    {
        await MellatAsync(FirstDay, Opening);
        var file = await SampleAsync("mellat-statement-sample.csv");
        var entries = await _host.WithDbAsync(db => db.JournalEntries.CountAsync());

        var check = await UploadAsync(file, "/check");
        Assert.Equal((false, null, 55, 55, 0, 0), (check.Saved, check.ImportId, check.Rows, check.New, check.AlreadyThere, check.BeforeAccount));
        Assert.Equal([13, 19, 26, 27, 28, 55], check.Gaps.Select(g => g.Row));
        Assert.Equal((44_339_000, 24_506_000, -19_833_000), (check.Gaps[0].ExpectedBalance, check.Gaps[0].FoundBalance, check.Gaps[0].Change));
        Assert.False(check.MayBeOtherAccount);
        Assert.Empty(check.Findings);
        Assert.Equal((FirstDay, "7890", true), (check.From, check.Account.Last4, check.Account.CanRead));
        Assert.Equal(0, (await ListAsync()).Total);

        var saved = await UploadAsync(file);
        Assert.Equal((true, 55), (saved.Saved, saved.New));
        var overview = await OverviewAsync(_manager);
        Assert.Equal((55, check.To, null, 6), (overview.ToReview, overview.StatementsTo, overview.MessagesTo, overview.Gaps.Count));
        Assert.Equal((saved.ImportId, 55), (overview.LastImport!.Id, overview.LastImport.Added));

        // The latest first, with what the bank told.
        var list = await ListAsync();
        Assert.Equal((31_100_000, BankDirection.Withdrawal, "6104333772964165", "167549"), (list.Items[0].Balance, list.Items[0].Direction, list.Items[0].Counterparty, list.Items[0].SerialNumber));

        var again = await UploadAsync(file);
        Assert.Equal((true, null, 0, 55, 0), (again.Saved, again.ImportId, again.New, again.AlreadyThere, again.Completed));
        Assert.Equal((55, entries), (await CountAsync(), await _host.WithDbAsync(db => db.JournalEntries.CountAsync())));

        // The trail keeps everything, so it gets no text of the bank (R-0029 FR-9).
        var trail = Assert.Single(await TrailAsync());
        Assert.Contains("\"added\":55", trail, StringComparison.Ordinal);
        Assert.DoesNotContain("6104333772964165", trail, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("AC", "R-0013.AC-5")]
    public async Task A_statement_completes_what_a_message_told_and_can_be_taken_back()
    {
        await MellatAsync(FirstDay, Opening);
        Assert.Equal(1, (await PasteAsync(SecondRow)).New);
        var message = Assert.Single((await ListAsync()).Items);
        Assert.Equal((BankTransactionSource.Message, null, null), (message.Source, message.Counterparty, message.Description));

        var file = await SampleAsync("mellat-statement-sample.csv");
        var saved = await UploadAsync(file);
        Assert.Equal((54, 1, 1), (saved.New, saved.AlreadyThere, saved.Completed));
        var completed = (await ListAsync()).Items.Single(t => t.Id == message.Id);
        Assert.Equal((BankTransactionSource.Message, "6219869991764996", "321255"), (completed.Source, completed.Counterparty, completed.SerialNumber));

        // The same message again adds nothing and tells where it is from.
        Assert.Equal((BankMessageResult.AlreadyThere, BankTransactionSource.Message), Assert.Single((await PasteAsync(SecondRow)).Messages) is { } m ? (m.Result, m.Source) : default);

        // Only the last import is taken back; the message stays as it was.
        var later = await UploadAsync(Csv("51000000,0,100400,x,,1,0,1,x,10:00:00,1404/02/01,1"));
        Assert.Equal(1, later.New);
        await AssertRefusedAsync(await _manager.PostAsync($"{Statements}/{saved.ImportId}/take-back", null), HttpStatusCode.Conflict, "bank_import.not_last_import");
        await _manager.PostOkAsync<long>($"{Statements}/{later.ImportId}/take-back", null);
        await _manager.PostOkAsync<long>($"{Statements}/{saved.ImportId}/take-back", null);
        Assert.Equal(message, Assert.Single((await ListAsync()).Items));
        Assert.Null((await OverviewAsync(_manager)).LastImport);
        await AssertRefusedAsync(await _manager.PostAsync($"{Statements}/{saved.ImportId}/take-back", null), HttpStatusCode.NotFound, "http.not_found");

        // And the file can be imported again.
        Assert.Equal((54, 1), await UploadAsync(file) is { } s ? (s.New, s.Completed) : default);
    }

    [Fact]
    public async Task Two_imports_at_once_create_no_duplicate()
    {
        await MellatAsync(FirstDay, Opening);
        var file = await SampleAsync("mellat-statement-sample.csv");
        using var other = await ManagerAsync(_host);
        await other.GetSessionAsync();
        await _manager.GetSessionAsync();

        var (first, second, message) = (UploadAsync(file), UploadAsync(file, client: other), PasteAsync(SecondRow));
        await Task.WhenAll(first, second, message);
        Assert.Equal(55, await CountAsync());
        Assert.Equal(55, (await first).New + (await second).New + (await message).New);

        // The one that came second found everything there.
        Assert.Contains(0, new[] { (await first).New, (await second).New });
    }

    [Fact]
    [Trait("AC", "R-0013.AC-1")]
    [Trait("AC", "R-0013.AC-1b")]
    public async Task Pasted_messages_are_told_apart()
    {
        await MellatAsync(new DateOnly(2025, 1, 1), 28_740_000);
        var deposit = Encoding.UTF8.GetString(await SampleAsync("sms-deposit.txt"));
        var withdrawal = Encoding.UTF8.GetString(await SampleAsync("sms-withdrawal.txt"));
        var text = string.Join("\n\n", deposit, withdrawal, deposit, deposit.Replace("1234567890", "1234500000", StringComparison.Ordinal), SecondRow,
            deposit.Replace("03/11", "09/11", StringComparison.Ordinal), "مشتری گرامی، رمز پویای خود را به کسی ندهید.");

        var check = await _manager.PostOkAsync<BankMessagesResponse>(Messages + "/check", new BankMessagesRequest(text));
        Assert.Equal(
            [BankMessageResult.New, BankMessageResult.New, BankMessageResult.AlreadyThere, BankMessageResult.OtherAccount, BankMessageResult.BeforeAccount, BankMessageResult.Unreadable, BankMessageResult.Unreadable],
            check.Messages.Select(m => m.Result));
        Assert.Equal((new DateOnly(2025, 1, 27), new TimeOnly(9, 41), BankDirection.Deposit, 2_500_000L, 31_240_000L), (check.Messages[0].Date, check.Messages[0].Time, check.Messages[0].Direction, check.Messages[0].Amount, check.Messages[0].Balance));
        Assert.Equal(("0000", "مشتری"), (check.Messages[3].AccountLast4, check.Messages[6].Text![..5]));

        // 31,240,000 − 4,350,000 = 26,890,000: the two follow each other and the opening balance.
        Assert.Equal((false, 2, 0), (check.Saved, check.New, check.Gaps.Count));
        Assert.Equal(0, (await ListAsync()).Total);
        Assert.Equal(2, (await PasteAsync(text)).New);
        Assert.Equal((2, 0), ((await ListAsync()).Total, (await PasteAsync(text)).New));
        Assert.Equal(new DateOnly(2025, 1, 31), (await OverviewAsync(_manager)).MessagesTo);

        // A message that shows that one before it is missing.
        var gap = Assert.Single((await PasteAsync("حساب01234567890 واریز100 مانده27,000,100 03/11/13-08:00")).Gaps);
        Assert.Equal((26_890_000, 27_000_000, 110_000), (gap.ExpectedBalance, gap.FoundBalance, gap.Change));

        await AssertFieldsAsync(await _manager.PostAsync(Messages, new BankMessagesRequest(" ")), "text: validation.required");
        await AssertFieldsAsync(await _manager.PostAsync(Messages, new BankMessagesRequest(new string('x', 20_001))), "text: validation.too_long");
    }

    [Fact]
    public async Task A_transaction_typed_by_hand_fits_or_is_accepted_and_can_be_deleted()
    {
        await MellatAsync(FirstDay, 1_000);
        var typed = new AddBankTransactionRequest(FirstDay, new TimeOnly(13, 10), BankDirection.Withdrawal, 200, 900, "6037 9912 3456 7890", "آسانسور");
        var refused = await AddAsync(typed);
        Assert.Null(refused.Transaction);
        Assert.Equal((null, 1_000, 1_100), Assert.Single(refused.Gaps) is { } g ? (g.Earlier, g.ExpectedBalance, g.FoundBalance) : default);
        Assert.Equal(0, await CountAsync());

        var fits = (await AddAsync(typed with { Balance = 800 })).Transaction!;
        Assert.Equal((BankTransactionSource.Manual, "6037991234567890", "آسانسور"), (fits.Source, fits.Counterparty, fits.Description));
        await AssertRefusedAsync(await _manager.PostAsync(Transactions, typed with { Balance = 800 }), HttpStatusCode.Conflict, "bank_import.already_there");
        Assert.NotNull((await AddAsync(typed with { AcceptGaps = true })).Transaction);

        await AssertFieldsAsync(
            await _manager.PostAsync(Transactions, typed with { Date = FirstDay.AddDays(-1), Amount = 0, Counterparty = "12" }),
            "date: validation.out_of_range", "amount: validation.out_of_range", "counterparty: validation.invalid_format");
        await AssertFieldsAsync(await _manager.PostAsync(Transactions, typed with { Date = Today.AddDays(1) }), "date: validation.out_of_range");

        // A statement does not replace what was typed, and what the bank told is not deleted.
        var import = await UploadAsync(Csv("800,0,200,bank text,,1,0,1,x,13:10:20,1403/07/19,1", "850,50,0,bank text,,2,0,1,x,14:00:00,1403/07/19,2"));
        Assert.Equal((1, 1, 0), (import.New, import.AlreadyThere, import.Completed));
        await _manager.PostOkAsync<long>($"{Transactions}/{fits.Id}/delete", null);
        var bank = (await ListAsync()).Items.Single(t => t.Source == BankTransactionSource.Statement);
        await AssertRefusedAsync(await _manager.PostAsync($"{Transactions}/{bank.Id}/delete", null), HttpStatusCode.Conflict, "bank_import.not_manual");
        await AssertRefusedAsync(await _manager.PostAsync($"{Transactions}/{fits.Id}/delete", null), HttpStatusCode.NotFound, "http.not_found");
        Assert.All(await TrailAsync(), t => Assert.DoesNotContain("6037991234567890", t, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_file_says_what_is_wrong_with_it()
    {
        await MellatAsync(FirstDay, Opening);
        var odd = await UploadAsync(Csv("1000,100,0,x,,1,0,1,x,10:00:00,1403/07/18,1", "?,100,0,x,,1,0,1,x,10:00:00,1403/07/20,2", "1100,100,0,x,,1,0,1,x,10:00:00,1403/07/20,3", "1200,100,0,x,,1,0,1,x,10:00:00,1409/07/20,4"), "/check");
        Assert.Equal((4, 1, 1, true), (odd.Rows, odd.New, odd.BeforeAccount, odd.MayBeOtherAccount));
        Assert.Equal([(2, "bank_import.row_unreadable", true), (4, "validation.out_of_range", true)], odd.Findings.Select(f => (f.Row, f.Code, f.IsError)));
        Assert.Equal((Opening, 1_000), Assert.Single(odd.Gaps) is { } g ? (g.ExpectedBalance, g.FoundBalance) : default);

        await AssertFieldsAsync(
            await _manager.UploadAsync(Encoding.UTF8.GetBytes("مانده,شرح\n1,a"), "a.csv", path: Statements),
            "credit: bank_import.column_missing", "debit: bank_import.column_missing", "date: bank_import.column_missing", "time: bank_import.column_missing");
        await AssertRefusedAsync(await _manager.UploadAsync([0xFF, 0xD8, 0xFF, 0xC3, 0x28], "a.csv", path: Statements), HttpStatusCode.BadRequest, "bank_import.statement_unreadable");
        await AssertRefusedAsync(await _manager.UploadAsync([.. "PK"u8, 1, 2], "a.xlsx", path: Statements), HttpStatusCode.BadRequest, "bank_import.statement_unreadable");
        Assert.Equal(0, await CountAsync());
    }

    [Fact]
    public async Task Without_an_account_or_a_template_the_answer_says_so()
    {
        Assert.Null((await OverviewAsync(_manager)).Account);
        await AssertRefusedAsync(await _manager.PostAsync(Messages, new BankMessagesRequest(SecondRow)), HttpStatusCode.Conflict, "treasury.bank_account_required");

        // Another bank: by hand only.
        await SetupData.AddBankAccountAsync(_host, FirstDay);
        Assert.False((await OverviewAsync(_manager)).Account!.CanRead);
        await AssertRefusedAsync(await _manager.PostAsync(Messages, new BankMessagesRequest(SecondRow)), HttpStatusCode.Conflict, "bank_import.bank_not_supported");
        await AssertRefusedAsync(await _manager.UploadAsync(Csv(), "a.csv", path: Statements), HttpStatusCode.Conflict, "bank_import.bank_not_supported");
        Assert.NotNull((await AddAsync(new AddBankTransactionRequest(Today, new TimeOnly(8, 0), BankDirection.Deposit, 5, 5))).Transaction);
    }

    [Fact]
    public async Task Transactions_are_the_managers_and_the_auditor_sees_their_number()
    {
        await MellatAsync(FirstDay, Opening);
        await UploadAsync(await SampleAsync("mellat-statement-sample.csv"));
        var phone = StaffAccounts.NextPhone();
        var mina = await PersonAsync(_manager, "Mina Farzi", phone);
        await _manager.PostOkAsync<CreateTenureResponse>("buildings/sample-tower/people/tenures", Residency(await ApartmentAsync(_host, "7"), First1403, null, mina));
        await AccountForAsync(_host, mina, phone, StaffAccounts.Password);
        await StaffAccounts.CreateAsync(_host, "auditor", Role.Auditor);

        using var auditor = await StaffAccounts.SignInAsync(_host, "auditor", StaffAccounts.Password);
        var seen = await OverviewAsync(auditor);
        Assert.Equal((55, null, 6), (seen.ToReview, seen.LastImport, seen.Gaps.Count));
        Assert.Equal((52_500_000, 38_962_200), (seen.Deposits, seen.Withdrawals));

        using var admin = await StaffAccounts.SignInAsync(_host, "admin", SetupData.AdminPassword);
        using var resident = await StaffAccounts.SignInAsync(_host, phone, StaffAccounts.Password);
        foreach (var (client, paths) in new[] { (auditor, new[] { Transactions }), (admin, [Bank, Transactions]), (resident, [Bank, Transactions]) })
        {
            foreach (var path in paths)
            {
                using var read = await client.GetAsync(path);
                Assert.Equal(HttpStatusCode.Forbidden, read.StatusCode);
            }

            foreach (var path in new[] { Messages, Messages + "/check", Transactions, Transactions + "/1/delete", Statements + "/1/take-back" })
            {
                using var write = await client.PostAsync(path, new { });
                Assert.Equal(HttpStatusCode.Forbidden, write.StatusCode);
            }

            using var upload = await client.UploadAsync(Csv(), "a.csv", path: Statements);
            Assert.Equal(HttpStatusCode.Forbidden, upload.StatusCode);
        }

        // The day of a person's last transaction is part of them (R-0020).
        var identifiers = $"buildings/sample-tower/people/parties/{mina}/bank-identifiers";
        var card = Assert.Single(await _manager.PostOkAsync<List<BankIdentifierItem>>(identifiers, new AddBankIdentifierRequest("6219869991764996")));
        Assert.Equal(new DateOnly(2024, 11, 29), card.LastTransactionOn);
        Assert.Null(Assert.Single(await auditor.GetOkAsync<List<BankIdentifierItem>>(identifiers)).LastTransactionOn);

        // A payer's receipt fills in the claim (R-0010 FR-9); nothing of it is saved.
        var text = Encoding.UTF8.GetString(await SampleAsync("sms-withdrawal.txt"));
        const string Own = "buildings/sample-tower/payments/own/claims/read-receipt";
        const string Claims = "buildings/sample-tower/payments/claims/read-receipt";
        var expected = new ReadReceiptResponse(new DateOnly(2025, 1, 31), 4_350_000, BankDirection.Withdrawal, null);
        Assert.Equal(expected, await resident.PostOkAsync<ReadReceiptResponse>(Own, new ReadReceiptRequest($"{SecondRow}\n{text}")));
        Assert.Equal(expected, await _manager.PostOkAsync<ReadReceiptResponse>(Claims, new ReadReceiptRequest(text)));
        await AssertRefusedAsync(await resident.PostAsync(Own, new ReadReceiptRequest("رسید")), HttpStatusCode.BadRequest, "bank_import.message_unreadable");
        await AssertFieldsAsync(await resident.PostAsync(Own, new ReadReceiptRequest(null)), "text: validation.required");
        using var refused = await resident.PostAsync(Claims, new ReadReceiptRequest(text));
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal(55, await CountAsync());
    }

    private Task<int> MellatAsync(DateOnly from, long balance) => _host.WithDbAsync(async db =>
    {
        var bank = await db.Banks.SingleAsync(b => b.NameEn == "Bank Mellat");
        var account = MoneyAccount.OpenBank(
            MoneyAccount.Check(new BankAccountInput(bank.Id, "1234567890", null, null, ["Sample Holder"], null, null, 0, balance, balance), bank.MaxReserve).Value, from);
        db.MoneyAccounts.Add(account);
        await db.SaveChangesAsync();
        db.MoneyAccountNumbers.Add(MoneyAccountNumber.Of(account.Id, BankNumberKind.Account, "1234567890"));
        return await db.SaveChangesAsync();
    });

    /// <summary>A statement with the columns of the sample; a row is its cells with plain amounts.</summary>
    private static byte[] Csv(params string[] rows) => Encoding.UTF8.GetBytes(
        "مانده,مبلغ گردش بستانکار,مبلغ گردش بدهکار,شرح,واریز کننده/ ذیتفع,شماره سریال,شناسه واریز,کد حسابگری,شعبه,زمان,تاریخ,رديف\n" + string.Join('\n', rows));

    private static Task<byte[]> SampleAsync(string name) => File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", name), TestContext.Current.CancellationToken);

    private async Task<BankStatementResponse> UploadAsync(byte[] file, string step = "", ApiClient? client = null)
    {
        using var response = await (client ?? _manager).UploadAsync(file, "statement.csv", path: Statements + step);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.True(response.IsSuccessStatusCode, body);
        return System.Text.Json.JsonSerializer.Deserialize<BankStatementResponse>(body, System.Text.Json.JsonSerializerOptions.Web)!;
    }

    private Task<BankMessagesResponse> PasteAsync(string text) => _manager.PostOkAsync<BankMessagesResponse>(Messages, new BankMessagesRequest(text));

    private Task<AddBankTransactionResponse> AddAsync(AddBankTransactionRequest typed) => _manager.PostOkAsync<AddBankTransactionResponse>(Transactions, typed);

    private Task<PagedList<BankTransactionItem>> ListAsync() => _manager.GetOkAsync<PagedList<BankTransactionItem>>(Transactions + "?pageSize=200");

    private static Task<BankImportOverview> OverviewAsync(ApiClient client) => client.GetOkAsync<BankImportOverview>(Bank);

    private Task<int> CountAsync() => _host.WithDbAsync(db => db.BankTransactions.CountAsync());

    private Task<List<string>> TrailAsync() => _host.WithDbAsync(db => db.AuditEvents.Where(e => e.Action.StartsWith("bank_import.")).OrderBy(e => e.Id).Select(e => e.Changes!).ToListAsync());
}
