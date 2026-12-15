namespace CloudTask.Api.Security;

/// <summary>
/// Response headers for a JSON API that no browser should render, frame, sniff or cache. Set in
/// OnStarting, so they are also on error responses written later in the pipeline (404, 429, 500).
/// </summary>
internal static class SecurityHeaders
{
    public static IApplicationBuilder UseSecurityHeaders(this IApplicationBuilder app) =>
        app.Use((context, next) =>
        {
            var response = context.Response;
            response.OnStarting(() =>
            {
                var headers = response.Headers;
                headers.XContentTypeOptions = "nosniff";
                headers.XFrameOptions = "DENY";
                headers.ContentSecurityPolicy = "default-src 'none'; frame-ancestors 'none'";
                headers["Referrer-Policy"] = "no-referrer";

                // Responses carry tokens and tenant data: no browser or shared cache may keep them.
                headers.CacheControl = "no-store";
                return Task.CompletedTask;
            });

            return next(context);
        });
}