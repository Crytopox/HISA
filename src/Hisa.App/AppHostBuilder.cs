using System.IO;
using Hisa.App.Diagnostics;
using Hisa.App.Services;
using Hisa.Data.Database;
using Hisa.Services;
using System.Diagnostics;
using System.Text.Json.Serialization.Metadata;
using Hisa.Services.Background;
using Hisa.Services.Xmpp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Hisa.App;

internal static class AppHostBuilder
{
    public static IHost Build(string[] args)
    {
        var builder = Host.CreateApplicationBuilder(args);

        builder.Configuration
            .SetBasePath(Directory.GetCurrentDirectory())
            .AddJsonFile("appsettings.json", optional: false, reloadOnChange: false)
            .AddEnvironmentVariables(prefix: "HISA_");

        builder.Logging.ClearProviders();
        builder.Logging.SetMinimumLevel(ResolveMinimumLogLevel(builder.Configuration));
        // WinExe: there is no console to write to. HttpClient and framework chatter stay out of the stores.
        builder.Logging.AddFilter("System.Net.Http.HttpClient", LogLevel.Warning);
        builder.Logging.AddFilter("Microsoft", LogLevel.Warning);
        var appLogStore = new AppLogStore();
        builder.Logging.AddProvider(new InMemoryLoggerProvider(appLogStore));

        builder.Services.AddSingleton(appLogStore);
        builder.Services.AddSingleton<IJsonTypeInfoResolver>(AppJson.Default);
        builder.Services.AddSingleton<Hisa.Services.Theming.ThemeRepository>();
        builder.Services.AddSingleton<ThemeService>();
        builder.Services.AddSingleton<IAppLogFileService, AppLogFileService>();
        builder.Services.AddSingleton<GitHubUpdateService>();
        builder.Services.AddSingleton<KillmailAppService>();
        builder.Services.AddSingleton<MainWindowViewModel>();
        builder.Services.AddSingleton<MainWindow>();
        builder.Services.AddSingleton<MapEditorViewModel>();
        builder.Services.AddSingleton<Hisa.Core.Abstractions.IProbeFormationLibrary, Hisa.Services.Probes.ProbeFormationLibrary>();
        builder.Services.AddSingleton<Hisa.Core.Abstractions.IEveProbeSettingsService, Hisa.Services.Probes.EveProbeSettingsService>();
        builder.Services.AddSingleton<Hisa.Core.Abstractions.IEveSettingsIdentityService,Hisa.Services.Probes.EveSettingsIdentityService>();
        builder.Services.AddTransient<ProbeFormationDesignerViewModel>();
        builder.Services.AddSingleton<MapEditorWindow>();
        builder.Services.AddSingleton<DebugWindowViewModel>();
        builder.Services.AddSingleton<DebugWindow>();
        builder.Services.AddSingleton<XmppClientService>();
        builder.Services.AddSingleton<XmppFeedPortraitLoader>();
        builder.Services.AddHostedService(services => services.GetRequiredService<XmppClientService>());

        builder.Services.AddHisaData(builder.Configuration);
        builder.Services.AddHisaServices(builder.Configuration);
        builder.Services.AddHisaMapServices();

        return builder.Build();
    }

    private static LogLevel ResolveMinimumLogLevel(IConfiguration configuration)
    {
        var configured = configuration["Hisa:Diagnostics:MinimumLogLevel"];
        if (!string.IsNullOrWhiteSpace(configured) && Enum.TryParse<LogLevel>(configured, true, out var parsed))
        {
            return parsed;
        }

        #if DEBUG
        return LogLevel.Trace;
        #else
        return Debugger.IsAttached ? LogLevel.Trace : LogLevel.Information;
        #endif
    }
}
