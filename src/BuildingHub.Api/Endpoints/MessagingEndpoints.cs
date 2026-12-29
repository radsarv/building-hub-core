using BuildingHub.Api.Access;
using BuildingHub.Api.Hosting;
using BuildingHub.Application.Access;
using BuildingHub.Application.Audit;
using BuildingHub.Application.Common;
using BuildingHub.Application.Messaging;
using BuildingHub.Contracts.Access;
using BuildingHub.Contracts.Errors;
using BuildingHub.Contracts.Messaging;
using BuildingHub.Domain.Access;
using BuildingHub.Domain.Common;
using BuildingHub.Infrastructure.Access;
using Microsoft.AspNetCore.Identity;
using Messenger = BuildingHub.Domain.Platform.Messenger;

namespace BuildingHub.Api.Endpoints;

/// <summary>The platform bot (R-0021 FR-15; ADR 0018, ADR 0021): the messenger's webhook, the administrator's bot
/// settings, and the one-time sign-in, reset and connect links.</summary>
internal static class MessagingEndpoints
{
    /// <summary>A bot update is small; anything larger is not one.</summary>
    private const int MaxUpdateBytes = 64 * 1024;

    public static RouteGroupBuilder MapMessagingEndpoints(this RouteGroupBuilder api)
    {
        api.MapPost("/messengers/{provider}/updates/{secret}", ReceiveAsync)
            .AllowAnonymous()
            .DisableAntiforgery()
            .WithTags("Messaging")
            .WithName("ReceiveBotUpdate")
            .Produces(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status404NotFound);

        var bot = api.MapGroup("/platform/bot").WithTags("Platform");
        bot.MapGet("/", async (BotSettings service, CancellationToken cancellationToken) => TypedResults.Ok(await service.GetAsync(cancellationToken)))
            .RequirePolicy(Policies.Administration)
            .WithName("GetBotSettings")
            .Produces<BotSettingsResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden);

        bot.MapPost("/", async (UpdateBotSettingsRequest request, BotSettings service, CancellationToken cancellationToken) =>
                Problems.From(await service.UpdateAsync(request, cancellationToken)))
            .RequirePolicy(Policies.Administration)
            .WithName("UpdateBotSettings")
            .Produces<BotSettingsResponse>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        bot.MapPost("/connect", async (BotSettings service, CancellationToken cancellationToken) =>
                Problems.From(await service.ConnectAsync(cancellationToken)))
            .RequirePolicy(Policies.Administration)
            .WithName("ConnectBot")
            .Produces<BotSettingsResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status502BadGateway);

        bot.MapGet("/outbox", async (OutboxReport report, CancellationToken cancellationToken) => TypedResults.Ok(await report.GetAsync(cancellationToken)))
            .RequirePolicy(Policies.Administration)
            .WithName("GetBotOutbox")
            .Produces<BotOutboxResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden);

        var links = api.MapGroup("/access/links").WithTags("Access");
        links.MapPost("/sign-in", SignInWithLinkAsync)
            .AllowAnonymous()
            .RequireRateLimiting(RateLimitingPolicies.Sensitive)
            .WithName("SignInWithLink")
            .Produces<LoginResponse>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict);

        links.MapPost("/reset", ResetWithLinkAsync)
            .AllowAnonymous()
            .RequireRateLimiting(RateLimitingPolicies.Sensitive)
            .WithName("ResetPasswordWithLink")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest);

        api.MapPost("/access/account/connect-link", async (IRequestContext request, MobileVerification verification, CancellationToken cancellationToken) =>
                Problems.From(await verification.ConnectLinkAsync(request.UserId!.Value, cancellationToken)))
            .RequireAuthorization(Policies.SignedIn)
            .RequireRateLimiting(RateLimitingPolicies.Sensitive)
            .WithTags("Access")
            .WithName("CreateConnectLink")
            .Produces<ConnectLinkResponse>()
            .ProducesProblem(StatusCodes.Status409Conflict);

        // The old account, signed in with its full second factor, opens the bot to confirm a merge (ADR 0021 point 9).
        api.MapPost("/access/account/merge-link", async (IRequestContext request, PersonMerges merges, CancellationToken cancellationToken) =>
                Problems.From(await merges.LinkAsync(request.UserId!.Value, cancellationToken)))
            .RequireAuthorization(Policies.Authenticated)
            .RequireRateLimiting(RateLimitingPolicies.Sensitive)
            .WithTags("Access")
            .WithName("CreateMergeLink")
            .Produces<ConnectLinkResponse>()
            .ProducesProblem(StatusCodes.Status409Conflict);

        MapOwnMessengers(api.MapGroup("/access/account").WithTags("Access"));
        return api;
    }

    /// <summary>The signed-in person's own name and linked messengers (R-0021 FR-4, FR-7, FR-14).</summary>
    private static void MapOwnMessengers(RouteGroupBuilder account)
    {
        account.MapGet("/messengers", async (IRequestContext request, MessengerLinks service, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.GetAsync(request.UserId!.Value, cancellationToken)))
            .RequirePolicy(Policies.Authenticated)
            .WithName("GetAccountMessengers")
            .Produces<AccountMessengersResponse>();

        account.MapPost("/messengers/{id:long}/disconnect", async (long id, IRequestContext request, MessengerLinks service, CancellationToken cancellationToken) =>
                Problems.From(await service.DisconnectAsync(request.UserId!.Value, id, cancellationToken)))
            .RequirePolicy(Policies.Authenticated)
            .WithName("DisconnectMessenger")
            .Produces<AccountMessengersResponse>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        account.MapPost("/messengers/{id:long}/notices", async (
                long id, ChooseNoticesRequest input, IRequestContext request, MessengerLinks service, CancellationToken cancellationToken) =>
                Problems.From(await service.SetNoticesAsync(request.UserId!.Value, id, input.Notices, cancellationToken)))
            .RequirePolicy(Policies.Authenticated)
            .WithName("ChooseMessengerNotices")
            .Produces<AccountMessengersResponse>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        account.MapPost("/link-code", async (IRequestContext request, MessengerLinks service, CancellationToken cancellationToken) =>
                Problems.From(await service.IssueCodeAsync(request.UserId!.Value, cancellationToken)))
            .RequirePolicy(Policies.Authenticated)
            .RequireRateLimiting(RateLimitingPolicies.Sensitive)
            .WithName("CreateLinkCode")
            .Produces<LinkCodeResponse>()
            .ProducesProblem(StatusCodes.Status409Conflict);

        // The session shows the name, so it is refreshed; other sessions follow at their next check.
        account.MapPost("/name", async (
                ChangeNameRequest body,
                HttpContext context,
                IRequestContext request,
                PersonNameChanges names,
                MessengerLinks service,
                UserManager<UserAccount> users,
                SignInManager<UserAccount> signIn,
                CancellationToken cancellationToken) =>
            {
                var userId = request.UserId!.Value;
                var result = await names.ChangeAsync(userId, body.FirstName, body.LastName, cancellationToken);
                if (!result.IsSuccess)
                {
                    return Problems.From(result.Errors);
                }

                if (await users.GetUserAsync(context.User) is { } user)
                {
                    await signIn.RefreshSignInAsync(user);
                }

                return Results.Ok(await service.GetAsync(userId, cancellationToken));
            })
            .RequirePolicy(Policies.Authenticated)
            .WithName("ChangeOwnName")
            .Produces<AccountMessengersResponse>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict);
    }

    /// <summary>The messenger's webhook (ADR 0018). The secret path segment is the only proof the call comes from the
    /// messenger (Bale sends no secret header, spike); a wrong one answers 404 as an unknown address would. Every
    /// update with the right secret answers 200, even one the bot ignores, so the messenger does not resend it.</summary>
    private static async Task<IResult> ReceiveAsync(
        string provider,
        string secret,
        HttpContext context,
        BotSettings settings,
        MessengerChannels channels,
        PlatformBot bot,
        CancellationToken cancellationToken)
    {
        if (!Enum.TryParse<Messenger>(provider, ignoreCase: true, out var messenger) || !Enum.IsDefined(messenger)
            || !await settings.IsWebhookAsync(messenger, secret, cancellationToken)
            || channels.For(messenger) is not { } channel)
        {
            return Problems.Of(ErrorCodes.UnknownWebhook, "Unknown webhook.");
        }

        if (context.Request.ContentLength > MaxUpdateBytes)
        {
            return Results.Ok();
        }

        using var reader = new StreamReader(context.Request.Body);
        var buffer = new char[MaxUpdateBytes + 1];
        var read = await reader.ReadBlockAsync(buffer, cancellationToken);
        if (read <= MaxUpdateBytes && channel.Parse(new string(buffer, 0, read)) is { } update)
        {
            await bot.HandleAsync(messenger, update, cancellationToken);
        }

        return Results.Ok();
    }

    /// <summary>Signs the person in with a one-time link from the bot (R-0021 FR-15). The link is used up in the same
    /// save as the sign-in's audit event; a second use loses the row's concurrency check. The link replaces the
    /// password only: an account with TOTP is then asked for its code, as after a password (step T.3c), and the bot cannot
    /// approve that sign-in as well (R-0021 AC-14).</summary>
    private static async Task<IResult> SignInWithLinkAsync(
        SignInLinkRequest request,
        OneTimeLinks links,
        UserManager<UserAccount> users,
        BuildingHubSignInManager signIn,
        AuditLog audit,
        IAppDb db,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        var link = await links.UseAsync(request.Token, OneTimeLinkPurpose.SignIn, cancellationToken);
        if (!link.IsSuccess)
        {
            return Problems.From(link.Errors);
        }

        var user = await users.FindByIdAsync(link.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        var refused = user is null || user.MergedIntoId is not null || await users.IsLockedOutAsync(user);
        if (!refused)
        {
            if (!user!.TwoFactorEnabled)
            {
                user.LastSignInAt = clock.GetUtcNow();
            }

            audit.Record(
                user.TwoFactorEnabled ? "access.login_password_accepted" : "access.login_succeeded",
                nameof(UserAccount),
                user.Id,
                new { Method = "sign_in_link" },
                user.Id);
        }

        if (!await SaveOnceAsync(db, cancellationToken))
        {
            return Problems.Of(ErrorCodes.LinkInvalid);
        }

        if (refused)
        {
            return Problems.Of(ErrorCodes.LinkInvalid);
        }

        if ((await signIn.SignInWithoutPasswordAsync(user!)).RequiresTwoFactor)
        {
            return TypedResults.Ok(new LoginResponse(LoginOutcome.TotpRequired));
        }

        var principal = await signIn.CreateUserPrincipalAsync(user!);
        return TypedResults.Ok(new LoginResponse(principal.HasClaim(AccessClaims.Totp, AccessClaims.EnrolmentRequired)
            ? LoginOutcome.TotpEnrolmentRequired
            : LoginOutcome.SignedIn));
    }

    /// <summary>Sets a new password with a one-time link from the bot (ADR 0021 point 8); the account's sessions end.
    /// The new password is checked before the link is used, so a weak one does not use it up.</summary>
    private static async Task<IResult> ResetWithLinkAsync(
        ResetLinkRequest request,
        OneTimeLinks links,
        IUserAccounts users,
        AuditLog audit,
        IAppDb db,
        CancellationToken cancellationToken)
    {
        var errors = new List<DomainError>();
        UserAccountService.ValidatePassword(request.NewPassword, "newPassword", errors);
        if (errors.Count > 0)
        {
            return Problems.From(errors);
        }

        var link = await links.UseAsync(request.Token, OneTimeLinkPurpose.PasswordReset, cancellationToken);
        if (!link.IsSuccess)
        {
            return Problems.From(link.Errors);
        }

        audit.Record("access.password_reset", nameof(UserAccount), link.Value, new { Method = "reset_link" }, link.Value);
        try
        {
            // Saves the used link and the audit event with the new password and security stamp.
            var set = await users.SetPasswordAsync(link.Value, request.NewPassword, "newPassword", cancellationToken, throughBot: true);
            return set.IsSuccess ? Results.NoContent() : Problems.From(set.Errors);
        }
        catch (Microsoft.EntityFrameworkCore.DbUpdateConcurrencyException)
        {
            return Problems.Of(ErrorCodes.LinkInvalid);
        }
    }

    /// <summary>False when another request used the same link first.</summary>
    private static async Task<bool> SaveOnceAsync(IAppDb db, CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveAsync(cancellationToken);
            return true;
        }
        catch (Microsoft.EntityFrameworkCore.DbUpdateConcurrencyException)
        {
            return false;
        }
    }
}
