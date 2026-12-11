using System.Security.Claims;

using Microsoft.IdentityModel.JsonWebTokens;

namespace CloudTask.Api.Auth;

internal static class ClaimsPrincipalExtensions
{
    /// <summary>The authenticated user's id from the <c>sub</c> claim. Only call on endpoints that require authentication.</summary>
    public static Guid GetUserId(this ClaimsPrincipal principal) =>
        Guid.TryParse(principal.FindFirstValue(JwtRegisteredClaimNames.Sub), out var userId)
            ? userId
            : throw new InvalidOperationException("Authenticated principal has no valid 'sub' claim.");
}