namespace CloudTask.Domain.Common;

/// <summary>
/// A business rule was violated. The API maps it to a 4xx response; the message is
/// written for API clients and must never contain internal details.
/// </summary>
public class DomainException : Exception
{
    public DomainException()
    {
    }

    public DomainException(string message)
        : base(message)
    {
    }

    public DomainException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}