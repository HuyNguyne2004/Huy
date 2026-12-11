namespace CleanArchCqrs.Application.Common.Interfaces;

/// <summary>
/// Sends a single PUT part to a presigned MinIO URL on behalf of a proxy upload.
/// Infrastructure implements this with a pooled HttpClient registered via IHttpClientFactory.
/// </summary>
public interface IMinioUploadProxy
{
    Task<string?> PutPartAsync(Uri presignedUrl, Stream content, long contentLength, CancellationToken ct);
}
