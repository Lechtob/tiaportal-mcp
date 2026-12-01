using Siemens.Collaboration.Net;
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace TiaMcpServer.Siemens
{
    public static class Openness
    {
        public static int TiaMajorVersion { get; private set; }

        public static void Initialize(int? tiaMajorVersion = 21)
        {
            // with nuget packages:
            // 2.1 nuget package: Siemens.Collaboration.Net.TiaPortal.Openness.Resolver
            //     & User Environment Variable: TiaPortalLocation=C:\Program Files\Siemens\Automation\Portal V21
            // 2.2 nuget package: Siemens.Collaboration.Net.TiaPortal.Packages.Openness
            // 2.3 Api.Global.Openness().Initialize(tiaMajorVersion: 21); // fixed version 21

            TiaMajorVersion = tiaMajorVersion ?? 21; // Default to TIA Portal V21 if not specified

            // Initialize the Openness API with the specified TIA Portal major version
            var installation = CliOptions.Current.TiaInstallation;
            if (installation == null)
            {
                Api.Global.Openness().Initialize(tiaMajorVersion: tiaMajorVersion);
                return;
            }

            var apiDirectory = Path.Combine(installation, "PublicAPI", $"V{TiaMajorVersion}", "net48");
            if (!File.Exists(Path.Combine(apiDirectory, "Siemens.Engineering.Base.dll")))
            {
                throw new DirectoryNotFoundException($"The selected installation has no V{TiaMajorVersion} .NET Framework Openness API in '{apiDirectory}'.");
            }

            // The package also discovers other installations when passed a directory. Pin its selection.
            Api.Global.Openness().Initialize(tiaPortalInstallationDirectory: new DirectoryInfo(installation),
                engineeringAssemblySelector: candidates => candidates.FirstOrDefault(file =>
                    string.Equals(file.DirectoryName, apiDirectory, StringComparison.OrdinalIgnoreCase))
                    ?? throw new FileNotFoundException($"No matching Siemens assembly in '{apiDirectory}'."),
                tiaMajorVersion: TiaMajorVersion);
        }

        /// <summary>
        /// Read-only check whether the current user is a member of the 'Siemens TIA Openness' group.
        /// Unlike <see cref="IsUserInGroup"/> this never tries to add the user to the group.
        /// </summary>
        public static bool CheckUserInGroup()
        {
            return Api.Global.Openness().IsUserInGroup();
        }

        public static async Task<bool> IsUserInGroup()
        {
            if (Api.Global.Openness().IsUserInGroup())
            {
                // user is in group
                return true;
            }
            else
            {
                return await Api.Global.Openness().AddUserToGroupAsync();
            }
        }
    }
}
