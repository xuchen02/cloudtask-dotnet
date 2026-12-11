using CloudTask.Application.Abstractions;

using FluentValidation;

using Microsoft.EntityFrameworkCore;

namespace CloudTask.Application.Auth;

public sealed record LogoutRequest(string RefreshToken);

public sealed class LogoutValidator : AbstractValidator<LogoutRequest>
{
    public LogoutValidator() => RuleFor(r => r.RefreshToken).NotEmpty().MaximumLength(RefreshValidator.RefreshTokenMaxLength);
}

public sealed class LogoutHandler(IAppDbContext db, ITokenService tokens, TimeProvider clock)
{
    /// <summary>
    /// Ends the session the refresh token belongs to (its whole family). Idempotent, and silent when the
    /// token is unknown or belongs to someone else, so the endpoint reveals nothing about other tokens.
    /// </summary>
    public async Task HandleAsync(Guid userId, LogoutRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var tokenHash = tokens.HashRefreshToken(request.RefreshToken);
        var familyId = await db.RefreshTokens
            .Where(t => t.TokenHash == tokenHash && t.UserId == userId)
            .Select(t => (Guid?)t.FamilyId)
            .SingleOrDefaultAsync(cancellationToken);

        if (familyId is null)
        {
            return;
        }

        var now = clock.GetUtcNow();
        await db.RefreshTokens
            .Where(t => t.FamilyId == familyId && t.RevokedAt == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(t => t.RevokedAt, now), cancellationToken);
    }
}