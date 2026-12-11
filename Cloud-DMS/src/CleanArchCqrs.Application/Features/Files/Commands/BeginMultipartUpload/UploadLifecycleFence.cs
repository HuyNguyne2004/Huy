using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.Files.Commands.BeginMultipartUpload;

public static class UploadLifecycleFence
{
    public static async Task AcquireForUploadAsync(IApplicationDbContext db, Guid actorId, Guid quotaUserId, CancellationToken ct)
    {
        foreach (var id in new[] { actorId, quotaUserId }.Where(id => id != Guid.Empty).Distinct().OrderBy(id => id))
            await AcquireAsync(db, id, ct);
    }
    public static async Task AcquireAsync(IApplicationDbContext db, Guid userId, CancellationToken ct, bool allowInactive = false)
    {
        var user = db.Database.IsRelational()
            ? (await db.Users.FromSqlInterpolated($"SELECT * FROM `Users` WHERE `Id` = {userId} FOR UPDATE")
                .IgnoreQueryFilters().AsNoTracking().ToArrayAsync(ct)).SingleOrDefault()
            : await db.Users.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(u => u.Id == userId, ct);
        if (user is null || !allowInactive && !user.IsActive) throw new AuthorizationChangedException();
    }
}
