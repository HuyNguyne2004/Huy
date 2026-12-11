namespace CleanArchCqrs.Application.Common.Interfaces;

public interface IChunkAggregateReaderFactory
{
    Task<IRangeObjectStorage> CreateAsync(Guid fileContentVersionId, CancellationToken ct);
}
