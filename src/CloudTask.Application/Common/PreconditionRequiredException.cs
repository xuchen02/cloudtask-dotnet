namespace CloudTask.Application.Common;

/// <summary>A conditional request header (such as <c>If-Match</c>) is required but missing. Answered with 428.</summary>
public sealed class PreconditionRequiredException : Exception
{
    public PreconditionRequiredException()
    {
    }

    public PreconditionRequiredException(string message)
        : base(message)
    {
    }

    public PreconditionRequiredException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}