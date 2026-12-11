namespace CloudTask.Application.Common;

/// <summary>Credentials or tokens are missing, wrong, expired or revoked. Answered with 401 and a generic message.</summary>
public sealed class UnauthorizedException : Exception
{
    public UnauthorizedException()
        : base("Authentication failed.")
    {
    }

    public UnauthorizedException(string message)
        : base(message)
    {
    }

    public UnauthorizedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}