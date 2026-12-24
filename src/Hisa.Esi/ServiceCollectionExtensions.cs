using System.Text.Json.Serialization.Metadata;
using Hisa.Core.Abstractions;
using Hisa.Esi.Auth;
using Hisa.Esi.Clients;
using Hisa.Esi.Options;
using Hisa.Esi.Telemetry;
using Microsoft.Extensions.DependencyInjection;

namespace Hisa.Esi;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddHisaEsi(this IServiceCollection services)
    {
        services.Configure<EsiOptions>(options =>
        {
            options.BaseUrl = EsiInternalDefaults.BaseUrl;
            options.UserAgent = EsiInternalDefaults.UserAgent;
            options.CompatibilityDate = EsiInternalDefaults.CompatibilityDate;
            options.OAuth.Enabled = EsiInternalDefaults.OAuthEnabled;
            options.OAuth.AuthorizationEndpoint = EsiInternalDefaults.AuthorizationEndpoint;
            options.OAuth.TokenEndpoint = EsiInternalDefaults.TokenEndpoint;
            options.OAuth.ClientId = EsiInternalDefaults.ClientId;
            options.OAuth.ClientSecret = EsiInternalDefaults.ClientSecret;
            options.OAuth.CallbackUrl = EsiInternalDefaults.CallbackUrl;
            options.Incursions.CacheSeconds = EsiInternalDefaults.IncursionCacheSeconds;
            options.Incursions.TokenLimitPer15Minutes = EsiInternalDefaults.IncursionTokenLimitPer15Minutes;
        });
        services.AddSingleton<IJsonTypeInfoResolver>(EsiJson.Default);
        services.AddSingleton<IEsiMetricsStore, EsiMetricsStore>();
        services.AddHttpClient(EveCharacterResolver.ClientName,(sp,client) => {
            var options=sp.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<EsiOptions>>().CurrentValue;
            client.BaseAddress=new Uri(options.BaseUrl);client.Timeout=TimeSpan.FromSeconds(15);ApplyCommonHeaders(sp,client);
        });
        services.AddHttpClient(EveCharacterResolver.PortraitClientName, (sp, client) =>
        {
            var options = sp.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<EsiOptions>>().CurrentValue;
            client.Timeout = TimeSpan.FromSeconds(15);
            client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", options.UserAgent);
        });
        services.AddSingleton<IEveCharacterResolver,EveCharacterResolver>();
        services.AddSingleton<IEveCorporationResolver, Clients.EveCorporationResolver>();
        services.AddHttpClient<IEsiAuthService, EsiAuthService>((sp, client) =>
        {
            ApplyCommonHeaders(sp, client);
            client.Timeout = TimeSpan.FromSeconds(30);
        });
        services.AddTransient<IEsiAccessTokenProvider, EsiAccessTokenProvider>();
        services.AddHttpClient<IEsiPublicClient, EsiPublicClient>((sp, client) =>
        {
            var options = sp.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<EsiOptions>>().CurrentValue;
            client.BaseAddress = new Uri(options.BaseUrl);
            client.Timeout = TimeSpan.FromSeconds(30);
            ApplyCommonHeaders(sp, client);
        });

        services.AddHttpClient(EveServerStatusClient.ClientName, (sp, client) =>
        {
            client.Timeout = TimeSpan.FromSeconds(10);
            ApplyCommonHeaders(sp, client);
        });
        services.AddSingleton<IEveServerStatusClient, EveServerStatusClient>();

        return services;
    }

    private static void ApplyCommonHeaders(IServiceProvider sp, HttpClient client)
    {
        var options = sp.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<EsiOptions>>().CurrentValue;
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", options.UserAgent);
        if (!string.IsNullOrWhiteSpace(options.CompatibilityDate))
        {
            client.DefaultRequestHeaders.TryAddWithoutValidation("X-Compatibility-Date", options.CompatibilityDate);
        }
    }
}
