namespace CleanArchCqrs.Application.Features.Files.Archives;

public static class ZipStoragePolicy
{
    public const long MaxMemberBytes = 5L * 1024 * 1024 * 1024 * 1024;
    public static bool IsKind(string? kind) => kind is "file" or "folder" or "batch";
}
