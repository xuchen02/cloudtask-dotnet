namespace CloudTask.Application.Abstractions;

/// <summary>One-way, salted, deliberately slow password hashing. Implemented in Infrastructure.</summary>
public interface IPasswordHasher
{
    string Hash(string password);

    PasswordCheck Verify(string passwordHash, string providedPassword);
}

public enum PasswordCheck
{
    Failed,
    Success,

    /// <summary>Correct password, but hashed with older settings: store a new hash.</summary>
    SuccessRehashNeeded,
}