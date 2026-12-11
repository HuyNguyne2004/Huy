using CleanArchCqrs.Application.Common.Interfaces;
using MediatR;

namespace CleanArchCqrs.Application.Features.Files.Archives;

public sealed record GetArchiveUploadContext(Guid FileId) : IRequest<ArchiveUploadContext>;
public sealed record AddArchiveFiles(Guid FileId, long ExpectedVersion, string Path, string Conflict,
    string Key, IReadOnlyList<ArchiveSource> Files, IReadOnlyList<string> Directories) : IRequest<ArchiveUpdateStatus>;
public sealed record GetArchiveUpdateStatus(Guid OperationId) : IRequest<ArchiveUpdateStatus?>;
public sealed record CancelArchiveUpdate(Guid OperationId) : IRequest<bool>;

public sealed class ArchiveUpdateCommands(ArchiveUpdateService service, IFileAccessContextResolver context) :
    IRequestHandler<GetArchiveUploadContext, ArchiveUploadContext>, IRequestHandler<AddArchiveFiles, ArchiveUpdateStatus>,
    IRequestHandler<GetArchiveUpdateStatus, ArchiveUpdateStatus?>, IRequestHandler<CancelArchiveUpdate, bool>
{
    public async Task<ArchiveUploadContext> Handle(GetArchiveUploadContext request, CancellationToken ct) =>
        await service.ContextAsync(await context.ResolveContextAsync(ct), request.FileId, ct);
    public async Task<ArchiveUpdateStatus> Handle(AddArchiveFiles request, CancellationToken ct) =>
        await service.StartAsync(await context.ResolveContextAsync(ct), request.FileId, request.ExpectedVersion,
            request.Path, request.Conflict, request.Key, request.Files, request.Directories, ct);
    public async Task<ArchiveUpdateStatus?> Handle(GetArchiveUpdateStatus request, CancellationToken ct) =>
        await service.StatusAsync(await context.ResolveContextAsync(ct), request.OperationId, ct);
    public async Task<bool> Handle(CancelArchiveUpdate request, CancellationToken ct) =>
        await service.CancelAsync(await context.ResolveContextAsync(ct), request.OperationId, ct);
}
