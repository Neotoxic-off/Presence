using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Presence.Security;
using Presence.Users;

namespace Presence.Api;

internal static class AppSearchEndpoints
{
    public static void MapAppSearchEndpoints(this WebApplication app)
    {
        app.MapGet("/api/apps/search", async (
            string? query,
            IHttpClientFactory httpClientFactory,
            CancellationToken cancellationToken) =>
        {
            if (string.IsNullOrWhiteSpace(query))
            {
                return Results.BadRequest(new { error = "query is required" });
            }

            HttpClient client = httpClientFactory.CreateClient();
            string url =
                "https://store.steampowered.com/api/storesearch/" +
                $"?term={Uri.EscapeDataString(query.Trim())}&l=english&cc=US";

            try
            {
                StoreSearchResponse? response =
                    await client.GetFromJsonAsync<StoreSearchResponse>(url, cancellationToken).ConfigureAwait(false);

                IEnumerable<AppSearchResult> results = (response?.Items ?? [])
                    .Where(item => item.Type is null or "app")
                    .Select(item => new AppSearchResult(item.Id, item.Name));

                return Results.Ok(results);
            }
            catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or JsonException)
            {
                return Results.Json(new { error = "Steam store search unreachable" }, statusCode: 502);
            }
        }).RequireRole(Role.Operator);
    }

    private sealed record StoreSearchItem(
        [property: JsonPropertyName("id")] uint Id,
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("type")] string? Type);

    private sealed record StoreSearchResponse(
        [property: JsonPropertyName("items")] List<StoreSearchItem>? Items);

    internal sealed record AppSearchResult(uint AppId, string Name);
}
