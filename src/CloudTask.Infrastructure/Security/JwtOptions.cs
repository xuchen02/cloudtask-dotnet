using Microsoft.Extensions.Options;

namespace CloudTask.Infrastructure.Security;

/// <summary>
/// Settings for issuing and validating access tokens (section <c>Jwt</c>).
/// The signing key is a secret: user-secrets locally, an environment variable / Key Vault in Azure, never appsettings.
/// </summary>
public sealed class JwtOptions
{
    public const string SectionName = "Jwt";

    public string Issuer { get; set; } = string.Empty;

    public string Audience { get; set; } = string.Empty;

    /// <summary>Base64-encoded HMAC-SHA256 key of at least 256 bits (32 bytes).</summary>
    public string SigningKey { get; set; } = string.Empty;

    public int AccessTokenMinutes { get; set; } = 15;

    public int RefreshTokenDays { get; set; } = 7;

    public byte[] GetSigningKeyBytes() => Convert.FromBase64String(SigningKey);
}

/// <summary>Runs at startup (ValidateOnStart): a missing or weak key stops the API instead of issuing weak tokens.</summary>
public sealed class JwtOptionsValidator : IValidateOptions<JwtOptions>
{
    public const int MinimumKeyBytes = 32;

    public ValidateOptionsResult Validate(string? name, JwtOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var failures = new List<string>();

        if (string.IsNullOrWhiteSpace(options.Issuer))
        {
            failures.Add("Jwt:Issuer is required.");
        }

        if (string.IsNullOrWhiteSpace(options.Audience))
        {
            failures.Add("Jwt:Audience is required.");
        }

        if (KeyLength(options.SigningKey) is not >= MinimumKeyBytes)
        {
            failures.Add($"Jwt:SigningKey must be a base64 value of at least {MinimumKeyBytes} bytes. See README > Running the API.");
        }

        if (options.AccessTokenMinutes is < 1 or > 60)
        {
            failures.Add("Jwt:AccessTokenMinutes must be between 1 and 60.");
        }

        if (options.RefreshTokenDays is < 1 or > 90)
        {
            failures.Add("Jwt:RefreshTokenDays must be between 1 and 90.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    private static int? KeyLength(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return null;
        }

        var buffer = new byte[key.Length];
        return Convert.TryFromBase64String(key, buffer, out var written) ? written : null;
    }
}