using System;
using TiaMcpServer.Siemens;

namespace TiaMcpServer.Test
{
    [TestClass]
    public class Test14PortalVersion
    {
        [TestMethod]
        [DataRow(2100, "21.0", false, HmiBlocklistMode.Active)]
        [DataRow(2101, "21.1", false, HmiBlocklistMode.Inactive)]
        [DataRow(2200, "22.0", false, HmiBlocklistMode.Inactive)]
        [DataRow(1501, "15.1", false, HmiBlocklistMode.Active)]
        [DataRow(0, null, false, HmiBlocklistMode.Active)]
        [DataRow(21, null, false, HmiBlocklistMode.Active)]
        [DataRow(2101, "21.1", true, HmiBlocklistMode.Forced)]
        [DataRow(0, null, true, HmiBlocklistMode.Forced)]
        public void ExecutableVersionSelectsBlocklist(int fileMajor, string? expectedVersion, bool force, HmiBlocklistMode expectedMode)
        {
            var release = PortalRuntimeVersion.DecodeFileMajorPart(fileMajor);

            Assert.AreEqual(expectedVersion, release?.ToString());
            Assert.AreEqual(expectedMode, PortalRuntimeVersion.GetHmiBlocklistMode(release, force));
        }

        [TestMethod]
        [DataRow(@"C:\Projects\Plant.ap21_1", true)]
        [DataRow("Plant.AP21_1", true)]
        [DataRow("Plant.ap21", true)]
        [DataRow("Plant.ap20", true)]
        [DataRow("Plant.ap21_1.bak", false)]
        [DataRow("Plant.ap21_", false)]
        [DataRow("Plant.als21", false)]
        public void LocalProjectExtensionIsRecognized(string path, bool expected)
        {
            Assert.AreEqual(expected, Portal.IsLocalProjectFile(path));
        }

        [TestMethod]
        public void CommandLineCanForceTheBlocklist()
        {
            Assert.IsTrue(CliOptions.ParseArgs(new[] { "--force-hmi-blocklist" }).ForceHmiBlocklist);
        }
    }
}
