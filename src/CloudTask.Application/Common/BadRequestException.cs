namespace CloudTask.Application.Common;

/// <summary>The request is malformed in a way body validation cannot see (e.g. a header). Answered with 400.</summary>
public sealed class BadRequestException : Exception
{
    public BadRequestException()
    {
    }

    public BadRequestException(string message)
        : base(message)
    {
    }

    public BadRequestException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}