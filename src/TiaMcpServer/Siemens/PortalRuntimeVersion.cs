using Siemens.Engineering;
using System;
using System.Diagnostics;

namespace TiaMcpServer.Siemens
{
    public enum HmiBlocklistMode
    {
        Active,
        Inactive,
        Forced
    }

    public static class PortalRuntimeVersion
    {
        internal static Version? Read(TiaPortal attached)
        {
            try
            {
                var executable = attached.GetCurrentProcess().Path;
                if (executable == null || !string.Equals(executable.Name, "Siemens.Automation.Portal.exe", StringComparison.OrdinalIgnoreCase))
                {
                    return null;
                }

                return DecodeFileMajorPart(FileVersionInfo.GetVersionInfo(executable.FullName).FileMajorPart);
            }
            catch (Exception)
            {
                // Metadata is optional. An inaccessible or exited process must keep the blocklist active.
                return null;
            }
        }

        // Portal executable versions encode the release in the first component, e.g.
        // 2100.0.121.1 -> 21.0 and 2101.0.147.1 -> 21.1. Later components are build/update numbers.
        public static Version? DecodeFileMajorPart(int encoded)
        {
            return encoded >= 1000 && encoded <= 9999 ? new Version(encoded / 100, encoded % 100) : null;
        }

        public static HmiBlocklistMode GetHmiBlocklistMode(Version? release, bool force)
        {
            if (force)
            {
                return HmiBlocklistMode.Forced;
            }

            return release != null && release >= new Version(21, 1)
                ? HmiBlocklistMode.Inactive : HmiBlocklistMode.Active;
        }
    }
}
