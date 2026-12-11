using CleanArchCqrs.Application.Features.Files.AiChat.DTOs;

namespace CleanArchCqrs.Application.Common.Interfaces;

public interface IAiChatService
{
    IAsyncEnumerable<AiChatSidecarEvent> StreamChatAsync(
        AiChatSidecarRequest request,
        CancellationToken cancellationToken);
}
