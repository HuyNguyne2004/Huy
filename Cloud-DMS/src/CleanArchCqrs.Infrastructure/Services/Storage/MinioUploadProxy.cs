using CleanArchCqrs.Application.Common.Interfaces;

namespace CleanArchCqrs.Infrastructure.Services.Storage;

/// <summary>
/// Sends PUT requests to presigned MinIO URLs using a pooled HttpClient.
/// </summary>
internal sealed class MinioUploadProxy(IHttpClientFactory httpClientFactory) : IMinioUploadProxy
{
    public async Task<string?> PutPartAsync(Uri presignedUrl, Stream content, long contentLength, CancellationToken ct)
    {
        var http = httpClientFactory.CreateClient("MinioProxy");
        using var body = new StreamContent(content);
        body.Headers.ContentLength = contentLength;
        var resp = await http.PutAsync(presignedUrl, body, ct);
        resp.EnsureSuccessStatusCode();
        return resp.Headers.ETag?.Tag?.Trim('"');
    }
}
