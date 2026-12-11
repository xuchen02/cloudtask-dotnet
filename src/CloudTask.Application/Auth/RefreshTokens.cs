using CloudTask.Application.Abstractions;
using CloudTask.Application.Common;

using FluentValidation;

using Microsoft.EntityFrameworkCore;

namespace CloudTask.Application.Auth;

public sealed record RefreshRequest(string RefreshToken);

public sealed class RefreshValidator : AbstractValidator<RefreshRequest>
{
    public const int RefreshTokenMaxLength = 200;

    public RefreshValidator() => RuleFor(r => r.RefreshToken).NotEmpty().MaximumLength(RefreshTokenMaxLength);
}

public sealed class RefreshHandler(IAppDbContext db, ITokenService tokens, TokenIssuer tokenIssuer, TimeProvider clock)
{
    public const string InvalidTokenMessage = "The refresh token is invalid or expired.";

    public async Task<AuthTokensResponse> HandleAsync(RefreshRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var now = clock.GetUtcNow();
        var tokenHash = tokens.HashRefreshToken(request.RefreshToken);
        var current = await db.RefreshTokens.SingleOrDefaultAsync(t => t.TokenHash == tokenHash, cancellationToken)
            ?? throw new UnauthorizedException(InvalidTokenMessage);

        if (current.IsRevoked)
        {
            // A rotated token came back: either the client misbehaves or someone stole it.
            // We cannot tell who is legitimate, so the whole session (family) is ended.
            await RevokeFamilyAsync(current.FamilyId, now, cancellationToken);
            throw new UnauthorizedException(InvalidTokenMessage);
        }

        if (current.IsExpired(now))
        {
            throw new UnauthorizedException(InvalidTokenMessage);
        }

        var user = await db.Users.SingleOrDefaultAsync(u => u.Id == current.UserId, cancellationToken)
            ?? throw new UnauthorizedException(InvalidTokenMessage);

        current.Revoke(now);
        var response = tokenIssuer.Issue(user, current.FamilyId);

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException exception)
        {
            // Another request rotated this token first (row version changed). Only one may win.
            throw new UnauthorizedException(InvalidTokenMessage, exception);
        }

        return response;
    }

    private async Task RevokeFamilyAsync(Guid familyId, DateTimeOffset now, CancellationToken cancellationToken) =>
        await db.RefreshTokens
            .Where(t => t.FamilyId == familyId && t.RevokedAt == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(t => t.RevokedAt, now), cancellationToken);
}