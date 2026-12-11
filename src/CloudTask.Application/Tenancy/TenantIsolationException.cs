namespace CloudTask.Application.Tenancy;

/// <summary>
/// Code tried to read or write data outside the current tenant. This always indicates a bug,
/// never a client error, so it surfaces as a 500 and is logged.
/// </summary>
public sealed class TenantIsolationException : InvalidOperationException
{
    public TenantIsolationException()
    {
    }

    public TenantIsolationException(string message)
        : base(message)
    {
    }

    public TenantIsolationException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}