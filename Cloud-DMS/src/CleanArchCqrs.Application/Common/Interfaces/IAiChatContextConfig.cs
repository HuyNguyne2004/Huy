namespace CleanArchCqrs.Application.Common.Interfaces;

public interface IAiChatContextConfig
{
    string Model { get; }
    int MaxFilesPerNotebook { get; }
    int MaxContextChunks { get; }
    int MaxHistoryTurns { get; }
    int MaxMessageLength { get; }
    int MaxTotalPromptChars { get; }
    /// <summary>Kích thước tối đa (byte) một file AI được phép đọc. Mặc định 25 MiB.</summary>
    long MaxFileBytes { get; }
}
