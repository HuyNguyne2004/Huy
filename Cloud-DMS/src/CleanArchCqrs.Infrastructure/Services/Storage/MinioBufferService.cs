using System.Collections.Concurrent;
using Amazon;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CleanArchCqrs.Infrastructure.Services.Storage;

public sealed class MinioBufferService : IMinioBufferService
{
    private readonly AmazonS3Client _client;
    private readonly MinioBufferOptions _options;
    private readonly IApplicationDbContext _db;

    // Server chưa cấu hình MinioBuffer:Endpoint thì coi như tắt buffer, không ném lỗi ở constructor
    // (service này được inject vào nhiều handler; ném ở đây sẽ làm hỏng cả upload lẫn download).
    private const string UnconfiguredEndpoint = "http://minio-buffer-not-configured.invalid";
    private readonly string _endpoint;

    public bool IsEnabled => _options.Enabled && _endpoint != UnconfiguredEndpoint;

    public MinioBufferService(IOptions<MinioBufferOptions> options, IApplicationDbContext db)
    {
        _options = options.Value;
        _db = db;
        _endpoint = string.IsNullOrWhiteSpace(_options.Endpoint) ? UnconfiguredEndpoint : _options.Endpoint;
        _client = new AmazonS3Client(
            new BasicAWSCredentials(_options.AccessKey, _options.SecretKey),
            new AmazonS3Config
            {
                ServiceURL = _endpoint,
                AuthenticationRegion = _options.Region,
                ForcePathStyle = true
            });
    }

    /// <summary>
    /// Bucket buffer do chính service này tạo nếu chưa có: image MinIO dev là scratch, không có
    /// shell lẫn mc nên script không thể tạo bucket trước. Chỉ gọi thật một lần mỗi tiến trình.
    /// </summary>
    private static readonly ConcurrentDictionary<string, bool> EnsuredBuckets = new();

    private async Task EnsureBucketAsync(CancellationToken ct)
    {
        if (EnsuredBuckets.ContainsKey(_options.Bucket)) return;
        try
        {
            await _client.PutBucketAsync(new PutBucketRequest { BucketName = _options.Bucket }, ct);
        }
        catch (AmazonS3Exception ex)
            when (ex.ErrorCode is "BucketAlreadyOwnedByYou" or "BucketAlreadyExists")
        {
            // Đã có sẵn.
        }
        // Lỗi khác (MinIO chưa lên) thì không ghi nhận, lần sau thử lại.
        EnsuredBuckets[_options.Bucket] = true;
    }

    public async Task<string> BeginMultipartAsync(string objectKey, string contentType, CancellationToken ct)
    {
        await EnsureBucketAsync(ct);
        var response = await _client.InitiateMultipartUploadAsync(new InitiateMultipartUploadRequest
        {
            BucketName = _options.Bucket,
            Key = objectKey,
            ContentType = contentType
        }, ct);
        return response.UploadId;
    }

    public async Task<Uri> PresignPartAsync(string objectKey, string uploadId, int partNumber, TimeSpan ttl, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var url = await _client.GetPreSignedURLAsync(new GetPreSignedUrlRequest
        {
            BucketName = _options.Bucket,
            Key = objectKey,
            Verb = HttpVerb.PUT,
            Protocol = new Uri(_endpoint).Scheme == "https" ? Protocol.HTTPS : Protocol.HTTP,
            UploadId = uploadId,
            PartNumber = partNumber,
            Expires = DateTime.UtcNow.Add(ttl)
        });
        return new Uri(url);
    }

    public async Task CompleteMultipartAsync(string objectKey, string uploadId, IReadOnlyList<MultipartPart> parts, CancellationToken ct)
    {
        await _client.CompleteMultipartUploadAsync(new CompleteMultipartUploadRequest
        {
            BucketName = _options.Bucket,
            Key = objectKey,
            UploadId = uploadId,
            PartETags = parts.Select(p => new PartETag(p.Number, p.ETag)).ToList()
        }, ct);
    }

    public async Task<IReadOnlyList<MultipartPart>> ListPartsAsync(string objectKey, string uploadId, CancellationToken ct)
    {
        var parts = new List<MultipartPart>();
        int? marker = null;
        do
        {
            var page = await _client.ListPartsAsync(new ListPartsRequest
            {
                BucketName = _options.Bucket,
                Key = objectKey,
                UploadId = uploadId,
                PartNumberMarker = marker?.ToString()
            }, ct);
            parts.AddRange(page.Parts.Select(p =>
                new MultipartPart(p.PartNumber ?? 0, (p.ETag ?? string.Empty).Trim('"'))));
            marker = page.IsTruncated == true ? page.NextPartNumberMarker : null;
        } while (marker is not null);

        parts.Sort((a, b) => a.Number.CompareTo(b.Number));
        return parts;
    }

    public async Task<Stream> OpenRangeAsync(string objectKey, long offset, long length, CancellationToken ct)
    {
        if (offset < 0 || length <= 0 || offset > long.MaxValue - length) throw new ArgumentOutOfRangeException(nameof(offset));
        var request = new GetObjectRequest
        {
            BucketName = _options.Bucket,
            Key = objectKey,
            ByteRange = new ByteRange(offset, offset + length - 1)
        };
        var response = await _client.GetObjectAsync(request, ct);
        try
        {
            if (response.HttpStatusCode != System.Net.HttpStatusCode.PartialContent
                || !System.Net.Http.Headers.ContentRangeHeaderValue.TryParse(response.ContentRange, out var range)
                || range.Unit != "bytes" || range.From != offset || range.To != offset + length - 1
                || response.ContentLength != length || !string.IsNullOrEmpty(response.Headers.ContentEncoding))
                throw new InvalidDataException("MinIO did not honor the exact byte range.");
            return new CleanArchCqrs.Infrastructure.Archives.LimitedReadStream(response.ResponseStream, length, response);
        }
        catch { response.Dispose(); throw; }
    }

    public async Task<Stream> DownloadAsync(string objectKey, CancellationToken ct)
    {
        var response = await _client.GetObjectAsync(_options.Bucket, objectKey, ct);
        return new CleanArchCqrs.Infrastructure.Archives.LimitedReadStream(response.ResponseStream, null, response);
    }

    public async Task PutAsync(string objectKey, Stream stream, string contentType, CancellationToken ct)
    {
        await EnsureBucketAsync(ct);
        await _client.PutObjectAsync(new PutObjectRequest
        {
            BucketName = _options.Bucket,
            Key = objectKey,
            InputStream = stream,
            ContentType = contentType,
            AutoCloseStream = false
        }, ct);
    }

    public async Task DeleteAsync(string objectKey, CancellationToken ct)
    {
        await _client.DeleteObjectAsync(_options.Bucket, objectKey, ct);
    }

    public async Task<long> GetUsedBytesAsync(CancellationToken ct)
    {
        return await _db.FileContentVersions.IgnoreQueryFilters()
            .Where(v => v.MinioObjectKey != null)
            .SumAsync(v => (long?)v.SizeBytes ?? 0L, ct);
    }

    public bool ExceedsCapacity(long currentUsedBytes, long additionalBytes)
        => currentUsedBytes + additionalBytes > _options.CapacityBytes;
}
