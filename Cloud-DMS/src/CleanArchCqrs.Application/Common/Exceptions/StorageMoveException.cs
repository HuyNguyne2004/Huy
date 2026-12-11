namespace CleanArchCqrs.Application.Common.Exceptions;

public sealed class StorageMoveException(Guid operationId, bool recoveryRequired) : Exception("Storage move did not complete.")
{
    public Guid OperationId { get; } = operationId;
    public bool RecoveryRequired { get; } = recoveryRequired;
}
