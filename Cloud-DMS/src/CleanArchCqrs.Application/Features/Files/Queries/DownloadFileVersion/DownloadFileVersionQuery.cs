using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Files.Queries.DownloadFile;
using MediatR;

namespace CleanArchCqrs.Application.Features.Files.Queries.DownloadFileVersion;

public sealed record DownloadFileVersionQuery(Guid FileId, long DocumentVersion) : IRequest<Result<DownloadFileResult>>;
