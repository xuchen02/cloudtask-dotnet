using CloudTask.Application.Abstractions;
using CloudTask.Application.Common;
using CloudTask.Domain.Users;

using FluentValidation;

using Microsoft.EntityFrameworkCore;

namespace CloudTask.Application.Users;

public sealed record RegisterUserRequest(string Email, string Password, string DisplayName);

/// <summary>
/// Input rules checked before the use case runs (400 with field errors).
/// Password policy follows NIST SP 800-63B: length matters, composition rules do not.
/// </summary>
public sealed class RegisterUserValidator : AbstractValidator<RegisterUserRequest>
{
    public const int PasswordMinLength = 12;

    /// <summary>Upper bound so nobody can make the server hash megabytes of input.</summary>
    public const int PasswordMaxLength = 128;

    public RegisterUserValidator()
    {
        RuleFor(r => r.Email).NotEmpty().MaximumLength(User.EmailMaxLength).EmailAddress();
        RuleFor(r => r.Password).NotEmpty().Length(PasswordMinLength, PasswordMaxLength);
        RuleFor(r => r.DisplayName).NotEmpty().MaximumLength(User.DisplayNameMaxLength);
    }
}

public sealed class RegisterUserHandler(IAppDbContext db, IPasswordHasher passwordHasher, TimeProvider clock)
{
    public async Task<UserResponse> HandleAsync(RegisterUserRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var email = User.NormalizeEmail(request.Email);

        // Friendly early answer. The unique index still decides if two registrations race.
        if (await db.Users.AnyAsync(u => u.Email == email, cancellationToken))
        {
            throw new ConflictException("An account with this email already exists.");
        }

        var user = User.Register(email, passwordHasher.Hash(request.Password), request.DisplayName, clock.GetUtcNow());
        db.Users.Add(user);
        await db.SaveChangesAsync(cancellationToken);

        return UserResponse.From(user);
    }
}