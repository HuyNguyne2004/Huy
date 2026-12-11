using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Files.DTOs;
using MediatR;

namespace CleanArchCqrs.Application.Features.Files.Commands.RollbackFileVersion;

public sealed record RollbackFileVersionCommand(Guid FileId, long TargetVersion) : IRequest<Result<FileEntryDto>>;
