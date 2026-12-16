using System.Net;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;

namespace CloudTask.IntegrationTests.Infrastructure;

/// <summary>
/// Test-only middleware that sets the connection IP from a header. The in-memory server has no
/// network connection, so every request would otherwise share one IP. It runs before the app's
/// own pipeline, so the API sees the IP exactly as if the connection came from there.
/// </summary>
public sealed class ClientIpFromHeader : IStartupFilter
{
    public const string Header = "X-Test-Client-Ip";

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use((context, nextMiddleware) =>
        {
            if (IPAddress.TryParse(context.Request.Headers[Header], out var ip))
            {
                context.Connection.RemoteIpAddress = ip;
            }

            return nextMiddleware(context);
        });
        next(app);
    };
}