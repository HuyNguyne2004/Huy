namespace CleanArchCqrs.Application.Common.Exceptions;

/// <summary>
/// OneDrive/SharePoint tu choi duong dan (thu muc cha + ten item) vuot 400 ky tu da decode.
/// Nem truoc khi goi Graph de tranh mot request chac chan se bi tu choi phia server.
/// </summary>
public sealed class OneDrivePathTooLongException(int length)
    : Exception($"Duong dan OneDrive vuot qua 400 ky tu cho phep (do dai: {length}).")
{
    public int Length { get; } = length;
}
