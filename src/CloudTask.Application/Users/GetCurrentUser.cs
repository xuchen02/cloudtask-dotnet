using CloudTask.Application.Abstractions;
using CloudTask.Application.Common;

using Microsoft.EntityFrameworkCore;

namespace CloudTask.Application.Users;

public sealed class GetCurrentUserHandler(IAppDbContext db)
{
    public async Task<UserResponse> HandleAsync(Guid userId, CancellationToken cancellationToken)
    {
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == userId, cancellationToken)
            ?? throw new NotFoundException("User not found.");

        return UserResponse.From(user);
    }
}