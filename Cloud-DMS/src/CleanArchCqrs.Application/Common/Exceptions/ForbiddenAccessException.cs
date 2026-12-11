namespace CleanArchCqrs.Application.Common.Exceptions;

public sealed class ForbiddenAccessException() : Exception("Bạn không có quyền thực hiện thao tác này.");
