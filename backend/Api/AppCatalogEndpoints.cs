using System.Text.Json;
using Presence.Security;
using Presence.Steam;
using Presence.Users;

namespace Presence.Api;

internal static class AppCatalogEndpoints
{
    public static void MapAppCatalogEndpoints(this WebApplication app)
    {
        // Paged view over the full Steam app list; empty query = browse all.
        app.MapGet("/api/apps/catalog", async (
            string? query,
            int? page,
            int? pageSize,
            SteamAppCatalog catalog,
            CancellationToken cancellationToken) =>
        {
            int safePage = Math.Max(page ?? 0, 0);
            int safePageSize = Math.Clamp(pageSize ?? 60, 1, 100);

            try
            {
                CatalogPage result =
                    await catalog.SearchAsync(query, safePage, safePageSize, cancellationToken).ConfigureAwait(false);

                return Results.Ok(result);
            }
            catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or JsonException)
            {
                return Results.Json(new { error = "Steam app list unreachable" }, statusCode: 502);
            }
        }).RequireRole(Role.Operator);
    }
}
