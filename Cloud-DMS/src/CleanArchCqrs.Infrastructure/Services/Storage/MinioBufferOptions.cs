namespace CleanArchCqrs.Infrastructure.Services.Storage;

public sealed class MinioBufferOptions
{
    public bool Enabled { get; set; } = true;
    public string Endpoint { get; set; } = string.Empty;
    public string Bucket { get; set; } = string.Empty;
    public string Region { get; set; } = "us-east-1";
    public string AccessKey { get; set; } = string.Empty;
    public string SecretKey { get; set; } = string.Empty;
    public long CapacityBytes { get; set; } = 107374182400L; // 100 GiB
}
