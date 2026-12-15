namespace CloudTask.Api.Security;

public static class RequestLimits
{
    /// <summary>
    /// Largest request body Kestrel accepts (413 above it). The largest valid body, a task with a
    /// 4000-character description, is far below this; anything bigger only costs memory and CPU.
    /// </summary>
    public const long MaxBodyBytes = 64 * 1024;
}