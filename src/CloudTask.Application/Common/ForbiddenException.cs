namespace CloudTask.Application.Common;

/// <summary>
/// The caller is a member of the organization but their role does not allow the action. Answered with 403.
/// (Non-members never get here: they receive 404, so other organizations stay invisible.)
/// </summary>
public sealed class ForbiddenException : Exception
{
    public ForbiddenException()
        : base("Your role does not allow this action.")
    {
    }

    public ForbiddenException(string message)
        : base(message)
    {
    }

    public ForbiddenException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}