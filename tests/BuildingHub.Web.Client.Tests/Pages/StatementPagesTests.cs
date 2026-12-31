using System.Net;
using System.Text;
using BuildingHub.Contracts.Access;
using BuildingHub.Contracts.Common;
using BuildingHub.Contracts.Ledger;
using BuildingHub.Contracts.Payments;
using BuildingHub.Contracts.Reports;
using BuildingHub.Web.Client.Components;
using BuildingHub.Web.Client.Features.People;
using BuildingHub.Web.Client.Features.Reports;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using static BuildingHub.Web.Client.Tests.PaymentSamples;
using static BuildingHub.Web.Client.Tests.TreasurySamples;

namespace BuildingHub.Web.Client.Tests.Pages;

/// <summary>The statement of one owner or resident, and those of all of them (R-0014 FR-1, FR-2, FR-7; from
/// prototypes/m5/statement.html and statements.html). Synthetic data only.</summary>
public sealed class StatementPagesTests : FormTestContext
{
    private const string Statement = $"{InBuilding}reports/statements/11";
    private const string Batches = $"{InBuilding}reports/statement-batches";

    private static readonly TenureStatement Saras = new(
        Sara, Day, 3_000_000, new(2026, 11, 22), 500_000, new(2030, 1, 1), 40_000,
        [
            new(Azar, AzarFirst, AzarLast, new(2026, 11, 22), 5_000_000, 2_000_000, 0, 0, 3_000_000, null,
            [
                new(DebtKind.Charge, WaterCategory, FundCode.ResidentOperating, null, 4_800_000, 2_000_000, 0, 0, 2_800_000, new(5, "قاعده", "Water rule", 9, 2),
                    new(ByResidents, null, 60, 240, [new(AzarFirst, AzarLast, 2, false)], 0), "Bill of Azar"),
                new(DebtKind.Charge, new(3, "دیگر", "Other"), FundCode.ResidentOperating, null, 200_000, 0, 0, 0, 200_000, null, null, null),
            ]),
        ],
        [new(Dey, null, null, new(2030, 1, 1), 500_000, 0, 0, 0, 500_000, null, [])],
        [new(71, Day, PaymentMethod.BankTransfer, 2_040_000, 40_000, [Azar])],
        null);

    private static StatementBatchSummary Batch(StatementBatchState state, int made, bool files = false) => new(
        5, state, Moment, Day, null, false, 3, made, DateTimeOffset.UtcNow.AddDays(7), files, files ? 2_000_000 : null, files ? 500_000 : null);

    private IRenderedComponent<StatementPage> Open(long tenure = 11)
    {
        Open($"sample-tower/statements/{tenure}");
        return Render<StatementPage>(p => p.Add(c => c.TenureId, tenure));
    }

    private FakeApi WithStatement() => Api.WithOwn(SaraAccount).Json($"GET {Statement}", Saras);

    private void WithBatches(params StatementBatchSummary[] batches) => Api
        .Json($"GET {Batches}", new PagedList<StatementBatchSummary>(batches, 1, 10, batches.Length))
        .Json($"GET {Batches}/payers", new StatementBatchPayers(3, 2, 2, 1, 1));

    [Fact]
    [Trait("AC", "R-0014.AC-1")]
    public async Task A_statement_shows_the_rule_behind_every_line()
    {
        await SignInAsync(1, Role.Resident);
        WithStatement();

        var page = Open();
        var how = page.FindAll(".how .why").Select(w => w.TextContent).ToArray();

        Assert.Equal(2, how.Length);
        Assert.Contains("Rule “Water rule”, version 2", how[0], StringComparison.Ordinal);
        Assert.Contains("Bill of Azar", how[0], StringComparison.Ordinal);
        Assert.Contains("No rule, the manager's decision", how[1], StringComparison.Ordinal);
        Assert.Contains("href=\"sample-tower/my-home/ledger/11\"", page.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain("sample-tower/payments/71", page.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_payment_waiting_for_review_is_said_not_to_be_taken_off()
    {
        await SignInAsync(1, Role.Resident);
        WithStatement().WithOwnClaims(OwnWaiting, OwnRejected with { Id = 62 });

        var page = Open();

        Assert.Contains("waits for the manager's review", page.Markup, StringComparison.Ordinal);
        Assert.Contains("sample-tower/my-home/payments/61", page.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain("sample-tower/my-home/payments/62", page.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_manager_goes_from_a_statement_to_the_records()
    {
        await SignInAsync(1, Role.Manager);
        Api.Json($"GET {Statement}", Saras);

        var links = Open().FindAll("a").Select(a => a.GetAttribute("href")).ToArray();

        Assert.Contains("sample-tower/debts/11", links);
        Assert.Contains("sample-tower/payments/71", links);
        Assert.Contains("sample-tower/reports/tenures/11", links);
        Assert.DoesNotContain(Api.Requests, r => r.Path.Contains("payments/own", StringComparison.Ordinal));
    }

    [Fact]
    [Trait("AC", "R-0014.AC-4")]
    public async Task The_statement_of_someone_else_is_denied()
    {
        await SignInAsync(1, Role.Resident);
        Api.WithOwn(SaraAccount).Problem($"GET {InBuilding}reports/statements/41", HttpStatusCode.NotFound, "not_found");

        var page = Open(41);

        Assert.Contains("This statement is not yours", page.Markup, StringComparison.Ordinal);
        Assert.False(HasButton(page, "Share the picture"));
    }

    [Theory]
    [InlineData("shared", false)]
    [InlineData("cancelled", false)]
    [InlineData("downloaded", true)]
    public async Task The_picture_is_shared_or_downloaded(string outcome, bool told)
    {
        await SignInAsync(1, Role.Resident);
        WithStatement().On($"GET {Statement}?format=Png&language=en", _ => new(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) });
        var share = JSInterop.Setup<string>("buildingHub.share", _ => true);
        share.SetResult(outcome);
        var page = Open();

        await ClickAsync(page, "Share the picture");

        Assert.Equal(["statement-11-20261201.png", "image/png"], Assert.Single(share.Invocations).Arguments.Skip(1));
        Assert.Equal(told, page.Markup.Contains("the picture was downloaded", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_picture_that_was_not_made_can_be_tried_again()
    {
        await SignInAsync(1, Role.Resident);
        WithStatement().Problem($"GET {Statement}?format=Png&language=en", HttpStatusCode.InternalServerError, "unexpected");
        var page = Open();

        await ClickAsync(page, "Share the picture");

        Assert.Contains("The picture could not be made", page.Markup, StringComparison.Ordinal);
        Assert.True(HasButton(page, "Share the picture"));
    }

    [Fact]
    public async Task The_text_is_shown_to_copy()
    {
        await SignInAsync(1, Role.Resident);
        WithStatement().On($"GET {Statement}?format=Text&language=en", _ => new(HttpStatusCode.OK) { Content = new ByteArrayContent(Encoding.UTF8.GetBytes("صورت‌حساب نمونه")) });
        var page = Open();

        await ClickAsync(page, "Text");

        Assert.Equal("صورت‌حساب نمونه", page.Find("pre").TextContent);
    }

    [Fact]
    public async Task My_apartments_leads_to_the_statement()
    {
        await SignInAsync(1, Role.Resident);
        Api.WithOwn(SaraAccount);

        Assert.Contains("href=\"sample-tower/statements/11\"", Render<MyHomePage>().Markup, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("AC", "R-0014.AC-5")]
    public async Task The_statements_of_all_are_made_while_the_page_asks_how_far_they_are()
    {
        var clock = new ManualClock();
        Services.AddSingleton<TimeProvider>(clock);
        await SignInAsync(1, Role.Manager);
        WithBatches();
        Api.Json($"POST {Batches}", Batch(StatementBatchState.Running, 0));
        var page = Render<StatementsPage>();
        await page.InvokeAsync(() => page.FindComponent<RadioField<bool>>().Instance.ValueChanged.InvokeAsync(true));

        WithBatches(Batch(StatementBatchState.Running, 0));
        await ClickAsync(page, "Make them");
        Assert.Contains("\"onlyOwing\":true", Assert.Single(Api.Posts(Batches)).Body, StringComparison.Ordinal);
        Assert.Contains("0 of 3 made.", page.Markup, StringComparison.Ordinal);

        Api.Json($"GET {Batches}/5", Batch(StatementBatchState.Running, 2));
        clock.Tick();
        page.WaitForAssertion(() => Assert.Contains("2 of 3 made.", page.Markup, StringComparison.Ordinal));

        Api.Json($"GET {Batches}/5", Batch(StatementBatchState.Ready, 3, files: true));
        WithBatches(Batch(StatementBatchState.Ready, 3, files: true));
        clock.Tick();
        page.WaitForAssertion(() => Assert.Contains("Statements made: 3.", page.Markup, StringComparison.Ordinal));
        Assert.All(page.FindAll("a.button-link"), a => Assert.True(a.HasAttribute("download")));
    }

    [Fact]
    public async Task Work_that_stopped_halfway_can_be_continued()
    {
        await SignInAsync(1, Role.Manager);
        WithBatches(Batch(StatementBatchState.Failed, 1));
        Api.Json($"POST {Batches}/5/continue", Batch(StatementBatchState.Running, 1));
        var page = Render<StatementsPage>();
        Assert.Contains("The statements were not finished: 1 of 3.", page.Markup, StringComparison.Ordinal);

        WithBatches(Batch(StatementBatchState.Running, 1));
        await ClickAsync(page, "Continue");

        Assert.Contains("1 of 3 made.", page.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Deleted_files_are_not_offered()
    {
        await SignInAsync(1, Role.Manager);
        WithBatches(Batch(StatementBatchState.Ready, 3));

        var page = Render<StatementsPage>();

        Assert.Empty(page.FindAll("a.button-link"));
        Assert.Contains("Deleted", page.Find("tbody").TextContent, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(Role.Auditor)]
    [InlineData(Role.Resident)]
    public async Task Only_the_manager_makes_the_statements_of_all(Role role)
    {
        await SignInAsync(1, role);

        Assert.Contains("Not available to you", Render<StatementsPage>().Markup, StringComparison.Ordinal);
        Assert.DoesNotContain(Api.Requests, r => r.Path.Contains("statement-batches", StringComparison.Ordinal));
    }

    /// <summary>A clock whose timers run out when the test says so.</summary>
    private sealed class ManualClock : TimeProvider
    {
        private readonly List<ManualTimer> _timers = [];

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new ManualTimer(() => callback(state));
            lock (_timers)
            {
                _timers.Add(timer);
            }

            return timer;
        }

        /// <summary>Waits for the page to be waiting, then ends its wait.</summary>
        public void Tick()
        {
            Assert.True(SpinWait.SpinUntil(() => Waiting() is not null, TimeSpan.FromSeconds(5)));
            Waiting()!.Fire();
        }

        private ManualTimer? Waiting()
        {
            lock (_timers)
            {
                return _timers.Find(t => !t.Done);
            }
        }

        private sealed class ManualTimer(Action fire) : ITimer
        {
            public bool Done { get; private set; }

            public void Fire()
            {
                Done = true;
                fire();
            }

            public bool Change(TimeSpan dueTime, TimeSpan period) => true;

            public void Dispose() => Done = true;

            public ValueTask DisposeAsync()
            {
                Done = true;
                return ValueTask.CompletedTask;
            }
        }
    }
}
