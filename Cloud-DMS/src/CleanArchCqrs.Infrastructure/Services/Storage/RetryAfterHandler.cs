using System.Net;

namespace CleanArchCqrs.Infrastructure.Services.Storage;

/// <summary>
/// DelegatingHandler riêng, trách nhiệm duy nhất: thử lại tối đa 3 lần khi gặp 429/503,
/// chờ theo header Retry-After (giây hoặc ngày giờ tuyệt đối), tối đa 30 giây mỗi lần.
/// Không liên quan tới logic refresh token — credential chỉ bọc HttpClient với handler này.
/// </summary>
public sealed class RetryAfterHandler : DelegatingHandler
{
    private const int MaxRetries = 3;
    private static readonly TimeSpan MaxDelay = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan DefaultDelay = TimeSpan.FromSeconds(1);

    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    public RetryAfterHandler(HttpMessageHandler? innerHandler = null, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        InnerHandler = innerHandler ?? new HttpClientHandler();
        // Tham số delay cho phép test thay thế Task.Delay thật bằng một cú giả lập không ngủ.
        _delay = delay ?? Task.Delay;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            var requestToSend = attempt == 0 ? request : await CloneAsync(request, cancellationToken);
            var response = await base.SendAsync(requestToSend, cancellationToken);

            var isRetryable = response.StatusCode == HttpStatusCode.TooManyRequests || (int)response.StatusCode == 503;
            if (!isRetryable || attempt >= MaxRetries)
            {
                return response;
            }

            var delay = GetRetryAfterDelay(response) ?? DefaultDelay;
            if (delay > MaxDelay)
            {
                delay = MaxDelay;
            }

            response.Dispose();
            await _delay(delay, cancellationToken);
        }
    }

    private static TimeSpan? GetRetryAfterDelay(HttpResponseMessage response)
    {
        var retryAfter = response.Headers.RetryAfter;
        if (retryAfter is null)
        {
            return null;
        }

        if (retryAfter.Delta.HasValue)
        {
            return retryAfter.Delta.Value;
        }

        if (retryAfter.Date.HasValue)
        {
            var delta = retryAfter.Date.Value - DateTimeOffset.UtcNow;
            return delta > TimeSpan.Zero ? delta : TimeSpan.Zero;
        }

        return null;
    }

    // HttpRequestMessage chỉ gửi được một lần; cần nhân bản (kèm nội dung) để thử lại.
    private static async Task<HttpRequestMessage> CloneAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var clone = new HttpRequestMessage(request.Method, request.RequestUri)
        {
            Version = request.Version
        };

        if (request.Content is not null)
        {
            var bytes = await request.Content.ReadAsByteArrayAsync(cancellationToken);
            var content = new ByteArrayContent(bytes);
            foreach (var header in request.Content.Headers)
            {
                content.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }
            clone.Content = content;
        }

        foreach (var header in request.Headers)
        {
            clone.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        foreach (var option in request.Options)
        {
            clone.Options.Set(new HttpRequestOptionsKey<object?>(option.Key), option.Value);
        }

        return clone;
    }
}
