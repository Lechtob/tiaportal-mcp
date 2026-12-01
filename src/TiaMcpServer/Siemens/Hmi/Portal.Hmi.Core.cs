using Siemens.Engineering;
using Siemens.Engineering.Compiler;
using Siemens.Engineering.HW;
using Siemens.Engineering.HW.Features;
using Siemens.Engineering.HmiUnified;
using Siemens.Engineering.SW;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;

namespace TiaMcpServer.Siemens
{
    public partial class Portal
    {
        // WinCC Unified HMI software: resolving it and summarising what it holds.
        //
        // Callers: the GetHmiSummary tool in McpServer.Hmi.Objects.cs and the generic reader in
        // Portal.Hmi.Objects.cs. Affected API: none existing - every member here is new. Reads and
        // writes no data files.
        //
        // The software path is the one GetProjectTree shows for the line starting with
        // "HmiSoftware:", e.g. "HMI_1/HMI_RT_1" - the same path grammar the PLC tools use.
        //
        // Only ResolveUnifiedSoftware and CompileUnifiedSoftware touch a type of Siemens.Engineering.WinCCUnified.dll.
        // That assembly does not exist before TIA Portal V19, and the JIT resolves the types of a
        // method when it compiles it, so the reference has to stay behind the version check in a
        // method that is not inlined. Everything else works on IEngineeringObject.

        private HmiBlocklistMode CurrentHmiBlocklist =>
            PortalRuntimeVersion.GetHmiBlocklistMode(Current?.PortalVersion, CliOptions.Current.ForceHmiBlocklist);

        #region hmi software

        /// <summary>The first TIA Portal version that ships the WinCC Unified Openness assembly.</summary>
        public const int MinVersionForHmiUnified = 19;

        /// <summary>
        /// Resolves a software path to its WinCC Unified HMI software, throwing rather than
        /// returning null so callers wrapped in Operation.Run get a decorated PortalException.
        /// </summary>
        private IEngineeringObject GetHmiSoftwareOrThrow(string softwarePath)
        {
            return GetHmiContainerOrThrow(softwarePath).Software;
        }

        private SoftwareContainer GetHmiContainerOrThrow(string softwarePath)
        {
            if (IsProjectNull())
            {
                throw new PortalException(PortalErrorCode.InvalidState, "No project is open in TIA Portal");
            }

            var container = GetSoftwareContainer(softwarePath);
            if (container?.Software is PlcSoftware)
            {
                throw new PortalException(PortalErrorCode.InvalidParams,
                    $"'{softwarePath}' is PLC software. Use 'CompilePlcSoftware' to compile it.");
            }

            if (Engineering.TiaMajorVersion < MinVersionForHmiUnified)
            {
                throw new PortalException(
                    PortalErrorCode.NotSupported,
                    $"WinCC Unified needs TIA Portal V{MinVersionForHmiUnified} or newer; this server runs against V{Engineering.TiaMajorVersion}.");
            }

            if (container == null || ResolveUnifiedSoftware(container) == null)
            {
                throw new PortalException(
                    PortalErrorCode.NotFound,
                    $"No WinCC Unified HMI software found at '{softwarePath}'. Use 'GetProjectTree' to discover " +
                    "valid software paths; the HMI software is the line starting with 'HmiSoftware:'.");
            }

            return container;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static IEngineeringObject? ResolveUnifiedSoftware(SoftwareContainer container)
        {
            return container.Software is HmiSoftware hmiSoftware ? hmiSoftware : null;
        }

        /// <summary>
        /// Compiles the Unified software at the project-tree path and returns its Siemens compiler result.
        /// </summary>
        public CompilerResult CompileHmiSoftware(string softwarePath)
        {
            return Operation.Run(_logger, nameof(CompileHmiSoftware), PortalErrorCode.InvalidState,
                () => CompileUnifiedSoftware(GetHmiContainerOrThrow(softwarePath))
                    ?? throw new PortalException(PortalErrorCode.NotSupported,
                        $"No compile service is available for WinCC Unified HMI software '{softwarePath}'."),
                ("softwarePath", softwarePath));
        }

        /// <summary>
        /// Compiles the WinCC Unified HMI software of a container, or returns null when the
        /// container holds something else or its device hierarchy has no compile service.
        ///
        /// HmiSoftware is no service provider - unlike PlcSoftware it has no GetService - so the
        /// compile service is taken from the device item that hosts the software and, failing
        /// that, from the items and the device above it.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static CompilerResult? CompileUnifiedSoftware(SoftwareContainer container)
        {
            if (container.Software is not HmiSoftware)
            {
                return null;
            }

            IEngineeringObject? current = container.Parent as DeviceItem;

            while (current != null)
            {
                var compilable = (current as IEngineeringServiceProvider)?.GetService<ICompilable>();

                if (compilable != null)
                {
                    return compilable.Compile();
                }

                current = current is DeviceItem item ? item.Parent : null;
            }

            return null;
        }

        #endregion

        #region summary

        /// <summary>
        /// What one HMI software contains: every composition it exposes with its item count.
        /// Read through the Openness meta API rather than typed properties, so a composition
        /// added by a later TIA Portal version shows up without a code change.
        /// </summary>
        public HmiSummary GetHmiSummary(string softwarePath)
        {
            return Operation.Run(_logger, nameof(GetHmiSummary), PortalErrorCode.NotFound,
                () =>
                {
                    var software = GetHmiSoftwareOrThrow(softwarePath);

                    var summary = new HmiSummary
                    {
                        SoftwarePath = softwarePath,
                        Blocklist = CurrentHmiBlocklist,
                        Name = ReadHmiText(software, "Name") ?? string.Empty,
                        TypeName = software.GetType().Name
                    };

                    DescribeHmiDevice(softwarePath, summary);

                    foreach (var info in software.GetCompositionInfos().OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase))
                    {
                        var section = new HmiSection { Name = info.Name };

                        try
                        {
                            var target = software.GetComposition(info.Name);

                            if (target is IEngineeringObject part)
                            {
                                section.Kind = HmiNode.ObjectKind;
                                section.TypeName = part.GetType().Name;
                            }
                            else if (target != null)
                            {
                                section.Kind = HmiNode.CompositionKind;
                                section.TypeName = target.GetType().Name;
                                section.Count = CountHmiItems(target);
                            }
                            else
                            {
                                section.Kind = HmiNode.CompositionKind;
                                section.Count = 0;
                            }
                        }
                        catch (Exception ex)
                        {
                            // One unreadable composition must not hide the others.
                            section.Error = ex.Message;
                        }

                        summary.Sections.Add(section);
                    }

                    return summary;
                },
                ("softwarePath", softwarePath));
        }

        /// <summary>
        /// Names the device that hosts the software and its type identifier (the order number),
        /// which is what tells a Unified Basic Panel from a Comfort Panel or a PC runtime.
        /// Best effort: a device that does not answer leaves the fields empty.
        /// </summary>
        private void DescribeHmiDevice(string softwarePath, HmiSummary summary)
        {
            try
            {
                IEngineeringObject? current = GetSoftwareContainer(softwarePath)?.Parent as DeviceItem;

                while (current is DeviceItem item)
                {
                    current = item.Parent;
                }

                if (current is not Device device)
                {
                    return;
                }

                summary.DeviceName = device.Name;
                summary.DeviceTypeIdentifier = device.TypeIdentifier;

                if (string.IsNullOrEmpty(summary.DeviceTypeIdentifier))
                {
                    // A panel reports its order number on the head module, not on the station.
                    summary.DeviceTypeIdentifier = device.DeviceItems
                        .Select(i => i.TypeIdentifier)
                        .FirstOrDefault(t => !string.IsNullOrEmpty(t));
                }
            }
            catch (Exception)
            {
                // The summary is still useful without the device details.
            }
        }

        #endregion
    }

    /// <summary>What a WinCC Unified HMI software contains, in one object.</summary>
    public class HmiSummary
    {
        public HmiBlocklistMode Blocklist { get; set; }

        public string Name { get; set; } = string.Empty;

        public string SoftwarePath { get; set; } = string.Empty;

        public string TypeName { get; set; } = string.Empty;

        public string? DeviceName { get; set; }

        /// <summary>Type identifier of the hosting device, usually "OrderNumber:.../Version".</summary>
        public string? DeviceTypeIdentifier { get; set; }

        /// <summary>One entry per composition of the HMI software, ordered by name.</summary>
        public List<HmiSection> Sections { get; set; } = new List<HmiSection>();
    }

    /// <summary>One composition (or single child object) of the HMI software.</summary>
    public class HmiSection
    {
        /// <summary>The composition name; use it as the first segment of an object path.</summary>
        public string Name { get; set; } = string.Empty;

        /// <summary>"Composition" or "Object".</summary>
        public string? Kind { get; set; }

        public string? TypeName { get; set; }

        /// <summary>Number of items; null for a single child object.</summary>
        public int? Count { get; set; }

        /// <summary>Set instead of Count when the composition could not be read.</summary>
        public string? Error { get; set; }
    }
}
