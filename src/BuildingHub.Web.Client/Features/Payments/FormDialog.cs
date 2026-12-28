using BuildingHub.Web.Client.Api;
using BuildingHub.Web.Client.Formatting;
using BuildingHub.Web.Client.Resources;
using BuildingHub.Web.Client.Session;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Localization;

namespace BuildingHub.Web.Client.Features.Payments;

/// <summary>What a dialog did, in words, and another payer it concerns, such as the one who has the credit now.</summary>
public sealed record DialogResult(string Text, long? OtherTenureId = null);

/// <summary>A dialog that sends one financial request: it starts empty with a new idempotency key each time it opens, keeps
/// what was typed when it is refused, and tells the page when it is done.</summary>
public abstract class FormDialog : ComponentBase
{
    private bool _wasOpen;
    private Guid _key;

    [Inject] protected ApiClient Api { get; set; } = null!;

    [Inject] protected SessionState Session { get; set; } = null!;

    [Inject] protected IStringLocalizer<Strings> L { get; set; } = null!;

    [Parameter] public bool Open { get; set; }

    [Parameter] public EventCallback OnClose { get; set; }

    /// <summary>Called with what to tell the user after the request succeeded.</summary>
    [Parameter] public EventCallback<DialogResult> OnDone { get; set; }

    protected bool Busy { get; private set; }

    /// <summary>Whether the user tried to send, so empty fields are marked.</summary>
    protected bool Tried { get; private set; }

    protected ApiProblem? Problem { get; set; }

    protected DateOnly Today => DateText.Today(Session.Building?.TimeZone);

    protected override Task OnParametersSetAsync()
    {
        var opens = Open && !_wasOpen;
        _wasOpen = Open;
        if (!opens)
        {
            return Task.CompletedTask;
        }

        (Busy, Tried, Problem, _key) = (false, false, null, Guid.NewGuid());
        return OpenedAsync();
    }

    /// <summary>Clears the fields, and loads what the dialog shows.</summary>
    protected abstract Task OpenedAsync();

    protected string? Required(string? value, string field) => ProblemText.Required(Tried, value, L) ?? Refused(field);

    protected string? Required<T>(T? value, string field)
        where T : struct => ProblemText.Required(Tried, value, L) ?? Refused(field);

    /// <summary>The error of an amount that has to be more than zero and at most <paramref name="most"/>.</summary>
    protected string? AmountError(long? amount, long most, string tooMuch) => amount > most ? tooMuch
        : ProblemText.Required(Tried, amount, L) ?? (Tried && amount <= 0 ? L["Field.validation.must_be_positive"].Value : Refused("amount"));

    protected string? Refused(string field) => ProblemText.ForField(Problem, field, L);

    /// <summary>Sends once the fields are complete; <paramref name="done"/> words the result.</summary>
    protected async Task SendAsync<T>(bool complete, Func<Guid, Task<ApiResult<T>>> send, Func<T, DialogResult> done)
    {
        ArgumentNullException.ThrowIfNull(send);
        ArgumentNullException.ThrowIfNull(done);
        Tried = true;
        if (Busy || !complete)
        {
            return;
        }

        (Busy, Problem) = (true, null);
        var result = await send(_key);
        (Busy, Problem) = (false, result.Problem);
        if (result.Value is { } value)
        {
            await OnDone.InvokeAsync(done(value));
        }
    }
}
