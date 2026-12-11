using CleanArchCqrs.Application.Common.Interfaces;

namespace CleanArchCqrs.Infrastructure.AiChat;

public sealed class AiChatOptions : IAiChatContextConfig
{
    public const string SectionName = "AiChat";

    public bool Enabled { get; set; } = false;
    public string Endpoint { get; set; } = "http://ai-chat:8010/";
    public string SharedSecret { get; set; } = "";
    public string Model { get; set; } = "qwen2.5:3b";
    public int TimeoutSeconds { get; set; } = 300;
    public int MaxFilesPerNotebook { get; set; } = 20;
    public int MaxContextChunks { get; set; } = 8;
    public int MaxHistoryTurns { get; set; } = 6;
    public int MaxMessageLength { get; set; } = 2000;
    public int MaxTotalPromptChars { get; set; } = 24000;
    /// <summary>Kích thước tối đa (byte) một file AI được phép đọc. Bind từ AiChat:MaxFileBytes.</summary>
    public long MaxFileBytes { get; set; } = 26_214_400; // 25 MiB
}
