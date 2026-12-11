using System.Net;
using System.Text;
using System.IO.Compression;
using Google.Apis.Drive.v3;
using Google.Apis.Http;
using Google.Apis.Services;
using CleanArchCqrs.Infrastructure.Services.Storage;

namespace CleanArchCqrs.Tests.Files;

public class GoogleDriveMoveTests
{
    private sealed class Handler : HttpMessageHandler
    {
        public string Parent = "old";
        public readonly List<(string Method, string Query, string Body)> Requests = [];
        public bool IgnorePatch;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var query = request.RequestUri!.Query;
            var requestBody = "";
            if (request.Content is not null)
            {
                if (request.Content.Headers.ContentEncoding.Contains("gzip"))
                {
                    using var zip = new GZipStream(await request.Content.ReadAsStreamAsync(ct), CompressionMode.Decompress, leaveOpen: true);
                    using var reader = new StreamReader(zip);
                    requestBody = await reader.ReadToEndAsync(ct);
                }
                else requestBody = await request.Content.ReadAsStringAsync(ct);
            }
            Requests.Add((request.Method.Method, query, requestBody));
            Assert.Contains("supportsAllDrives=true", query);
            var destination = request.RequestUri.AbsolutePath.EndsWith("/destination");
            if (request.Method == HttpMethod.Patch && !IgnorePatch) Parent = "destination";
            var body = destination
                ? "{\"id\":\"destination\",\"name\":\"Folder\",\"parents\":[\"root\"],\"mimeType\":\"application/vnd.google-apps.folder\"}"
                : $"{{\"id\":\"zip\",\"name\":\"payload.zip\",\"parents\":[\"{Parent}\"],\"mimeType\":\"application/zip\"}}";
            return new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }
    private sealed class Factory(HttpMessageHandler handler) : Google.Apis.Http.IHttpClientFactory
    {
        public ConfigurableHttpClient CreateHttpClient(CreateHttpClientArgs args) => new(new ConfigurableMessageHandler(handler));
    }
    private static GoogleDriveStorageService Storage(Handler handler) => new(new DriveService(new BaseClientService.Initializer
        { HttpClientFactory = new Factory(handler) }));

    [Fact]
    public async Task UsesParentPatchAndVerificationWithoutUploadingBytes()
    {
        var handler = new Handler();
        await Storage(handler).RelocateTreeItemAsync("zip", "destination", "payload.zip", default);
        var patch = Assert.Single(handler.Requests, r => r.Method == "PATCH");
        Assert.Contains("addParents=destination", patch.Query); Assert.Contains("removeParents=old", patch.Query);
        Assert.Contains("payload.zip", patch.Body);
        Assert.Equal("PATCH", handler.Requests.Last().Method);
        Assert.DoesNotContain(handler.Requests, r => r.Method is "POST" or "PUT");
    }

    [Fact]
    public async Task RetryAtDestinationDoesNotAddAndRemoveSameParent()
    {
        var handler = new Handler { Parent = "destination" };
        await Storage(handler).MoveItemAsync("zip", "destination");
        Assert.DoesNotContain(handler.Requests, r => r.Method == "PATCH");
    }

    [Fact]
    public async Task SuccessfulPatchIsTrustedWithoutPostMutationInspection()
    {
        var handler = new Handler { IgnorePatch = true };
        await Storage(handler).MoveItemAsync("zip", "destination");
        Assert.Equal("PATCH", handler.Requests.Last().Method);
    }
}
