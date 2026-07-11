using System.Security.Cryptography;
using System.Text;

namespace Presence.Api;

public static class AuthEndpoints
{
    public const string HeaderName = "X-Admin-Key";

    /// <summary>
    /// Requires the ADMIN_KEY header on every /api request.
    /// When ADMIN_KEY is not set, the API stays open (local development).
    /// </summary>
    public static void UseAdminKeyAuth(this WebApplication app)
    {
        string? adminKey = Environment.GetEnvironmentVariable("ADMIN_KEY");

        if (string.IsNullOrWhiteSpace(adminKey))
        {
            app.Logger.LogWarning("ADMIN_KEY is not set; the API is unprotected");
            return;
        }

        byte[] expected = Encoding.UTF8.GetBytes(adminKey);

        app.Use(async (context, next) =>
        {
            if (context.Request.Path.StartsWithSegments("/api"))
            {
                string provided = context.Request.Headers[HeaderName].FirstOrDefault() ?? string.Empty;
                byte[] providedBytes = Encoding.UTF8.GetBytes(provided);

                if (!CryptographicOperations.FixedTimeEquals(providedBytes, expected))
                {
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    await context.Response.WriteAsJsonAsync(new { error = "invalid admin key" });
                    return;
                }
            }

            await next();
        });
    }

    public static void MapAuthEndpoints(this WebApplication app)
    {
        // Reached only if the admin-key middleware let the request through,
        // so a 200 here means the provided key is valid.
        app.MapGet("/api/auth/check", () => Results.Ok(new { ok = true }));
    }
}
