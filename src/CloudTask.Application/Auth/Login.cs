using CloudTask.Application.Abstractions;
using CloudTask.Application.Common;
using CloudTask.Domain.Users;

using FluentValidation;

using Microsoft.EntityFrameworkCore;

namespace CloudTask.Application.Auth;

public sealed record LoginRequest(string Email, string Password);

public sealed class LoginValidator : AbstractValidator<LoginRequest>
{
    public LoginValidator()
    {
        RuleFor(r => r.Email).NotEmpty().MaximumLength(User.EmailMaxLength).EmailAddress();
        RuleFor(r => r.Password).NotEmpty().MaximumLength(Users.RegisterUserValidator.PasswordMaxLength);
    }
}

public sealed class LoginHandler(IAppDbContext db, IPasswordHasher passwordHasher, TokenIssuer tokenIssuer)
{
    /// <summary>Same answer for "no such user" and "wrong password", so it cannot be used to find accounts.</summary>
    public const string InvalidCredentialsMessage = "Invalid email or password.";

    private static string? s_dummyHash;

    public async Task<AuthTokensResponse> HandleAsync(LoginRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var email = User.NormalizeEmail(request.Email);
        var user = await db.Users.SingleOrDefaultAsync(u => u.Email == email, cancellationToken);

        if (user is null)
        {
            // Spend the same hashing time as a real check, so response time does not reveal unknown emails.
            passwordHasher.Verify(s_dummyHash ??= passwordHasher.Hash("timing-equalizer-not-a-password"), request.Password);
            throw new UnauthorizedException(InvalidCredentialsMessage);
        }

        var check = passwordHasher.Verify(user.PasswordHash, request.Password);
        if (check == PasswordCheck.Failed)
        {
            throw new UnauthorizedException(InvalidCredentialsMessage);
        }

        if (check == PasswordCheck.SuccessRehashNeeded)
        {
            // Hashed with older (weaker) settings: upgrade now that we know the password.
            user.ChangePasswordHash(passwordHasher.Hash(request.Password));
        }

        var response = tokenIssuer.Issue(user, familyId: Guid.CreateVersion7());
        await db.SaveChangesAsync(cancellationToken);
        return response;
    }
}