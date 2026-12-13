using System.Net;
using System.Text.Json;
using Hisa.Core.Abstractions;
using Hisa.Core.Models;
using Hisa.Esi.Models;
using Microsoft.Extensions.Logging;

namespace Hisa.Esi.Clients;

public enum EveServerState
{
    Unknown,
    Online,
    Offline
}

public sealed record EveServerStatus(
    EveServerState State,
    int? Players,
    bool IsVip,
    DateTimeOffset? StartTimeUtc,
    string? ServerVersion,
    DateTimeOffset? LastCheckedUtc)
{
    public static readonly EveServerStatus Unknown = new(EveServerState.Unknown, null, false, null, null, null);
}

public interface IEveServerStatusClient
{
    /// <summary>Earliest time the next request to ESI is allowed (cache expiry, Retry-After or error-limit reset).</summary>
    DateTimeOffset NextFetchAtUtc { get; }

    EveServerStatus Current { get; }

    /// <summary>
    /// Returns the cached status until <see cref="NextFetchAtUtc"/>, then makes one conditional request.
    /// Never throws for HTTP or network failures.
    /// </summary>
    Task<EveServerStatus> GetStatusAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// ESI GET /status. Follows ESI guidance: honours Expires (relative to the server Date), sends If-None-Match,
/// backs off on 429 Retry-After and on the error limit (420 / X-ESI-Error-Limit-*), and treats the
/// 502/503/504 responses ESI returns while Tranquility is down as "offline".
/// </summary>
public sealed class EveServerStatusClient : IEveServerStatusClient
{
    public const string ClientName = "esi-status";
    internal static readonly Uri StatusUri = new("https://esi.evetech.net/status");

    private const string Route = "/status";
    private const int DefaultCacheSeconds = 30;
    private const int MinCacheSeconds = 5;
    private const int MaxCacheSeconds = 600;
    private const int OfflineRetrySeconds = 60;
    private const int NetworkRetrySeconds = 60;
    private const int ErrorLimitSafetyRemain = 10;

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IEsiMetricsStore _metricsStore;
    private readonly ILogger<EveServerStatusClient> _logger;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly JsonSerializerOptions _jsonOptions = new(JsonSerializerDefaults.Web);
    private readonly TimeProvider _time;

    private string? _etag;
    private DateTimeOffset _nextFetchAtUtc = DateTimeOffset.MinValue;
    private EveServerStatus _current = EveServerStatus.Unknown;

    public EveServerStatusClient(
        IHttpClientFactory httpClientFactory,
        IEsiMetricsStore metricsStore,
        ILogger<EveServerStatusClient> logger,
        TimeProvider? timeProvider = null)
    {
        _httpClientFactory = httpClientFactory;
        _metricsStore = metricsStore;
        _logger = logger;
        _time = timeProvider ?? TimeProvider.System;
    }

    public DateTimeOffset NextFetchAtUtc => _nextFetchAtUtc;

    public EveServerStatus Current => _current;

    public async Task<EveServerStatus> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var now = _time.GetUtcNow();
            if (now < _nextFetchAtUtc)
            {
                return _current;
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, StatusUri);
            if (!string.IsNullOrWhiteSpace(_etag))
            {
                request.Headers.TryAddWithoutValidation("If-None-Match", _etag);
            }

            var sw = System.Diagnostics.Stopwatch.StartNew();
            HttpResponseMessage response;
            try
            {
                var client = _httpClientFactory.CreateClient(ClientName);
                response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
            {
                _logger.LogDebug(ex, "ESI /status request failed");
                _nextFetchAtUtc = now.AddSeconds(NetworkRetrySeconds);
                _current = _current with { State = EveServerState.Unknown, LastCheckedUtc = now };
                AddMetric(now, 0, sw.Elapsed, null, null, null, null, fromCache: true, $"network-error:{ex.GetType().Name}");
                return _current;
            }

            using (response)
            {
                sw.Stop();
                var errorRemain = ParseIntHeader(response, "X-ESI-Error-Limit-Remain");
                var errorReset = ParseIntHeader(response, "X-ESI-Error-Limit-Reset");
                var rateRemain = ParseIntHeader(response, "X-Ratelimit-Remaining");
                var rateReset = ParseIntHeader(response, "X-Ratelimit-Reset");
                var status = (int)response.StatusCode;

                if (response.Headers.ETag is { } etag)
                {
                    _etag = etag.ToString();
                }

                DateTimeOffset next;
                string message;
                switch (response.StatusCode)
                {
                    case HttpStatusCode.OK:
                    {
                        var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                        var dto = await JsonSerializer.DeserializeAsync<EsiServerStatusDto>(stream, _jsonOptions, cancellationToken).ConfigureAwait(false);
                        _current = dto is null
                            ? _current with { State = EveServerState.Unknown, LastCheckedUtc = now }
                            : new EveServerStatus(EveServerState.Online, dto.Players, dto.Vip == true, dto.StartTime, dto.ServerVersion, now);
                        next = now.AddSeconds(ResolveCacheSeconds(response, DefaultCacheSeconds));
                        message = $"fetched:players={dto?.Players}";
                        break;
                    }
                    case HttpStatusCode.NotModified:
                        _current = _current with { LastCheckedUtc = now };
                        next = now.AddSeconds(ResolveCacheSeconds(response, DefaultCacheSeconds));
                        message = "not-modified";
                        break;
                    case HttpStatusCode.TooManyRequests:
                        next = now + ResolveRetryAfter(response, TimeSpan.FromSeconds(OfflineRetrySeconds));
                        message = "rate-limited";
                        break;
                    case (HttpStatusCode)420:
                        next = now.AddSeconds(Math.Max(errorReset ?? OfflineRetrySeconds, 1) + 1);
                        message = "error-limited";
                        break;
                    case HttpStatusCode.BadGateway:
                    case HttpStatusCode.ServiceUnavailable:
                    case HttpStatusCode.GatewayTimeout:
                        // ESI answers 503/504 for /status while Tranquility is down (daily downtime, outages).
                        _etag = null;
                        _current = new EveServerStatus(EveServerState.Offline, null, false, null, _current.ServerVersion, now);
                        next = now.AddSeconds(Math.Max(OfflineRetrySeconds, ResolveCacheSeconds(response, OfflineRetrySeconds)));
                        message = "offline";
                        break;
                    default:
                        _current = _current with { State = EveServerState.Unknown, LastCheckedUtc = now };
                        next = now.AddSeconds(OfflineRetrySeconds);
                        message = $"unexpected:{status}";
                        break;
                }

                // Never spend the last few errors of the shared ESI error budget on a status poll.
                if (errorRemain is { } remain && remain <= ErrorLimitSafetyRemain && errorReset is { } reset)
                {
                    var resetAt = now.AddSeconds(reset + 1);
                    if (resetAt > next)
                    {
                        next = resetAt;
                    }
                }

                _nextFetchAtUtc = next;
                AddMetric(now, status, sw.Elapsed, errorRemain, errorReset, rateRemain, rateReset,
                    fromCache: response.StatusCode != HttpStatusCode.OK, message);
                return _current;
            }
        }
        finally
        {
            _lock.Release();
        }
    }

    internal static int ResolveCacheSeconds(HttpResponseMessage response, int fallbackSeconds)
    {
        int? seconds = null;
        if (response.Content.Headers.Expires is { } expires)
        {
            // Measure against the server's Date so a skewed local clock can't make us poll early.
            var origin = response.Headers.Date ?? DateTimeOffset.UtcNow;
            seconds = (int)Math.Ceiling((expires - origin).TotalSeconds);
        }
        else if (response.Headers.CacheControl?.MaxAge is { } maxAge)
        {
            seconds = (int)Math.Ceiling(maxAge.TotalSeconds);
        }

        var value = seconds is > 0 ? seconds.Value : fallbackSeconds;
        // +1s so we land just after the cache flips rather than just before it.
        return Math.Clamp(value + 1, MinCacheSeconds, MaxCacheSeconds);
    }

    private static TimeSpan ResolveRetryAfter(HttpResponseMessage response, TimeSpan fallback)
    {
        var header = response.Headers.RetryAfter;
        if (header?.Delta is { } delta && delta > TimeSpan.Zero)
        {
            return delta + TimeSpan.FromSeconds(1);
        }

        if (header?.Date is { } date)
        {
            var origin = response.Headers.Date ?? DateTimeOffset.UtcNow;
            var wait = date - origin;
            if (wait > TimeSpan.Zero)
            {
                return wait + TimeSpan.FromSeconds(1);
            }
        }

        return fallback;
    }

    private static int? ParseIntHeader(HttpResponseMessage response, string name)
    {
        if (response.Headers.TryGetValues(name, out var values) &&
            int.TryParse(values.FirstOrDefault(), out var parsed))
        {
            return parsed;
        }

        return null;
    }

    private void AddMetric(
        DateTimeOffset now,
        int statusCode,
        TimeSpan duration,
        int? errorRemain,
        int? errorReset,
        int? rateRemain,
        int? rateReset,
        bool fromCache,
        string message)
    {
        _metricsStore.Add(new EsiRequestMetric
        {
            TimestampUtc = now,
            Route = Route,
            RateLimitGroup = "status",
            FromCache = fromCache,
            StatusCode = statusCode,
            ErrorLimitRemain = errorRemain,
            ErrorLimitResetSeconds = errorReset,
            RateLimitRemain = rateRemain,
            RateLimitResetSeconds = rateReset,
            ETag = _etag,
            Duration = duration,
            Message = message
        });
    }
}
