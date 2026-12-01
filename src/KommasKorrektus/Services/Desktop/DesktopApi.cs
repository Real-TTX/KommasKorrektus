using KommasKorrektus.Core.Desktop;
using Contract = KommasKorrektus.Core.Desktop.DesktopContract;

namespace KommasKorrektus.Services.Desktop;

/// <summary>
/// The routes of the device API (<see cref="DesktopContract"/>). The sign-in (link, poll) is anonymous; every other route needs the bearer token of a desktop
/// app: the filter finds its device and lets the request act as its editor (<see cref="ICurrentUser.RunAs"/>), so the services check the rights and fill the
/// audit columns as for the editor in the browser. No cookie is read here, so no anti-forgery token is needed. Errors are <see cref="Contract.Error"/> in
/// German; a conflict of a version is 409 with the head of the document.
/// </summary>
public static class DesktopApi
{
    private const string DeviceKey = "kk:desktop-device";

    public static void MapDesktopApi(this WebApplication app)
    {
        var open = app.MapGroup(Contract.Base).AllowAnonymous().DisableAntiforgery().AddEndpointFilter(Errors);
        open.MapPost("/link", async (Contract.LinkRequest request, DesktopDeviceService devices, PublicUrl urls, CancellationToken ct) =>
            Results.Json(await devices.StartAsync(request, urls.Absolute, ct), Contract.Json));
        open.MapPost("/link/poll", async (Contract.LinkPoll poll, DesktopDeviceService devices, CancellationToken ct) =>
            Results.Json(await devices.PollAsync(poll.PollToken, ct), Contract.Json));

        var api = app.MapGroup(Contract.Base).AllowAnonymous().DisableAntiforgery().AddEndpointFilter(Errors).AddEndpointFilter(Device);
        api.MapGet("/account", (HttpContext http) =>
        {
            var (device, user) = ((Data.Entities.DesktopDevice, Data.Entities.User))http.Items[DeviceKey]!;
            return Results.Json(DesktopDeviceService.AccountOf(device, user), Contract.Json);
        });
        api.MapPost("/logout", async (HttpContext http, DesktopDeviceService devices, CancellationToken ct) =>
        {
            var (device, _) = ((Data.Entities.DesktopDevice, Data.Entities.User))http.Items[DeviceKey]!;
            await devices.LogoutAsync(device.Id, ct);
            return Results.NoContent();
        });

        api.MapGet("/projects", async (DesktopSyncService sync, CancellationToken ct) => Results.Json(await sync.ProjectsAsync(ct), Contract.Json));
        api.MapGet("/projects/{id:long}", async (long id, DesktopSyncService sync, CancellationToken ct) => Results.Json(await sync.ProjectStateAsync(id, ct), Contract.Json));
        api.MapPost("/projects/{id:long}/style", async (long id, List<Contract.StyleEntry> entries, DesktopSyncService sync, CancellationToken ct) =>
            Results.Json(await sync.MergeStyleAsync(id, entries, ct), Contract.Json));
        api.MapPost("/projects/{id:long}/documents", async (long id, Contract.DocumentCreate create, DesktopSyncService sync, CancellationToken ct) =>
            Results.Json(await sync.CreateDocumentAsync(id, create, ct), Contract.Json));
        api.MapPost("/projects/{id:long}/time", async (long id, List<Contract.TimeBlock> blocks, DesktopSyncService sync, CancellationToken ct) =>
            Results.Json(await sync.PutTimeAsync(id, blocks, ct), Contract.Json));

        api.MapGet("/documents/{id:long}", async (long id, DesktopSyncService sync, CancellationToken ct) => Results.Json(await sync.HeadAsync(id, ct), Contract.Json));
        api.MapDelete("/documents/{id:long}", async (long id, DesktopSyncService sync, CancellationToken ct) =>
        {
            await sync.DeleteDocumentAsync(id, ct);
            return Results.NoContent();
        });
        api.MapGet("/documents/{id:long}/versions", async (long id, int? from, DesktopSyncService sync, CancellationToken ct) =>
            Results.Json(await sync.VersionsAsync(id, from ?? 1, ct), Contract.Json));
        api.MapPut("/documents/{id:long}/versions/{number:int}", async (long id, int number, Contract.VersionPut put, DesktopSyncService sync, CancellationToken ct) =>
        {
            var (applied, head) = await sync.PutVersionAsync(id, number, put, ct);
            return Results.Json(head, Contract.Json, statusCode: applied ? StatusCodes.Status200OK : StatusCodes.Status409Conflict);
        });
        api.MapGet("/documents/{id:long}/versions/{number:int}/file", async (long id, int number, DesktopSyncService sync, CancellationToken ct) =>
            await sync.FileAsync(id, number, ct) is { } file
                ? Results.File(file.Bytes, "application/octet-stream", file.FileName)
                : Results.Json(new Contract.Error("Diese Version hat keine Datei."), Contract.Json, statusCode: StatusCodes.Status404NotFound));
        api.MapGet("/documents/{id:long}/comments", async (long id, DesktopSyncService sync, CancellationToken ct) => Results.Json(await sync.CommentsAsync(id, ct), Contract.Json));
        api.MapPost("/documents/{id:long}/comments", async (long id, Contract.CommentPut put, DesktopSyncService sync, CancellationToken ct) =>
            Results.Json(await sync.AddCommentAsync(id, put, ct), Contract.Json));
        api.MapPut("/documents/{id:long}/comments/{commentId:long}", async (long id, long commentId, Contract.CommentPut put, DesktopSyncService sync, CancellationToken ct) =>
            Results.Json(await sync.UpdateCommentAsync(id, commentId, put, ct), Contract.Json));
        api.MapDelete("/documents/{id:long}/comments/{commentId:long}", async (long id, long commentId, DesktopSyncService sync, CancellationToken ct) =>
        {
            await sync.DeleteCommentAsync(id, commentId, ct);
            return Results.NoContent();
        });
    }

    /// <summary>The bearer token of a desktop app: the request acts as its editor; without a valid one, 401.</summary>
    private static async ValueTask<object?> Device(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var header = http.Request.Headers.Authorization.ToString();
        var token = header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? header["Bearer ".Length..].Trim() : null;
        var devices = http.RequestServices.GetRequiredService<DesktopDeviceService>();
        if (await devices.AuthenticateAsync(token, http.Connection.RemoteIpAddress?.ToString(), http.RequestAborted) is not { } found)
        {
            return Results.Json(new Contract.Error("Diese Desktop-App ist nicht (mehr) angemeldet. Melde sie in den Einstellungen neu an."), Contract.Json,
                statusCode: StatusCodes.Status401Unauthorized);
        }

        http.Items[DeviceKey] = found;
        using (http.RequestServices.GetRequiredService<ICurrentUser>().RunAs(found.User.Id, found.User.DisplayName, found.User.Role))
        {
            return await next(context);
        }
    }

    /// <summary>A rule of the API that was not met is a German message with its status; the protocol version is in every answer.</summary>
    private static async ValueTask<object?> Errors(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        context.HttpContext.Response.Headers[Contract.ProtocolHeader] = Contract.ProtocolVersion.ToString();
        try
        {
            return await next(context);
        }
        catch (DesktopApiException exception)
        {
            return Results.Json(new Contract.Error(exception.Message, exception.Field), Contract.Json, statusCode: exception.Status);
        }
    }
}
