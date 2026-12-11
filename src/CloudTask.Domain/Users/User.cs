using CloudTask.Domain.Common;

namespace CloudTask.Domain.Users;

/// <summary>
/// A person with a CloudTask account. Users are global: the same user can be a member
/// of several organizations (see <see cref="Organizations.Membership"/>).
/// </summary>
public sealed class User : Entity
{
    public const int EmailMaxLength = 254;
    public const int DisplayNameMaxLength = 100;

    private User(string email, string passwordHash, string displayName, DateTimeOffset createdAt)
    {
        Email = email;
        PasswordHash = passwordHash;
        DisplayName = displayName;
        CreatedAt = createdAt;
    }

    /// <summary>Normalized (trimmed, lower-case) email; unique across the system.</summary>
    public string Email { get; private set; }

    /// <summary>Hash produced by the infrastructure password hasher. Never a plain password.</summary>
    public string PasswordHash { get; private set; }

    public string DisplayName { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public static User Register(string email, string passwordHash, string displayName, DateTimeOffset now) =>
        new(
            NormalizeEmail(email),
            Guard.RequiredText(passwordHash, "Password hash", maxLength: 1000),
            Guard.RequiredText(displayName, "Display name", DisplayNameMaxLength),
            now);

    public void ChangeDisplayName(string displayName) =>
        DisplayName = Guard.RequiredText(displayName, "Display name", DisplayNameMaxLength);

    public void ChangePasswordHash(string passwordHash) =>
        PasswordHash = Guard.RequiredText(passwordHash, "Password hash", maxLength: 1000);

    /// <summary>
    /// Trims and lower-cases an email and applies a deliberately simple shape check.
    /// Full validation (and proof of ownership) is the job of a confirmation email, not a regex.
    /// </summary>
    public static string NormalizeEmail(string? email)
    {
        var normalized = Guard.RequiredText(email, "Email", EmailMaxLength).ToLowerInvariant();

        var at = normalized.IndexOf('@', StringComparison.Ordinal);
        var isValidShape =
            at > 0
            && at == normalized.LastIndexOf('@')
            && at < normalized.Length - 1
            && !normalized.Any(char.IsWhiteSpace);

        return isValidShape ? normalized : throw new DomainException("Email is not a valid email address.");
    }
}