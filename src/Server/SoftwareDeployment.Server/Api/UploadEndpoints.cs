using Microsoft.AspNetCore.Mvc;
using SoftwareDeployment.Server.Services;

namespace SoftwareDeployment.Server.Api;

/// <summary>
/// Chunked, resumable upload endpoints for the admin web interface
/// (<c>/admin-api/uploads</c>). Cookie-authenticated; every request must carry
/// the <see cref="CsrfHeader"/> header, which a cross-site page cannot set without
/// a CORS preflight (that this server never allows), plus a same-origin check.
/// </summary>
public static class UploadEndpoints
{
    public const string BasePath = "/admin-api/uploads";
    public const string CsrfHeader = "X-SD-Upload";

    public sealed record CreateUploadRequest(string FileName, long Size);

    public static void MapUploadEndpoints(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup(BasePath)
            .RequireAuthorization()
            .AddEndpointFilter(async (ctx, next) =>
            {
                HttpRequest req = ctx.HttpContext.Request;
                if (!req.Headers.ContainsKey(CsrfHeader) || !IsSameOrigin(req))
                    return Results.StatusCode(StatusCodes.Status403Forbidden);
                if (ctx.HttpContext.User.UserId() is null)
                    return Results.StatusCode(StatusCodes.Status403Forbidden);
                return await next(ctx);
            });

        g.MapPost("/", (CreateUploadRequest body, HttpContext http, UploadSessionStore store) =>
        {
            try
            {
                UploadSession s = store.Create(http.User.UserId()!.Value, body.FileName, body.Size);
                return Results.Ok(new { uploadId = s.Id, chunkSize = UploadSessionStore.ChunkSize, received = 0L, size = s.Size });
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                return Results.BadRequest(ex.Message);
            }
        });

        g.MapGet("/{id}", (string id, HttpContext http, UploadSessionStore store) =>
        {
            UploadSession? s = store.Get(id, http.User.UserId()!.Value);
            return s is null
                ? Results.NotFound()
                : Results.Ok(new { uploadId = s.Id, chunkSize = UploadSessionStore.ChunkSize, received = store.Received(id), size = s.Size });
        });

        g.MapPut("/{id}", async (string id, long offset, HttpContext http, UploadSessionStore store, CancellationToken ct) =>
        {
            UploadSession? s = store.Get(id, http.User.UserId()!.Value);
            if (s is null) return Results.NotFound();
            try
            {
                long? received = await store.AppendAsync(s, offset, http.Request.Body, http.Request.ContentLength, ct);
                return received is null
                    ? Results.Conflict(new { received = store.Received(id) })
                    : Results.Ok(new { received = received.Value, size = s.Size });
            }
            catch (InvalidDataException ex)
            {
                return Results.BadRequest(ex.Message);
            }
        }).WithMetadata(new RequestSizeLimitAttribute(UploadSessionStore.ChunkSize + 64 * 1024));

        g.MapDelete("/{id}", (string id, HttpContext http, UploadSessionStore store) =>
        {
            store.Delete(id, http.User.UserId()!.Value);
            return Results.NoContent();
        });
    }

    private static bool IsSameOrigin(HttpRequest req)
    {
        string? origin = req.Headers.Origin;
        if (string.IsNullOrEmpty(origin)) return true; // same-origin GETs often omit it
        return Uri.TryCreate(origin, UriKind.Absolute, out Uri? o)
               && string.Equals(o.Authority, req.Host.Value, StringComparison.OrdinalIgnoreCase);
    }
}
