using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Infrastructure.StorageOperations;

namespace CleanArchCqrs.API.Middleware;

public sealed class StorageOperationMaintenanceMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext http, StorageOperationGate gate, ICurrentUserService user)
    {
        var path = http.Request.Path.Value?.TrimEnd('/').ToLowerInvariant() ?? "";
        var mutation = !HttpMethods.IsGet(http.Request.Method) && !HttpMethods.IsHead(http.Request.Method)
            && !HttpMethods.IsOptions(http.Request.Method);
        if (!mutation || path is "/api/auth/login" or "/api/auth/refresh" or "/api/auth/logout")
        { await next(http); return; }
        try
        {
            var physicalMove = HttpMethods.IsPost(http.Request.Method)
                && ((path.StartsWith("/api/files/") || path.StartsWith("/api/folders/")) && path.EndsWith("/move")
                    || path == "/api/folders" || path == "/api/folders/ensure-drive-storage" || (path.StartsWith("/api/folders/") || path.StartsWith("/api/files/")) && (path.EndsWith("/ensure-storage") || path.EndsWith("/restore")));
            physicalMove |= HttpMethods.IsPatch(http.Request.Method) && path.StartsWith("/api/folders/") && path.EndsWith("/name");
            physicalMove |= HttpMethods.IsDelete(http.Request.Method) && path.StartsWith("/api/folders/") && path.EndsWith("/purge");
            await using var lease = await gate.EnterAsync(user.TenantId, false, http.RequestAborted, storageMove: physicalMove);
            if (lease is null) { await Conflict(http, "STORAGE_OPERATION_BUSY"); return; }
            http.RequestAborted = StorageOperationGate.Cancellation(lease, http.RequestAborted);
            await next(http);
        }
        catch (StorageOperationException e) when (!http.Response.HasStarted) { await Conflict(http, e.Message); }
    }
    private static Task Conflict(HttpContext http, string code)
    {
        http.Response.StatusCode = 409;
        return http.Response.WriteAsJsonAsync(new { title = "Storage operation in progress", status = 409, detail = code });
    }
}
