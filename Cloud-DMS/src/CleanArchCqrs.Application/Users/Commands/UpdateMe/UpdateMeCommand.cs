using CleanArchCqrs.Application.Common.Models;
using MediatR;

namespace CleanArchCqrs.Application.Users.Commands.UpdateMe;

public sealed record UpdateMeCommand(
    string FirstName,
    string LastName,
    string? PhoneNumber,
    string? JobTitle,
    string? Location,
    string? Timezone) : IRequest<Result>;
