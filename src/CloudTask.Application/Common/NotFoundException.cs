namespace CloudTask.Application.Common;

/// <summary>The resource does not exist, or belongs to another tenant (we never reveal which). Answered with 404.</summary>
public sealed class NotFoundException : Exception
{
    public NotFoundException()
        : base("The resource was not found.")
    {
    }

    public NotFoundException(string message)
        : base(message)
    {
    }

    public NotFoundException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}