using System.Net;
using System.Net.Http;
using Jellyfin.Plugin.DirectCastTV.LiveTv;
using Jellyfin.Plugin.DirectCastTV.Services;
using MediaBrowser.Controller;
using MediaBrowser.Controller.LiveTv;
using MediaBrowser.Controller.Plugins;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.DirectCastTV;

public class PluginServiceRegistrator : IPluginServiceRegistrator
{
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        serviceCollection.AddHttpClient("DirectCastTV", client =>
        {
            client.Timeout = System.TimeSpan.FromSeconds(30);
        });

        serviceCollection.AddHttpClient("DirectCastTV_EPG", client =>
        {
            client.Timeout = System.TimeSpan.FromSeconds(120);
        }).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli
        });

        serviceCollection.AddHttpClient("DirectCastTV_AI", client =>
        {
            client.Timeout = System.TimeSpan.FromSeconds(90);
        });

        serviceCollection.AddHttpClient("DirectCastTV_HA", client =>
        {
            client.Timeout = System.TimeSpan.FromSeconds(4);
        });

        serviceCollection.AddHttpClient("DirectCastTV_Ext", client =>
        {
            client.Timeout = System.TimeSpan.FromSeconds(15);
        });

        serviceCollection.AddSingleton<HaWebhookService>();
        serviceCollection.AddSingleton<IptvAggregatorService>();
        serviceCollection.AddSingleton<VirtualScheduleService>();
        serviceCollection.AddSingleton<StreamRelayManager>();
        serviceCollection.AddSingleton<AiChannelAssistantService>();
        serviceCollection.AddSingleton<ChronolistsOrderService>();
        serviceCollection.AddSingleton<SubwaveService>();
        serviceCollection.AddSingleton<FreshRssService>();
        serviceCollection.AddSingleton<PwsWeatherService>();
        serviceCollection.AddSingleton<WeatherMapService>();
        serviceCollection.AddSingleton<WeatherNarrationService>();
        serviceCollection.AddSingleton<MorningBriefingService>();
        serviceCollection.AddSingleton<WorldMonitorService>();
        serviceCollection.AddSingleton<ILiveTvService, DirectCastLiveTvService>();
    }
}
