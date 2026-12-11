using CloudTask.Domain.Users;

namespace CloudTask.Application.Users;

/// <summary>Public view of a user. Never contains the password hash.</summary>
public sealed record UserResponse(Guid Id, string Email, string DisplayName, DateTimeOffset CreatedAt)
{
    public static UserResponse From(User user) => new(user.Id, user.Email, user.DisplayName, user.CreatedAt);
}