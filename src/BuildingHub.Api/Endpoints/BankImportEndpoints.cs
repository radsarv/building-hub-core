using BuildingHub.Api.Access;
using BuildingHub.Application.BankImport;
using BuildingHub.Contracts.BankImport;
using BuildingHub.Contracts.Common;

namespace BuildingHub.Api.Endpoints;

/// <summary>Messages and statements of the bank (R-0013). Transactions that are not reviewed are the manager's only (R-0029 FR-9):
/// the auditor gets the overview, and the administrator nothing. Nothing here posts to the ledger, and the same content
/// sent twice adds nothing, so no idempotency key is needed.</summary>
internal static class BankImportEndpoints
{
    public static RouteGroupBuilder MapBankImportEndpoints(this RouteGroupBuilder building)
    {
        var bank = building.MapGroup("/bankimport").WithTags("Bank import");
        bank.MapGet("/", async (BankTransactions service, CancellationToken cancellationToken) => TypedResults.Ok(await service.GetOverviewAsync(cancellationToken)))
            .RequirePolicy(Policies.BankRead)
            .WithName("GetBankImportOverview")
            .ProducesProblem(StatusCodes.Status403Forbidden);

        var transactions = bank.MapGroup("/transactions");
        transactions.MapGet("/", async (int? page, int? pageSize, BankTransactions service, CancellationToken cancellationToken) =>
                Problems.From(await service.ListAsync(page, pageSize, cancellationToken)))
            .Manages<PagedList<BankTransactionItem>>("ListBankTransactions");
        transactions.MapPost("/", async (AddBankTransactionRequest request, BankTransactions service, CancellationToken cancellationToken) =>
                Problems.From(await service.AddAsync(request, cancellationToken)))
            .Manages<AddBankTransactionResponse>("AddBankTransaction")
            .ProducesProblem(StatusCodes.Status409Conflict);
        transactions.MapPost("/{id:long}/delete", async (long id, BankTransactions service, CancellationToken cancellationToken) =>
                Problems.From(await service.DeleteAsync(id, cancellationToken)))
            .Manages<long>("DeleteBankTransaction")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        var messages = bank.MapGroup("/messages");
        messages.MapPost("/check", async (BankMessagesRequest request, BankMessages service, CancellationToken cancellationToken) =>
                Problems.From(await service.CheckAsync(request, cancellationToken)))
            .Manages<BankMessagesResponse>("CheckBankMessages")
            .ProducesProblem(StatusCodes.Status409Conflict);
        messages.MapPost("/", async (BankMessagesRequest request, BankMessages service, CancellationToken cancellationToken) =>
                Problems.From(await service.SaveAsync(request, cancellationToken)))
            .Manages<BankMessagesResponse>("AddBankMessages")
            .ProducesProblem(StatusCodes.Status409Conflict);

        var statements = bank.MapGroup("/statements");
        statements.MapPost("/check", async (HttpRequest request, BankStatements service, CancellationToken cancellationToken) =>
            {
                var upload = await FileEndpoints.ReadUploadAsync(request, cancellationToken);
                return upload.IsSuccess ? Problems.From(await service.CheckAsync(upload.Value.Content, cancellationToken)) : Problems.From(upload.Errors);
            })
            .Uploads("CheckBankStatement");
        statements.MapPost("/", async (HttpRequest request, BankStatements service, CancellationToken cancellationToken) =>
            {
                var upload = await FileEndpoints.ReadUploadAsync(request, cancellationToken);
                return upload.IsSuccess ? Problems.From(await service.SaveAsync(upload.Value.Content, cancellationToken)) : Problems.From(upload.Errors);
            })
            .Uploads("ImportBankStatement");
        statements.MapPost("/{id:long}/take-back", async (long id, BankStatements service, CancellationToken cancellationToken) =>
                Problems.From(await service.TakeBackAsync(id, cancellationToken)))
            .Manages<long>("TakeBackBankStatement")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        return building;
    }

    private static RouteHandlerBuilder Manages<T>(this RouteHandlerBuilder endpoint, string name) => endpoint
        .RequirePolicy(Policies.Management)
        .WithName(name)
        .Produces<T>()
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status403Forbidden);

    /// <summary>The form is read by the handler, as in <see cref="FileEndpoints"/>.</summary>
    private static void Uploads(this RouteHandlerBuilder endpoint, string name) => endpoint
        .Manages<BankStatementResponse>(name)
        .Accepts<IFormFile>("multipart/form-data")
        .ProducesProblem(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
        .ProducesProblem(StatusCodes.Status415UnsupportedMediaType);
}
