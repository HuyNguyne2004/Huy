using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Files.AiChat.DTOs;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CleanArchCqrs.Infrastructure.AiChat;

public sealed class HttpAiChatService(
    HttpClient httpClient,
    IOptions<AiChatOptions> options,
    ILogger<HttpAiChatService> logger) : IAiChatService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private sealed record SidecarWireEvent(
        [property: JsonPropertyName("type")] string Type,
        [property: JsonPropertyName("text")] string? Text,
        [property: JsonPropertyName("full_response")] string? FullResponse,
        [property: JsonPropertyName("fullResponse")] string? FullResponseCamel,
        [property: JsonPropertyName("code")] string? Code,
        [property: JsonPropertyName("message")] string? Message);

    public async IAsyncEnumerable<AiChatSidecarEvent> StreamChatAsync(
        AiChatSidecarRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var opts = options.Value;
        if (!opts.Enabled)
        {
            yield return new AiChatSidecarEvent("error", Code: "AI_CHAT_DISABLED", Message: "AI Chat integration is disabled.");
            yield break;
        }

        var baseUri = new Uri(opts.Endpoint.EndsWith('/') ? opts.Endpoint : opts.Endpoint + "/");
        var targetUri = new Uri(baseUri, "internal/chat/stream");

        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, targetUri)
        {
            Content = JsonContent.Create(request, options: JsonOptions)
        };
        httpRequest.Headers.Add("X-Internal-Secret", opts.SharedSecret);
        httpRequest.Headers.Accept.ParseAdd("text/event-stream");

        HttpResponseMessage? response = null;
        AiChatSidecarEvent? connectError = null;
        try
        {
            response = await httpClient.SendAsync(httpRequest, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            yield break;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to reach ai-chat sidecar at {Endpoint}", baseUri.Host);
            connectError = new AiChatSidecarEvent("error", Code: "AI_SIDECAR_UNAVAILABLE", Message: "AI service is temporarily unavailable.");
        }

        if (connectError is not null || response is null)
        {
            yield return connectError ?? new AiChatSidecarEvent("error", Code: "AI_SIDECAR_UNAVAILABLE", Message: "AI service is temporarily unavailable.");
            yield break;
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("ai-chat sidecar returned HTTP {StatusCode}", (int)response.StatusCode);
                yield return new AiChatSidecarEvent("error", Code: $"AI_SIDECAR_{(int)response.StatusCode}", Message: "AI service returned an error.");
                yield break;
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var reader = new StreamReader(stream);

            while (!cancellationToken.IsCancellationRequested)
            {
                string? line;
                try
                {
                    line = await reader.ReadLineAsync(cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    yield break;
                }

                if (line is null)
                {
                    break;
                }

                if (string.IsNullOrWhiteSpace(line) || !line.StartsWith("data:", StringComparison.Ordinal))
                {
                    continue;
                }

                var json = line["data:".Length..].Trim();
                if (string.IsNullOrEmpty(json))
                {
                    continue;
                }

                SidecarWireEvent? wire = null;
                try
                {
                    wire = JsonSerializer.Deserialize<SidecarWireEvent>(json, JsonOptions);
                }
                catch (JsonException ex)
                {
                    logger.LogWarning(ex, "Malformed SSE event from ai-chat sidecar");
                    continue;
                }

                if (wire is null)
                {
                    continue;
                }

                yield return new AiChatSidecarEvent(
                    wire.Type == "chunk" ? "token" : wire.Type,
                    wire.Text,
                    wire.FullResponse ?? wire.FullResponseCamel,
                    wire.Code,
                    wire.Message);

                if (wire.Type is "done" or "error")
                {
                    yield break;
                }
            }
        }
    }
}
