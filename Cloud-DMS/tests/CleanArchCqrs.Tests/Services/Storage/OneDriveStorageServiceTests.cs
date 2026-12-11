using Azure.Core;
using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Infrastructure.Services.Storage;
using FluentAssertions;
using Microsoft.Graph;
using Microsoft.Kiota.Abstractions.Authentication;
using Microsoft.Kiota.Http.HttpClientLibrary;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Xunit;

namespace CleanArchCqrs.Tests.Services.Storage;

/// <summary>
/// T4: quota khong doan, email tai khoan tu Graph /me, gioi han duong dan 400 ky tu, va hai test
/// kiem chung hanh vi thuc cua Graph/Kiota SDK (bo exception + tu thu lai 429) ma khong doan.
/// </summary>
public class OneDriveStorageServiceTests
{
    private static OneDriveStorageService MakeService(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> sendAsync,
        string driveId = "test-drive-id",
        bool isUserDelegated = false)
    {
        var innerHandler = new FakeDelegatingHandler(sendAsync);
        var httpClient = GraphClientFactory.Create(finalHandler: innerHandler);
        var adapter = new HttpClientRequestAdapter(new AnonymousAuthenticationProvider(), httpClient: httpClient);
        var graphClient = new GraphServiceClient(adapter);
        return new OneDriveStorageService(graphClient, driveId, httpClient, isUserDelegated);
    }

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json")
    };

    // ── Quota: khong doan ─────────────────────────────────────────────────

    [Fact]
    public async Task Quota_Throws_When_Graph_Returns_No_Total()
    {
        var sut = MakeService((req, ct) => Task.FromResult(Json("""{"id":"drive-id","quota":{"used":100}}""")));

        await sut.Invoking(s => s.GetProviderQuotaAsync())
            .Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task Quota_Uses_UserPrincipalName_When_Mail_Is_Null()
    {
        var sut = MakeService((req, ct) =>
        {
            if (req.RequestUri!.AbsolutePath.EndsWith("/drive"))
                return Task.FromResult(Json("""{"id":"drive-id","quota":{"total":1000,"used":100,"remaining":900}}"""));
            return Task.FromResult(Json("""{"mail":null,"userPrincipalName":"user@contoso.onmicrosoft.com"}"""));
        }, isUserDelegated: true);

        var quota = await sut.GetProviderQuotaAsync();

        quota.AccountEmail.Should().Be("user@contoso.onmicrosoft.com");
        quota.TotalCapacityBytes.Should().Be(1000);
    }

    [Fact]
    public async Task Quota_AccountEmail_Null_When_Both_Missing()
    {
        var sut = MakeService((req, ct) =>
        {
            if (req.RequestUri!.AbsolutePath.EndsWith("/drive"))
                return Task.FromResult(Json("""{"id":"drive-id","quota":{"total":1000,"used":100,"remaining":900}}"""));
            return Task.FromResult(Json("""{}"""));
        }, isUserDelegated: true);

        var quota = await sut.GetProviderQuotaAsync();

        quota.AccountEmail.Should().BeNull();
    }

    [Fact]
    public async Task Quota_Uses_Mail_When_Present()
    {
        var sut = MakeService((req, ct) =>
        {
            if (req.RequestUri!.AbsolutePath.EndsWith("/drive"))
                return Task.FromResult(Json("""{"id":"drive-id","quota":{"total":1000,"used":100,"remaining":900}}"""));
            return Task.FromResult(Json("""{"mail":"real@contoso.com","userPrincipalName":"upn@contoso.com"}"""));
        }, isUserDelegated: true);

        var quota = await sut.GetProviderQuotaAsync();

        quota.AccountEmail.Should().Be("real@contoso.com");
    }

    // ── Path length guard ─────────────────────────────────────────────────

    [Fact]
    public async Task CreateFolder_Rejects_When_Parent_Path_Plus_Name_Exceeds_400()
    {
        var longGrandParentPath = string.Join("/", Enumerable.Repeat("abcdefghij", 38)); // ~380 chars
        var sut = MakeService((req, ct) =>
        {
            var escaped = Uri.EscapeDataString("/" + longGrandParentPath);
            var body = "{\"id\":\"parent-id\",\"name\":\"lastsegment\",\"parentReference\":{\"path\":\"/drive/root:" + escaped + "\"}}";
            return Task.FromResult(Json(body));
        });

        var longName = new string('x', 50);

        await sut.Invoking(s => s.CreateFolderAsync(longName, "parent-id"))
            .Should().ThrowAsync<OneDrivePathTooLongException>();
    }

    [Fact]
    public async Task UploadFile_Checks_Parent_Path_Once_Per_Parent()
    {
        var getCalls = 0;
        var sut = MakeService((req, ct) =>
        {
            if (req.Method == HttpMethod.Get && req.RequestUri!.AbsolutePath.Contains("parent-id"))
            {
                getCalls++;
                return Task.FromResult(Json("""{"id":"parent-id","name":"Folder","parentReference":{"path":"/drive/root:"}}"""));
            }
            if (req.Method == HttpMethod.Put)
            {
                return Task.FromResult(Json("""{"id":"uploaded-id"}"""));
            }
            return Task.FromResult(Json("""{"id":"unknown"}"""));
        });

        using var content1 = new MemoryStream(new byte[10]);
        using var content2 = new MemoryStream(new byte[10]);

        await sut.UploadFileAsync(content1, "a.txt", "text/plain", "parent-id");
        await sut.UploadFileAsync(content2, "b.txt", "text/plain", "parent-id");

        getCalls.Should().Be(1);
    }

    // ── Exploratory verification (Requirement 5) ──────────────────────────

    /// <summary>
    /// Kiem chung: TokenCredential tung OneDriveReauthRequiredException trong GetToken, dung dung
    /// trong GraphServiceClient roi goi Me.Drive.GetAsync — OneDriveAuthException.Find co giai nen duoc khong?
    /// </summary>
    [Fact]
    public async Task Graph_Surfaces_Custom_TokenCredential_Exception()
    {
        var graphClient = new GraphServiceClient(new ThrowingCredential(), new[] { "https://graph.microsoft.com/.default" });

        Exception? caught = null;
        try
        {
            await graphClient.Me.Drive.GetAsync();
        }
        catch (Exception ex)
        {
            caught = ex;
        }

        caught.Should().NotBeNull("TokenCredential phai tung loi trong qua trinh lay token");
        var found = OneDriveAuthException.Find(caught!);
        found.Should().NotBeNull(
            $"OneDriveAuthException.Find phai giai nen duoc loi; kieu ngoai le thuc te la {caught!.GetType().FullName}, InnerException: {caught.InnerException?.GetType().FullName}");
    }

    /// <summary>
    /// Kiem chung: pipeline mac dinh cua GraphServiceClient (GraphClientFactory.Create) co tu thu lai
    /// 429 kem Retry-After hay khong — ghi nhan so lan goi thuc te, khong doan truoc.
    /// </summary>
    [Fact]
    public async Task Graph_Retries_429_With_RetryAfter_On_Its_Own()
    {
        var callCount = 0;
        var handler = new FakeDelegatingHandler((req, ct) =>
        {
            callCount++;
            if (callCount == 1)
            {
                var resp = new HttpResponseMessage((HttpStatusCode)429);
                resp.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(1));
                return Task.FromResult(resp);
            }
            return Task.FromResult(Json("""{"id":"drive-id"}"""));
        });

        var httpClient = GraphClientFactory.Create(finalHandler: handler);
        var adapter = new HttpClientRequestAdapter(new AnonymousAuthenticationProvider(), httpClient: httpClient);
        var graphClient = new GraphServiceClient(adapter);

        // Khong doan truoc ket qua: pipeline mac dinh cua HttpClientRequestAdapter (khong co
        // Authorization handler vi dung AnonymousAuthenticationProvider) co the KHONG tu thu lai 429 —
        // quan sat thuc te: callCount == 1 va ApiException duoc nem ngay (xem report T4).
        Exception? caught = null;
        try
        {
            await graphClient.Me.Drive.GetAsync();
        }
        catch (Exception ex)
        {
            caught = ex;
        }

        // Ghi nhan quan sat thuc te trong assertion de test con lai y nghia khi hanh vi SDK thay doi:
        // hien tai SDK KHONG tu thu lai (1 request, ApiException 429 duoc nem thang ra ngoai).
        callCount.Should().Be(1);
        caught.Should().BeOfType<Microsoft.Kiota.Abstractions.ApiException>();
    }

    // ── Task 4.5: RetryAfterHandler gan vao pipeline cua GraphServiceClient ─

    /// <summary>
    /// Dung dung ham noi bo OneDriveStorageService.CreateGraphClient ma ca hai nhanh (delegated/app-only)
    /// cua production se goi (Step 3) — khong phai mot pipeline rut gon rieng cua test — voi mot
    /// TokenCredential gia (khong phai AnonymousAuthenticationProvider) de khong lech voi production.
    /// </summary>
    [Fact]
    public async Task GraphClient_Retries_429_Then_Succeeds_On_Direct_Calls()
    {
        var callCount = 0;
        var inner = new FakeDelegatingHandler((req, ct) =>
        {
            callCount++;
            if (callCount == 1)
            {
                var resp = new HttpResponseMessage((HttpStatusCode)429);
                resp.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(1));
                return Task.FromResult(resp);
            }
            return Task.FromResult(Json("""{"id":"drive-id"}"""));
        });
        var graphClient = OneDriveStorageService.CreateGraphClient(new FakeTokenCredential(), inner,
            delay: (ts, ct) => Task.CompletedTask);

        var drive = await graphClient.Me.Drive.GetAsync();

        callCount.Should().BeGreaterThanOrEqualTo(2, "RetryAfterHandler phai tu thu lai 429 truoc khi tra ket qua thanh cong");
        drive.Should().NotBeNull();
        drive!.Id.Should().Be("drive-id");
    }

    /// <summary>
    /// 429 lien tuc vuot qua so lan thu lai toi da: loi cuoi cung phai la ApiException voi status co the
    /// giai nen duoc qua OneDriveAuthErrorClassifier thanh OneDriveTransientAuthException, khong phai mot
    /// loi tho khong xac dinh duoc nguyen nhan.
    /// </summary>
    [Fact]
    public async Task GraphClient_Gives_Up_After_Max_Retries_Throws_Classified_Exception()
    {
        var callCount = 0;
        var inner = new FakeDelegatingHandler((req, ct) =>
        {
            callCount++;
            var resp = new HttpResponseMessage((HttpStatusCode)429);
            resp.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(1));
            return Task.FromResult(resp);
        });
        var graphClient = OneDriveStorageService.CreateGraphClient(new FakeTokenCredential(), inner,
            delay: (ts, ct) => Task.CompletedTask);

        Microsoft.Kiota.Abstractions.ApiException? caught = null;
        try
        {
            await graphClient.Me.Drive.GetAsync();
        }
        catch (Microsoft.Kiota.Abstractions.ApiException ex)
        {
            caught = ex;
        }

        caught.Should().NotBeNull("sau khi het luot thu lai, Kiota phai nem ApiException voi status 429");
        callCount.Should().Be(4, "1 lan goi dau + toi da 3 lan thu lai cua RetryAfterHandler");
        var classified = OneDriveAuthErrorClassifier.Classify((HttpStatusCode)caught!.ResponseStatusCode, null, null);
        classified.Should().BeOfType<OneDriveTransientAuthException>();
    }

    // ── Critical fix review: server config phai thang JSON cho client_id/client_secret ─

    [Fact]
    public void ResolveCredentials_ServerConfig_Wins_Over_Json_When_Both_Present()
    {
        using var doc = JsonDocument.Parse("""{"client_id":"attacker-cid","client_secret":"attacker-secret","refresh_token":"rt"}""");
        var app = new CleanArchCqrs.Application.Common.Models.OneDriveOAuthSettings("server-cid", "server-secret", null);

        var (clientId, clientSecret) = OneDriveStorageService.ResolveCredentials(doc.RootElement, app);

        clientId.Should().Be("server-cid");
        clientSecret.Should().Be("server-secret");
    }

    [Fact]
    public void ResolveCredentials_Falls_Back_To_Json_When_Server_Not_Configured()
    {
        using var doc = JsonDocument.Parse("""{"client_id":"json-cid","client_secret":"json-secret","refresh_token":"rt"}""");
        var app = new CleanArchCqrs.Application.Common.Models.OneDriveOAuthSettings(null, null, null);

        var (clientId, clientSecret) = OneDriveStorageService.ResolveCredentials(doc.RootElement, app);

        clientId.Should().Be("json-cid");
        clientSecret.Should().Be("json-secret");
    }

    // ── IStorageTreeOperations (move/rename/inspect folder & file) ────────

    [Fact]
    public async Task InspectTreeItem_Root_ReturnsFolderWithNullParent()
    {
        var sut = MakeService((req, ct) =>
        {
            req.RequestUri!.AbsolutePath.Should().EndWith("/drives/test-drive-id/root");
            return Task.FromResult(Json("""{"id":"root-item-id","name":"root","folder":{"childCount":2},"root":{}}"""));
        });

        var item = await sut.InspectTreeItemAsync("root", CancellationToken.None);

        item.Id.Should().Be("root-item-id");
        item.ParentId.Should().BeNull();
        item.IsFolder.Should().BeTrue();
    }

    [Fact]
    public async Task ListTreeChildren_FollowsNextLinkAndSkipsDeleted()
    {
        var call = 0;
        var sut = MakeService((req, ct) =>
        {
            call++;
            if (call == 1)
                return Task.FromResult(Json("""{"value":[{"id":"c1","name":"A","folder":{}},{"id":"c2","name":"Trash","deleted":{}}],"@odata.nextLink":"https://graph.microsoft.com/v1.0/drives/test-drive-id/items/f1/children?$skiptoken=2"}"""));
            return Task.FromResult(Json("""{"value":[{"id":"c3","name":"b.pdf","file":{}}]}"""));
        });

        var children = await sut.ListTreeChildrenAsync("f1", CancellationToken.None);

        children.Should().HaveCount(2);
        children[0].Should().Be(new CleanArchCqrs.Application.Common.Interfaces.StorageTreeItem("c1", "f1", "A", true));
        children[1].Should().Be(new CleanArchCqrs.Application.Common.Interfaces.StorageTreeItem("c3", "f1", "b.pdf", false));
    }

    [Fact]
    public async Task RelocateTreeItem_PatchesParentAndName()
    {
        string? patchBody = null;
        var sut = MakeService(async (req, ct) =>
        {
            if (req.Method == HttpMethod.Get && req.RequestUri!.AbsolutePath.EndsWith("/items/item-1"))
                return Json("""{"id":"item-1","name":"OldName","folder":{},"parentReference":{"id":"old-parent","path":"/drive/root:/old"}}""");
            if (req.Method == HttpMethod.Get && req.RequestUri!.AbsolutePath.EndsWith("/items/new-parent"))
                return Json("""{"id":"new-parent","name":"Dest","folder":{},"parentReference":{"path":"/drive/root:"}}""");
            if (req.Method == HttpMethod.Patch && req.RequestUri!.AbsolutePath.EndsWith("/items/item-1"))
            {
                patchBody = await req.Content!.ReadAsStringAsync(ct);
                return Json("""{"id":"item-1","name":"NewName","folder":{},"parentReference":{"id":"new-parent"}}""");
            }
            return Json("""{}""");
        });

        await sut.RelocateTreeItemAsync("item-1", "new-parent", "NewName", CancellationToken.None);

        patchBody.Should().NotBeNull();
        using var doc = JsonDocument.Parse(patchBody!);
        doc.RootElement.GetProperty("name").GetString().Should().Be("NewName");
        doc.RootElement.GetProperty("parentReference").GetProperty("id").GetString().Should().Be("new-parent");
    }

    private sealed class FakeTokenCredential : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken)
            => new("fake-token", DateTimeOffset.UtcNow.AddHours(1));

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken)
            => new(GetToken(requestContext, cancellationToken));
    }

    // ── Inner helper types ────────────────────────────────────────────────

    private sealed class FakeDelegatingHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => handler(request, cancellationToken);
    }

    private sealed class ThrowingCredential : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken)
            => throw new OneDriveReauthRequiredException("test-reauth");

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken)
            => throw new OneDriveReauthRequiredException("test-reauth");
    }
}
