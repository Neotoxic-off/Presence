namespace Presence.Security;

/// <summary>
/// Defense in depth behind the admin key: any web page could send the API
/// simple, preflight-free writes (a form post, a no-cors fetch). Browsers mark those
/// with <c>Origin</c> and <c>Sec-Fetch-Site</c>; the frontend proxy calls the
/// backend from the server and sends neither, so its writes still pass.
/// </summary>
internal static class CrossOriginGuard
{
    public static bool IsBrowserWrite(string method, string? origin, string? fetchSite)
    {
        bool writes = HttpMethods.IsPost(method)
            || HttpMethods.IsPut(method)
            || HttpMethods.IsPatch(method)
            || HttpMethods.IsDelete(method);

        bool fromAPage = origin is not null || fetchSite is not (null or "same-origin" or "none");

        return writes && fromAPage;
    }

    /// <summary>Answers 403 to every write a browser page sent straight to the backend.</summary>
    public static IApplicationBuilder UseCrossOriginGuard(this IApplicationBuilder app) =>
        app.Use(async (context, next) =>
        {
            IHeaderDictionary headers = context.Request.Headers;

            if (IsBrowserWrite(context.Request.Method, headers.Origin.FirstOrDefault(), headers["Sec-Fetch-Site"].FirstOrDefault()))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                await context.Response.WriteAsJsonAsync(new { error = "cross-origin writes are refused, go through the frontend" }).ConfigureAwait(false);
                return;
            }

            await next(context).ConfigureAwait(false);
        });
}
