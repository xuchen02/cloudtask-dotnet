using CloudTask.Application.Abstractions;
using CloudTask.Domain.Users;

using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace CloudTask.Infrastructure.Security;

/// <summary>
/// ASP.NET Core Identity's hasher: PBKDF2 with HMAC-SHA512, a random 128-bit salt per password,
/// and the algorithm parameters stored inside the hash so they can be raised later (ADR-004).
/// </summary>
internal sealed class IdentityPasswordHasher : IPasswordHasher
{
    /// <summary>OWASP Password Storage Cheat Sheet recommendation for PBKDF2-HMAC-SHA512.</summary>
    public const int IterationCount = 210_000;

    private readonly PasswordHasher<User> _hasher = new(Options.Create(new PasswordHasherOptions
    {
        CompatibilityMode = PasswordHasherCompatibilityMode.IdentityV3,
        IterationCount = IterationCount,
    }));

    public string Hash(string password) => _hasher.HashPassword(user: null!, password);

    public PasswordCheck Verify(string passwordHash, string providedPassword) =>
        _hasher.VerifyHashedPassword(user: null!, passwordHash, providedPassword) switch
        {
            PasswordVerificationResult.Success => PasswordCheck.Success,
            PasswordVerificationResult.SuccessRehashNeeded => PasswordCheck.SuccessRehashNeeded,
            _ => PasswordCheck.Failed,
        };
}