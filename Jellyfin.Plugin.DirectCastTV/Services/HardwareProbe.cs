using System;
using System.IO;

namespace Jellyfin.Plugin.DirectCastTV.Services;

public static class HardwareProbe
{
    private static readonly Lazy<bool> _intelQsvAvailable = new(() =>
    {
        try
        {
            if (!File.Exists("/dev/dri/renderD128"))
            {
                return false;
            }

            const string vendorPath = "/sys/class/drm/renderD128/device/vendor";
            if (!File.Exists(vendorPath))
            {
                return false;
            }

            var vendor = File.ReadAllText(vendorPath).Trim();
            return string.Equals(vendor, "0x8086", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    });

    public static bool IsIntelQsvAvailable => _intelQsvAvailable.Value;
}
