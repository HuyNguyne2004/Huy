using CleanArchCqrs.Application.Common.Models;
using MediatR;

namespace CleanArchCqrs.Application.Features.Files.Queries.GetFileVersions;

public sealed record GetFileVersionsQuery(Guid FileId) : IRequest<Result<List<FileVersionDto>>>;
