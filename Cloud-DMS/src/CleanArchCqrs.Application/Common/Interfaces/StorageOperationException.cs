namespace CleanArchCqrs.Application.Common.Interfaces;

public sealed class StorageOperationException(string code) : InvalidOperationException(code);
