using Hisa.Core.Json;
using System.Collections.Concurrent;
using System.Text.Json;
using Hisa.Core.Abstractions;
using Microsoft.Extensions.Logging;

namespace Hisa.Esi.Clients;

/// <summary>Resolves corporation names to ids and ids to tickers via public ESI, cached in memory.</summary>
public sealed class EveCorporationResolver(IHttpClientFactory factory, ILogger<EveCorporationResolver>? logger = null) : IEveCorporationResolver
{
    private readonly HttpClient _http = factory.CreateClient(EveCharacterResolver.ClientName);
    private readonly ConcurrentDictionary<long, string> _tickers = new();
    private readonly ConcurrentDictionary<long, DateTimeOffset> _failedUntil = new();
    private readonly SemaphoreSlim _requests = new(3, 3);

    public string? GetCachedTicker(long corporationId) => _tickers.GetValueOrDefault(corporationId);

    public async Task<long?> ResolveIdByNameAsync(string corporationName, CancellationToken cancellationToken = default)
    {
        var name = corporationName?.Trim() ?? string.Empty;
        if (name.Length < 3) return null; // ESI needs at least 3 characters
        await _requests.WaitAsync(cancellationToken);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "https://esi.evetech.net/universe/ids/");
            request.Content = new StringContent(JsonSerializer.Serialize([name], CoreJson.Default.StringArray), System.Text.Encoding.UTF8, "application/json");
            using var response = await _http.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode) return null;
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var json = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            if (!json.RootElement.TryGetProperty("corporations", out var corporations)) return null;
            foreach (var item in corporations.EnumerateArray())
            {
                if (item.TryGetProperty("id", out var id) && item.TryGetProperty("name", out var resolved)
                    && string.Equals(resolved.GetString(), name, StringComparison.OrdinalIgnoreCase) && id.GetInt64() > 0)
                    return id.GetInt64();
            }

            return null;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException
                                   || ex is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            logger?.LogDebug(ex, "Corporation name lookup failed for {Name}.", name);
            return null;
        }
        finally { _requests.Release(); }
    }

    public async Task<string?> GetTickerAsync(long corporationId, CancellationToken cancellationToken = default)
    {
        if (corporationId <= 0) return null;
        if (_tickers.TryGetValue(corporationId, out var cached)) return cached;
        if (_failedUntil.TryGetValue(corporationId, out var until) && until > DateTimeOffset.UtcNow) return null;
        await _requests.WaitAsync(cancellationToken);
        try
        {
            if (_tickers.TryGetValue(corporationId, out cached)) return cached;
            using var response = await _http.GetAsync($"https://esi.evetech.net/corporations/{corporationId}/", cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                _failedUntil[corporationId] = DateTimeOffset.UtcNow.AddMinutes(10);
                return null;
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var json = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            if (!json.RootElement.TryGetProperty("ticker", out var tickerProp) || tickerProp.GetString() is not { Length: > 0 } ticker) return null;
            _tickers[corporationId] = ticker;
            return ticker;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException
                                   || ex is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            _failedUntil[corporationId] = DateTimeOffset.UtcNow.AddMinutes(2);
            logger?.LogDebug(ex, "Corporation ticker lookup failed for {Id}.", corporationId);
            return null;
        }
        finally { _requests.Release(); }
    }
}
