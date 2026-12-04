using System.Net;
using System.Text.Json;
using Hisa.Core.Models;
using Microsoft.Extensions.Logging;

namespace Hisa.Services.ThreatIntel;

/// <summary>Serializes requests to one host with a minimum spacing and a shared back-off after 429/420/5xx.</summary>
internal sealed class RequestPacer(TimeSpan minimumSpacing)
{
    private readonly SemaphoreSlim _gate = new(1);
    private DateTime _nextAllowedUtc = DateTime.MinValue;

    public DateTime BlockedUntilUtc => _nextAllowedUtc;

    public async Task<HttpResponseMessage> SendAsync(
        HttpClient client, Func<HttpRequestMessage> requestFactory, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var wait = _nextAllowedUtc - DateTime.UtcNow;
            if (wait > TimeSpan.Zero)
            {
                await Task.Delay(wait, cancellationToken);
            }

            using var request = requestFactory();
            var response = await client.SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken);
            var spacing = minimumSpacing;
            if (response.StatusCode is HttpStatusCode.TooManyRequests or (HttpStatusCode)420 or HttpStatusCode.ServiceUnavailable)
            {
                var retryAfter = response.Headers.RetryAfter?.Delta
                    ?? (response.Headers.RetryAfter?.Date is { } date ? date - DateTimeOffset.UtcNow : null);
                spacing = TimeSpan.FromSeconds(Math.Max(30, retryAfter?.TotalSeconds ?? 0));
            }
            else if (response.Headers.TryGetValues("X-ESI-Error-Limit-Remain", out var remainValues)
                && int.TryParse(remainValues.FirstOrDefault(), out var remain) && remain < 10
                && response.Headers.TryGetValues("X-ESI-Error-Limit-Reset", out var resetValues)
                && int.TryParse(resetValues.FirstOrDefault(), out var reset))
            {
                spacing = TimeSpan.FromSeconds(Math.Max(reset, 1));
            }

            _nextAllowedUtc = DateTime.UtcNow + spacing;
            return response;
        }
        finally
        {
            _gate.Release();
        }
    }
}

/// <summary>zKillboard API (stats + kill/loss id lists). One request per second, as zKill asks.</summary>
public sealed class ZkillboardApiClient
{
    public const string ClientName = "ThreatIntel.Zkill";
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<ZkillboardApiClient> _logger;
    private readonly RequestPacer _pacer = new(TimeSpan.FromSeconds(1.1));

    public ZkillboardApiClient(IHttpClientFactory httpClientFactory, ILogger<ZkillboardApiClient> logger)
    {
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    public async Task<ZkillCharacterStats?> GetCharacterStatsAsync(long characterId, CancellationToken cancellationToken)
    {
        using var document = await GetJsonAsync($"api/stats/characterID/{characterId}/", cancellationToken);
        return document is null ? null : ZkillParsing.ParseStats(document.RootElement, DateTime.UtcNow);
    }

    public async Task<IReadOnlyList<ZkillKillmailRef>> GetKillmailRefsAsync(long characterId, bool losses, CancellationToken cancellationToken)
    {
        var path = losses ? $"api/losses/characterID/{characterId}/" : $"api/kills/characterID/{characterId}/";
        using var document = await GetJsonAsync(path, cancellationToken);
        return document is null ? [] : ZkillParsing.ParseKillmailRefs(document.RootElement, losses);
    }

    private async Task<JsonDocument?> GetJsonAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            var client = _httpClientFactory.CreateClient(ClientName);
            using var response = await _pacer.SendAsync(client, () => new HttpRequestMessage(HttpMethod.Get, path), cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogDebug("zKillboard {Path} returned {Status}.", path, (int)response.StatusCode);
                return null;
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            return await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException)
        {
            _logger.LogDebug(ex, "zKillboard request {Path} failed.", path);
            return null;
        }
    }
}

/// <summary>Public ESI endpoints the profiler needs: killmails, character, corp history, type groups.</summary>
public sealed class ThreatIntelEsiClient
{
    public const string ClientName = "ThreatIntel.Esi";
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<ThreatIntelEsiClient> _logger;
    private readonly RequestPacer _pacer = new(TimeSpan.FromMilliseconds(150));

    public ThreatIntelEsiClient(IHttpClientFactory httpClientFactory, ILogger<ThreatIntelEsiClient> logger)
    {
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    public Task<string?> GetKillmailJsonAsync(long killmailId, string hash, CancellationToken cancellationToken) =>
        GetStringAsync($"killmails/{killmailId}/{hash}/", cancellationToken);

    public async Task<int?> GetTypeGroupAsync(int typeId, CancellationToken cancellationToken)
    {
        var json = await GetStringAsync($"universe/types/{typeId}/", cancellationToken);
        if (json is null) return null;
        using var document = JsonDocument.Parse(json);
        return document.RootElement.TryGetProperty("group_id", out var group) && group.TryGetInt32(out var id) ? id : null;
    }

    public async Task<CharacterPublicInfo?> GetCharacterAsync(long characterId, CancellationToken cancellationToken)
    {
        var json = await GetStringAsync($"characters/{characterId}/", cancellationToken);
        if (json is null) return null;
        var historyJson = await GetStringAsync($"characters/{characterId}/corporationhistory/", cancellationToken);
        return ZkillParsing.ParseCharacter(json, historyJson, DateTime.UtcNow);
    }

    private async Task<string?> GetStringAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            var client = _httpClientFactory.CreateClient(ClientName);
            using var response = await _pacer.SendAsync(client, () => new HttpRequestMessage(HttpMethod.Get, path), cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogDebug("ESI {Path} returned {Status}.", path, (int)response.StatusCode);
                return null;
            }

            return await response.Content.ReadAsStringAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            _logger.LogDebug(ex, "ESI request {Path} failed.", path);
            return null;
        }
    }
}
