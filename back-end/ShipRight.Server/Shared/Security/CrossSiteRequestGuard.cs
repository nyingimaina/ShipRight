namespace ShipRight.Shared.Security;

/// <summary>
/// The desktop app has no sign-in, so a browser tab on any website could otherwise call it. Browsers label such
/// calls with Origin and Sec-Fetch-Site, which a page cannot forge. This does not stop DNS rebinding, where the
/// attacker's host name is what the browser sends as both Origin and Host.
/// </summary>
public static class CrossSiteRequestGuard
{
    public static bool IsRefused(string path, string host, string? origin, string? fetchSite, IReadOnlyCollection<string> allowedOrigins)
    {
        if (!path.StartsWith("/api", StringComparison.OrdinalIgnoreCase)) return false;

        if (!string.IsNullOrEmpty(origin))
        {
            if (allowedOrigins.Contains(origin, StringComparer.OrdinalIgnoreCase)) return false;
            return !(Uri.TryCreate(origin, UriKind.Absolute, out var uri)
                     && string.Equals(uri.Authority, host, StringComparison.OrdinalIgnoreCase));
        }

        return fetchSite is "cross-site" or "same-site";
    }
}

public static class RequestGuardExtensions
{
    public static void UseCrossSiteRequestGuard(this IApplicationBuilder app, IReadOnlyCollection<string> allowedOrigins) =>
        app.Use(async (context, next) =>
        {
            var headers = context.Request.Headers;
            if (CrossSiteRequestGuard.IsRefused(context.Request.Path.Value ?? "", context.Request.Host.Value ?? "",
                    headers.Origin.ToString(), headers["Sec-Fetch-Site"].ToString(), allowedOrigins))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                await context.Response.WriteAsJsonAsync(new { isError = true,
                    message = "ShipRight refused a request that came from another website. Open ShipRight itself and try again." });
                return;
            }
            await next();
        });

    public static void UseContainerNameGuard(this IApplicationBuilder app) =>
        app.Use(async (context, next) =>
        {
            if (ContainerNameGuard.IsRefused(context.Request.Query["container"].ToString())
                || ContainerNameGuard.IsTraversal(context.Request.Query["database"].ToString()))
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                await context.Response.WriteAsJsonAsync(new { isError = true,
                    message = "That is not a valid container or database name. Pick one from the list." });
                return;
            }
            await next();
        });
}
