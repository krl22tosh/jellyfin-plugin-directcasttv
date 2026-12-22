using System;
using System.Collections.Generic;
using System.Globalization;
using Jellyfin.Plugin.DirectCastTV.Configuration;
using Jellyfin.Plugin.DirectCastTV.Models;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;

namespace Jellyfin.Plugin.DirectCastTV;

public class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    public Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
        : base(applicationPaths, xmlSerializer)
    {
        Instance = this;

        if (Configuration.VirtualChannels == null || Configuration.VirtualChannels.Count == 0)
        {
            Configuration.VirtualChannels = DefaultChannels.BuildAll();
            SaveConfiguration();
        }
    }

    public static Plugin? Instance { get; private set; }

    public override string Name => "DirectCastTV";

    public override Guid Id => Guid.Parse("a4f8c1d2-6b3e-4f9a-9c12-8e7d6c5b4a3f");

    public override string Description =>
        "Native Jellyfin Live TV provider replacing Dispatcharr and ErsatzTV with zero-transcode streaming, default logos, playlists/collections, and a visual channel builder.";

    public IEnumerable<PluginPageInfo> GetPages()
    {
        return new[]
        {
            new PluginPageInfo
            {
                Name = Name,
                EmbeddedResourcePath = string.Format(
                    CultureInfo.InvariantCulture,
                    "{0}.Configuration.configPage.html",
                    GetType().Namespace)
            }
        };
    }
}
