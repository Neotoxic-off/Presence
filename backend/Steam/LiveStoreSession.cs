using System.Diagnostics.CodeAnalysis;
using Serilog;
using SteamKit2;
using SteamKit2.Internal;
using SteamKit2.WebUI.Internal;
using StoreBrowseContext = SteamKit2.Internal.StoreBrowseContext;
using StoreBrowseItemDataRequest = SteamKit2.Internal.StoreBrowseItemDataRequest;
using StoreItem = SteamKit2.Internal.StoreItem;
using StoreItemID = SteamKit2.Internal.StoreItemID;
using CStoreBrowse_GetItems_Request = SteamKit2.Internal.CStoreBrowse_GetItems_Request;
using StoreQueryContext = SteamKit2.WebUI.Internal.StoreBrowseContext;

namespace Presence.Steam;

/// <summary>
/// <see cref="IStoreSession"/> over a worker's SteamKit2 session: each call
/// forwards one unified message and keeps the body only when Steam answers OK.
/// </summary>
[ExcludeFromCodeCoverage(Justification =
    "Forwards to SteamKit2 unified messages over a live Steam CM session, which tests cannot open; "
    + "what is made of every answer lives in StoreFreeFeed, FreeDlcSelection and FreeDlcClaimer, which are tested.")]
internal sealed class LiveStoreSession(SteamClient client, AccountLibrary library, ILogger logger) : IStoreSession
{
    private const string Language = "english";

    private string? _country;

    private SteamUnifiedMessages Unified =>
        client.GetHandler<SteamUnifiedMessages>()
            ?? throw new InvalidOperationException("SteamKit2 client has no unified-messages handler");

    public async Task<IReadOnlyList<StoreItem>?> QueryFreeItemsAsync(int start, int count)
    {
        CStoreQuery_Query_Request request = new()
        {
            query_name = "presence-free-items",
            context = _country is null
                ? new StoreQueryContext { language = Language }
                : new StoreQueryContext { language = Language, country_code = _country },
            query = new CStoreQueryParams
            {
                start = start,
                count = count,
                filters = new CStoreQueryFilters
                {
                    released_only = true,
                    type_filters = new CStoreQueryFilters_TypeFilters { include_games = true, include_dlc = true },
                    price_filters = new CStoreQueryFilters_PriceFilters { only_free_items = true },
                },
            },
        };

        CStoreQuery_Query_Response? body =
            await BodyAsync(Unified.CreateService<StoreQuery>().Query(request)).ConfigureAwait(false);

        // The query's items are the WebUI flavour of StoreItem: read the ids' items with GetItems instead.
        return body is null
            ? null
            : await GetItemsAsync([.. body.ids.Select(id => id.appid).Where(appId => appId > 0)]).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<StoreItem>?> GetItemsAsync(IReadOnlyList<uint> appIds)
    {
        CStoreBrowse_GetItems_Request request = new() { context = Context(), data_request = DataRequest() };
        request.ids.AddRange(appIds.Select(appId => new StoreItemID { appid = appId }));

        return (await BodyAsync(Unified.CreateService<StoreBrowse>().GetItems(request)).ConfigureAwait(false))?.store_items;
    }

    public async Task<IReadOnlyList<CStoreBrowse_GetDLCForApps_Response.DLCData>?> GetDlcForAppsAsync(IReadOnlyList<uint> appIds)
    {
        CStoreBrowse_GetDLCForApps_Request request = new() { context = Context() };
        request.appids.AddRange(appIds.Select(appId => new StoreItemID { appid = appId }));

        return (await BodyAsync(Unified.CreateService<StoreBrowse>().GetDLCForApps(request)).ConfigureAwait(false))?.dlc_data;
    }

    public Task<IReadOnlySet<uint>?> OwnedAppsAsync() => library.OwnedAppsAsync();

    /// <summary>Read once per session: the store country does not change while logged on.</summary>
    public async Task<string?> GetCountryAsync()
    {
        if (_country is not null || client.SteamID is not { } steamId)
        {
            return _country;
        }

        CUserAccount_GetUserCountry_Response? body = await BodyAsync(Unified.CreateService<UserAccount>()
            .GetUserCountry(new CUserAccount_GetUserCountry_Request { steamid = steamId.ConvertToUInt64() }))
            .ConfigureAwait(false);

        _country = string.IsNullOrWhiteSpace(body?.country) ? null : body.country.Trim().ToUpperInvariant();
        return _country;
    }

    public async Task<EResult> CancelLicenseAsync(uint appId)
    {
        try
        {
            return (await Unified.CreateService<UserAccount>()
                .CancelLicenseForApp(new CUserAccount_CancelLicenseForApp_Request { appid = appId })).Result;
        }
        catch (Exception exception) when (exception is AsyncJobFailedException or TaskCanceledException)
        {
            logger.Warning(exception, "Steam did not answer the license removal of {AppId}", appId);
            return EResult.Timeout;
        }
    }

    public async Task<PicsChanges?> GetPicsChangesAsync(uint changeNumber)
    {
        try
        {
            SteamApps.PICSChangesCallback changes = await Apps
                .PICSGetChangesSince(changeNumber, sendAppChangelist: false, sendPackageChangelist: true);

            return new PicsChanges(
                changes.CurrentChangeNumber,
                changes.RequiresFullUpdate || changes.RequiresFullPackageUpdate,
                [.. changes.PackageChanges.Keys]);
        }
        catch (Exception exception) when (exception is AsyncJobFailedException or TaskCanceledException)
        {
            logger.Debug(exception, "Steam did not answer the PICS changes since {ChangeNumber}", changeNumber);
            return null;
        }
    }

    public async Task<IReadOnlyDictionary<uint, KeyValue>?> GetPackageInfoAsync(IReadOnlyList<uint> packageIds)
    {
        try
        {
            SteamApps.PICSTokensCallback tokens = await Apps.PICSGetAccessTokens([], packageIds);
            AsyncJobMultiple<SteamApps.PICSProductInfoCallback>.ResultSet answer = await Apps.PICSGetProductInfo(
                [],
                [.. packageIds.Select(id => new SteamApps.PICSRequest(id, tokens.PackageTokens.GetValueOrDefault(id)))]);

            return answer is { Complete: true, Results: { } results }
                ? results.SelectMany(result => result.Packages)
                    .DistinctBy(package => package.Key)
                    .ToDictionary(package => package.Key, package => package.Value.KeyValues)
                : null;
        }
        catch (Exception exception) when (exception is AsyncJobFailedException or TaskCanceledException)
        {
            logger.Debug(exception, "Steam did not answer the PICS product info of {Count} package(s)", packageIds.Count);
            return null;
        }
    }

    private SteamApps Apps =>
        client.GetHandler<SteamApps>() ?? throw new InvalidOperationException("SteamKit2 client has no apps handler");

    private StoreBrowseContext Context() =>
        _country is null
            ? new StoreBrowseContext { language = Language }
            : new StoreBrowseContext { language = Language, country_code = _country };

    private static StoreBrowseItemDataRequest DataRequest() =>
        new() { include_all_purchase_options = true, include_release = true };

    private async Task<T?> BodyAsync<T>(AsyncJob<SteamUnifiedMessages.ServiceMethodResponse<T>> job)
        where T : ProtoBuf.IExtensible, new()
    {
        try
        {
            SteamUnifiedMessages.ServiceMethodResponse<T> response = await job;

            if (response.Result != EResult.OK)
            {
                logger.Debug("Steam answered {Result} to {Message}", response.Result, typeof(T).Name);
                return default;
            }

            return response.Body;
        }
        catch (Exception exception) when (exception is AsyncJobFailedException or TaskCanceledException)
        {
            logger.Debug(exception, "Steam did not answer {Message}", typeof(T).Name);
            return default;
        }
    }
}
