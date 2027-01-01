using BuildingHub.Api.Access;
using BuildingHub.Application.People;
using BuildingHub.Contracts.People;

namespace BuildingHub.Api.Endpoints;

/// <summary>The bank identifiers of people (R-0020). The active manager changes, looks up and imports them; numbers are
/// only ever in bodies, because addresses are logged (NFR-1).</summary>
internal static class BankIdentifierEndpoints
{
    private const string Xlsx = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    public static RouteGroupBuilder MapBankIdentifierEndpoints(this RouteGroupBuilder building)
    {
        var people = building.MapGroup("/people").WithTags("Bank identifiers");
        MapOfPerson(people.MapGroup("/parties/{partyId:long}/bank-identifiers"));

        var all = people.MapGroup("/bank-identifiers");
        all.MapPost("/lookup", async (BankIdentifierLookupRequest request, BankIdentifiers service, CancellationToken cancellationToken) =>
                Problems.From(await service.LookUpAsync(request, cancellationToken)))
            .RequirePolicy(Policies.Management)
            .WithName("LookUpBankIdentifier")
            .Produces<BankIdentifierLookupResponse>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        all.MapGet("/template", async (string? language, BankIdentifierImports service, HttpContext context, CancellationToken cancellationToken) =>
            {
                // It names everyone in the building; shared computers keep no copy.
                context.Response.Headers.CacheControl = "private, no-store";
                var file = await service.TemplateAsync(language, cancellationToken);
                return file.IsSuccess ? TypedResults.File(file.Value, Xlsx, "bank-identifiers.xlsx") : Problems.From(file.Errors);
            })
            .RequirePolicy(Policies.Management)
            .WithName("GetBankIdentifierTemplate")
            .Produces(StatusCodes.Status200OK, contentType: Xlsx)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        all.MapPost("/import/check", async (HttpRequest request, BankIdentifierImports service, CancellationToken cancellationToken) =>
            {
                var upload = await FileEndpoints.ReadUploadAsync(request, cancellationToken);
                return upload.IsSuccess ? Problems.From(await service.CheckAsync(upload.Value.Content, cancellationToken)) : Problems.From(upload.Errors);
            })
            .Imports("CheckBankIdentifierImport");

        all.MapPost("/import", async (HttpRequest request, BankIdentifierImports service, CancellationToken cancellationToken) =>
            {
                var upload = await FileEndpoints.ReadUploadAsync(request, cancellationToken);
                return upload.IsSuccess ? Problems.From(await service.SaveAsync(upload.Value.Content, cancellationToken)) : Problems.From(upload.Errors);
            })
            .Imports("ImportBankIdentifiers")
            .ProducesProblem(StatusCodes.Status409Conflict);
        return building;
    }

    private static void MapOfPerson(RouteGroupBuilder identifiers)
    {
        // Past managers see who was there in their terms, with masked identifiers (FR-9, AC-6).
        identifiers.MapGet("/", async (long partyId, BankIdentifiers service, CancellationToken cancellationToken) =>
                Problems.From(await service.ListAsync(partyId, cancellationToken)))
            .RequirePolicy(Policies.LedgerRead)
            .WithName("ListBankIdentifiers")
            .Produces<IReadOnlyList<BankIdentifierItem>>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        identifiers.MapPost("/", async (long partyId, AddBankIdentifierRequest request, BankIdentifiers service, CancellationToken cancellationToken) =>
                Problems.From(await service.AddAsync(partyId, request, cancellationToken)))
            .Changes("AddBankIdentifier");
        identifiers.MapPost("/{id:long}/update", async (long partyId, long id, UpdateBankIdentifierRequest request, BankIdentifiers service, CancellationToken cancellationToken) =>
                Problems.From(await service.UpdateAsync(partyId, id, request, cancellationToken)))
            .Changes("UpdateBankIdentifier");
        identifiers.MapPost("/{id:long}/move", async (long partyId, long id, MoveBankIdentifierRequest request, BankIdentifiers service, CancellationToken cancellationToken) =>
                Problems.From(await service.MoveAsync(partyId, id, request, cancellationToken)))
            .Changes("MoveBankIdentifier");
        identifiers.MapPost("/{id:long}/delete", async (long partyId, long id, BankIdentifiers service, CancellationToken cancellationToken) =>
                Problems.From(await service.DeleteAsync(partyId, id, cancellationToken)))
            .Changes("DeleteBankIdentifier");
    }

    /// <summary>What every change has in common; it answers the person's identifiers.</summary>
    private static void Changes(this RouteHandlerBuilder endpoint, string name) => endpoint
        .RequirePolicy(Policies.Management)
        .WithName(name)
        .Produces<IReadOnlyList<BankIdentifierItem>>()
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict);

    /// <summary>What checking a file and importing it have in common. The form is read by the handler, as in
    /// <see cref="FileEndpoints"/>.</summary>
    private static RouteHandlerBuilder Imports(this RouteHandlerBuilder endpoint, string name) => endpoint
        .RequirePolicy(Policies.Management)
        .WithName(name)
        .Accepts<IFormFile>("multipart/form-data")
        .Produces<BankIdentifierImport>()
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
        .ProducesProblem(StatusCodes.Status415UnsupportedMediaType);
}
