using System.Globalization;

namespace CloudTask.Application.Tasks;

/// <summary>
/// A task's version is PostgreSQL's <c>xmin</c> system column, mapped as an EF shadow concurrency
/// token. It changes on every update of the row. Clients send it back in <c>If-Match</c>;
/// a stale value means someone else changed the task first (NFR-5).
/// </summary>
public static class TaskVersion
{
    /// <summary>Name of the shadow property (mapped in Infrastructure).</summary>
    public const string PropertyName = "Version";

    public static string Format(uint version) => version.ToString(CultureInfo.InvariantCulture);

    /// <summary>The <c>ETag</c> header value: the version in quotes, as HTTP requires.</summary>
    public static string ToETag(string version) => $"\"{version}\"";

    /// <summary>Accepts <c>"123"</c> (a proper entity tag) or a bare <c>123</c>.</summary>
    public static bool TryParseIfMatch(string ifMatch, out uint version)
    {
        ArgumentNullException.ThrowIfNull(ifMatch);
        var value = ifMatch.Trim();
        if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
        {
            value = value[1..^1];
        }

        return uint.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out version);
    }
}