using CloudDms.Auth.Application.Common.Interfaces;
using CloudDms.Auth.Application.Common.Models;
using CloudDms.Auth.Application.Features.Google;
using CloudDms.Auth.Application.Features.Login;
using CloudDms.Auth.Domain.Entities;
using CloudDms.Auth.Infrastructure.Persistence;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;
using CloudDms.Auth.API.Controllers;
using CloudDms.Auth.API.Security;
using CloudDms.Auth.Infrastructure.Google;
using Microsoft.Extensions.Logging.Abstractions;

namespace AuthService.UnitTests.Google;

/// <summary>Unit tests: Google auth flow goes through the 2FA gate.</summary>
public sealed class GoogleTwoFactorTests
{
    private sealed class Setup : IDisposable
    {
        private readonly SqliteConnection _connection = new("Data Source=:memory:");
        public AuthDbContext Db { get; }
        public Guid UserId { get; } = Guid.NewGuid();
        public CapturePendingTokens PendingTokens { get; } = new();
        public NoopTotpAttempts TotpAttempts { get; } = new();

        public Setup(string email, bool seedTwoFactor = false, bool ready = true)
        {
            _connection.Open();
            Db = new(new DbContextOptionsBuilder<AuthDbContext>().UseSqlite(_connection).Options);
            Db.Database.EnsureCreated();
            Db.Identities.Add(new AuthIdentity
            {
                UserId = UserId, NormalizedEmail = email.ToUpperInvariant(),
                IsActive = true, Ready = ready, Version = 1
            });
            if (seedTwoFactor)
                Db.TwoFactors.Add(new AuthTwoFactor { UserId = UserId, IsConfirmed = true, SecretEncrypted = [1, 2, 3], LastUsedStep = 0 });
            Db.SaveChanges();
        }

        public void LinkSub(string sub = "subject")
        {
            Db.ExternalIdentities.Add(new() { Id = Guid.NewGuid(), UserId = UserId, Issuer = "https://accounts.google.com", Subject = sub });
            Db.SaveChanges();
        }

        public Task<LoginResult> RunCallback(GoogleLoginMode mode, Guid? linkUserId = null, string? invitationToken = null)
        {
            var store = new GoogleBusinessRulesTests.Store();
            store.SetMode(mode, linkUserId, invitationToken);
            var handler = new CompleteGoogleLoginCommandHandler(
                Db,
                new GoogleBusinessRulesTests.Provider { Identity = new("https://accounts.google.com", "subject", "user@gmail.com", true, null) },
                store,
                new GoogleBusinessRulesTests.States(),
                new GoogleBusinessRulesTests.Sessions(),
                TimeProvider.System,
                new GooglePolicyOptions(),
                new MutationKey(),
                new Publication(),
                new Provisioning(),
                new NoopAttempts(),
                PendingTokens,
                TotpAttempts);
            return handler.Handle(new("code", "state", "cookie"), default);
        }

        public (GoogleAuthController controller, HttpResponse response) BuildController()
        {
            var options = new GoogleOidcOptions("cid", "csec", "https://auth.test/api/auth/google/callback", "https://fe.test/");
            var fakeSender = new FakeSenderWithTwoFactor(this);
            var controller = new GoogleAuthController(fakeSender, new RefreshCookieWriter(), new PendingCookieWriter(), options, new FakeTokenValidator(), TimeProvider.System, NullLogger<GoogleAuthController>.Instance);
            var httpContext = new DefaultHttpContext();
            httpContext.Request.Cookies = new FakeCookies("cookie");
            controller.ControllerContext = new ControllerContext { HttpContext = httpContext };
            return (controller, httpContext.Response);
        }

        public void Dispose() { Db.Dispose(); _connection.Dispose(); }
    }

    // ── Tests ─────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(GoogleLoginMode.Login)]
    [InlineData(GoogleLoginMode.Link)]
    [InlineData(GoogleLoginMode.Invitation)]
    public async Task Google_ConfirmedTwoFactor_ReturnsPendingToken_NoSession(GoogleLoginMode mode)
    {
        using var setup = new Setup("user@gmail.com", seedTwoFactor: true, ready: true);
        setup.LinkSub("subject");

        // Seed invitation for Invitation mode
        if (mode == GoogleLoginMode.Invitation)
        {
            var invToken = "aabbccddeeff00112233445566778899aabbccddeeff00112233445566778899";
            var invId = Guid.NewGuid();
            setup.Db.Invitations.Add(new Invitation
            {
                Id = invId, UserId = setup.UserId,
                TokenHash = CloudDms.Auth.Application.Common.TokenHasher.Sha256Hex(invToken),
                Type = "EmployeeInvitation", ExpiresAt = DateTimeOffset.UtcNow.AddDays(7)
            });
            setup.Db.OutboxMessages.Add(new AuthOutboxMessage
            {
                OperationId = Guid.NewGuid(), UserId = setup.UserId, Kind = "IdentityProvisioned",
                Version = 1, PayloadHash = "x", Payload = "{}", Result = "{}",
                CreatedAt = DateTimeOffset.UtcNow, PublishedAt = DateTimeOffset.UtcNow, ProjectionAppliedAt = DateTimeOffset.UtcNow
            });
            await setup.Db.SaveChangesAsync();

            var linkId = mode == GoogleLoginMode.Link ? setup.UserId : (Guid?)null;
            var result = await setup.RunCallback(mode, linkUserId: linkId, invitationToken: invToken);

            Assert.False(result.IsCompleted);
            Assert.NotNull(result.PendingToken);
            Assert.Single(setup.PendingTokens.Stored);
            Assert.Equal(setup.UserId, setup.PendingTokens.Stored[0].UserId);
        }
        else
        {
            var linkUserId = mode == GoogleLoginMode.Link ? setup.UserId : (Guid?)null;
            var result = await setup.RunCallback(mode, linkUserId: linkUserId);

            Assert.False(result.IsCompleted);
            Assert.NotNull(result.PendingToken);
            Assert.Single(setup.PendingTokens.Stored);
            Assert.Equal(setup.UserId, setup.PendingTokens.Stored[0].UserId);
        }
    }

    [Fact]
    public async Task Google_AutoLinkPath_AlsoGoesThroughTwoFactorGate()
    {
        // Auto-link: account exists but no external identity — handler creates the link then checks 2FA.
        using var setup = new Setup("user@gmail.com", seedTwoFactor: true);
        // No LinkSub — triggers the auto-link code path.

        var result = await setup.RunCallback(GoogleLoginMode.Login);

        Assert.False(result.IsCompleted);
        Assert.NotNull(result.PendingToken);
        Assert.Single(setup.PendingTokens.Stored);
    }

    [Fact]
    public async Task Google_NoTwoFactorRecord_StillOneStep()
    {
        using var setup = new Setup("user@gmail.com", seedTwoFactor: false);
        setup.LinkSub("subject");

        var result = await setup.RunCallback(GoogleLoginMode.Login);

        Assert.True(result.IsCompleted);
        Assert.NotNull(result.Tokens);
        Assert.Empty(setup.PendingTokens.Stored);
    }

    [Fact]
    public async Task Callback_DoesNotPutPendingTokenInRedirectUrl()
    {
        using var setup = new Setup("user@gmail.com", seedTwoFactor: true);
        setup.LinkSub("subject");

        var (controller, response) = setup.BuildController();
        var result = await controller.Callback("code", "state", default) as RedirectResult;

        Assert.NotNull(result);
        // pendingToken must NOT appear in the redirect URL
        Assert.DoesNotContain("pending", result.Url, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("token", result.Url, StringComparison.OrdinalIgnoreCase);
        // Redirect must go to the 2FA page
        Assert.Contains("/2fa", result.Url, StringComparison.OrdinalIgnoreCase);
        // Cookie must have been set
        Assert.True(response.Headers.ContainsKey("Set-Cookie"));
        var setCookie = string.Join("; ", response.Headers["Set-Cookie"].ToArray());
        Assert.Contains(PendingCookieWriter.Name, setCookie, StringComparison.OrdinalIgnoreCase);
    }

    // ── Stubs ─────────────────────────────────────────────────────────────────

    public sealed class CapturePendingTokens : IPendingTokenStore
    {
        public List<(string Token, Guid UserId)> Stored { get; } = [];
        public Task StoreAsync(string token, Guid userId, CancellationToken ct) { Stored.Add((token, userId)); return Task.CompletedTask; }
        public Task<Guid?> ConsumeAsync(string token, CancellationToken ct) => Task.FromResult<Guid?>(null);
    }

    public sealed class NoopTotpAttempts : ITotpAttemptStore
    {
        public Task<TotpAttemptState> GetAsync(Guid userId, CancellationToken ct) => Task.FromResult(new TotpAttemptState(true, 0, null));
        public Task<TotpAttemptState> CompleteAsync(Guid userId, bool valid, CancellationToken ct) => GetAsync(userId, ct);
    }

    private sealed class NoopAttempts : ILoginAttemptStore
    {
        public Task<LoginAttemptState> GetAsync(string key, CancellationToken ct) => Task.FromResult(new LoginAttemptState(true, 0, null));
        public Task<LoginAttemptState> CompleteAsync(string key, bool valid, CancellationToken ct) => GetAsync(key, ct);
    }

    private sealed class MutationKey : ICredentialMutationKey { public string Hash(string input) => "keyhash"; }
    private sealed class Publication : IIdentityPublication { public Task PublishAsync(Guid userId, CancellationToken ct) => Task.CompletedTask; }
    private sealed class Provisioning : IProvisioningReadiness { public Task AssertReadyAsync(Guid userId, long v, CancellationToken ct) => Task.CompletedTask; }

    private sealed class FakeSenderWithTwoFactor(Setup setup) : MediatR.ISender
    {
        public async Task<TResponse> Send<TResponse>(MediatR.IRequest<TResponse> request, CancellationToken ct = default)
        {
            if (request is CompleteGoogleLoginCommand cmd)
            {
                var store = new GoogleBusinessRulesTests.Store();
                store.SetMode(GoogleLoginMode.Login);
                var handler = new CompleteGoogleLoginCommandHandler(
                    setup.Db,
                    new GoogleBusinessRulesTests.Provider { Identity = new("https://accounts.google.com", "subject", "user@gmail.com", true, null) },
                    store,
                    new GoogleBusinessRulesTests.States(),
                    new GoogleBusinessRulesTests.Sessions(),
                    TimeProvider.System,
                    new GooglePolicyOptions(),
                    new MutationKey(),
                    new Publication(),
                    new Provisioning(),
                    new NoopAttempts(),
                    setup.PendingTokens,
                    setup.TotpAttempts);
                var result = await handler.Handle(cmd, ct);
                return (TResponse)(object)result;
            }
            throw new NotSupportedException();
        }
        public Task Send<TRequest>(TRequest request, CancellationToken ct = default) where TRequest : MediatR.IRequest => throw new NotSupportedException();
        public IAsyncEnumerable<TResponse> CreateStream<TResponse>(MediatR.IStreamRequest<TResponse> request, CancellationToken ct = default) => throw new NotSupportedException();
        public IAsyncEnumerable<object?> CreateStream(object request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<object?> Send(object request, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class FakeTokenValidator : IAccessTokenValidator
    {
        public Guid? Validate(string token) => Guid.Empty;
    }

    private sealed class FakeCookies(string correlationValue) : IRequestCookieCollection
    {
        private readonly Dictionary<string, string> _data = new()
        {
            [GoogleAuthController.CorrelationName] = correlationValue
        };
        public string? this[string key] => _data.GetValueOrDefault(key);
        public int Count => _data.Count;
        public ICollection<string> Keys => _data.Keys;
        public bool ContainsKey(string key) => _data.ContainsKey(key);
        public bool TryGetValue(string key, out string? value) => _data.TryGetValue(key, out value);
        public IEnumerator<KeyValuePair<string, string>> GetEnumerator() => _data.GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
