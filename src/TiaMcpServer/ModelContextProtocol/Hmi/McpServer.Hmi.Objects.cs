using ModelContextProtocol;
using ModelContextProtocol.Server;
using System;
using System.ComponentModel;
using System.Linq;
using System.Text.Json.Nodes;
using TiaMcpServer.Siemens;

namespace TiaMcpServer.ModelContextProtocol
{
    public static partial class McpServer
    {
        // GetHmiObject is deliberately generic. Openness has no export for screens, so reading one
        // means walking its objects, and the object model is far too wide for a tool per type.
        // Named tools for the common cases (screens, HMI tags, alarms) build on the same reader.

        #region hmi

        [McpServerTool(Name = "CompileHmiSoftware", Title = "Compile HMI software", Destructive = false, Idempotent = true, OpenWorld = false, UseStructuredContent = true),
         Description("Compile the WinCC Unified HMI software at the project-tree path and show its complete compiler report. Use 'CompilePlcSoftware' for a PLC.")]
        public static ResponseCompile CompileHmiSoftware(
            [Description("softwarePath: the WinCC Unified HMI software path shown by GetProjectTree")] string softwarePath)
        {
            try
            {
                return BuildCompileResponse(Portal.CompileHmiSoftware(softwarePath), softwarePath);
            }
            catch (PortalException ex)
            {
                throw new McpException(DescribeHmiError(ex), ex);
            }
        }

        [McpServerTool(Name = "GetHmiSummary", Title = "Get HMI summary", ReadOnly = true, OpenWorld = false, UseStructuredContent = true),
         Description("Counts of everything one WinCC Unified HMI software holds - screens, HMI tags and tag tables, connections, alarms, logs, script modules, text and graphic lists - plus the hosting device and its type identifier, in a single call. Each section name is the first segment of an object path for 'GetHmiObject'")]
        public static ResponseHmiSummary GetHmiSummary(
            [Description("softwarePath: defines the path in the project structure to the HMI software, e.g. 'HMI_1/HMI_RT_1'")] string softwarePath)
        {
            try
            {
                var summary = Portal.GetHmiSummary(softwarePath);

                var filled = summary.Sections
                    .Where(s => s.Count > 0)
                    .Select(s => $"{s.Name} {s.Count}")
                    .ToList();

                return new ResponseHmiSummary
                {
                    Message = $"HMI software '{summary.Name}'" +
                              (string.IsNullOrEmpty(summary.DeviceName) ? string.Empty : $" on '{summary.DeviceName}'") +
                              (filled.Count > 0 ? $": {string.Join(", ", filled)}" : ": no items yet"),
                    Name = summary.Name,
                    SoftwarePath = summary.SoftwarePath,
                    TypeName = summary.TypeName,
                    DeviceName = summary.DeviceName,
                    DeviceTypeIdentifier = summary.DeviceTypeIdentifier,
                    Sections = summary.Sections,
                    Meta = Ok(new JsonObject
                    {
                        ["hmiBlocklistMode"] = summary.Blocklist.ToString(),
                        ["sectionCount"] = summary.Sections.Count
                    })
                };
            }
            catch (PortalException pex)
            {
                throw new McpException(DescribeHmiError(pex), pex);
            }
            catch (Exception ex) when (ex is not McpException)
            {
                throw new McpException($"Unexpected error summarising HMI software '{softwarePath}': {ex.Message}", ex);
            }
        }

        [McpServerTool(Name = "GetHmiObject", Title = "Get HMI object", ReadOnly = true, OpenWorld = false, UseStructuredContent = true),
         Description("Read any object or composition of a WinCC Unified HMI software by object path: its attributes, its child compositions and parts, and optionally the levels below. Covers screens, screen items, dynamizations, event handlers with their script code, HMI tags, connections and alarms. Start with an empty objectPath or a section from 'GetHmiSummary', then follow the 'Path' of the returned nodes")]
        public static ResponseHmiObject GetHmiObject(
            [Description("softwarePath: defines the path in the project structure to the HMI software, e.g. 'HMI_1/HMI_RT_1'")] string softwarePath,
            [Description("objectPath: '/'-separated path below the HMI software, alternating composition name and item key, e.g. 'Screens/Main/ScreenItems/Button_1'. An item can also be addressed by position as '[0]'. Empty reads the HMI software itself")] string objectPath = "",
            [Description("depth: levels below the target that are described in full, 0 to 6, default 0. Children one level further are listed with name, type and path only")] int depth = 0,
            [Description("includeAttributes: false lists the structure without attribute values, which is much faster on large compositions")] bool includeAttributes = true,
            [Description("attributeFilter: optional regular expression on the attribute name, e.g. '^(Left|Top|Width|Height|Text)$'")] string attributeFilter = "",
            [Description("maxItems: most items listed per composition, default 50; 'Count' still reports the total")] int maxItems = 50,
            [Description("includeMeta: also report what Openness says about each node - access mode and types of every attribute, the types a composition can create and the available actions")] bool includeMeta = false)
        {
            try
            {
                var result = Portal.GetHmiObject(softwarePath, objectPath, depth, includeAttributes, attributeFilter, maxItems, includeMeta);
                var where = string.IsNullOrEmpty(result.ObjectPath) ? "the HMI software" : $"'{result.ObjectPath}'";

                return new ResponseHmiObject
                {
                    Message = $"{result.Node.Kind} {where} ({result.Node.TypeName}) read from '{softwarePath}', " +
                              $"{result.ObjectCount} object(s) described" +
                              (result.Truncated ? "; the object budget ran out, read the remaining stubs by their Path" : string.Empty),
                    SoftwarePath = result.SoftwarePath,
                    ObjectPath = result.ObjectPath,
                    Object = result.Node,
                    ObjectCount = result.ObjectCount,
                    Truncated = result.Truncated,
                    Meta = Ok(new JsonObject
                    {
                        ["hmiBlocklistMode"] = result.Blocklist.ToString(),
                        ["objectCount"] = result.ObjectCount,
                        ["truncated"] = result.Truncated
                    })
                };
            }
            catch (PortalException pex)
            {
                throw new McpException(DescribeHmiError(pex), pex);
            }
            catch (Exception ex) when (ex is not McpException)
            {
                throw new McpException($"Unexpected error reading '{objectPath}' from HMI software '{softwarePath}': {ex.Message}", ex);
            }
        }

        /// <summary>
        /// The portal message plus the Openness reason behind it. A PortalException that wraps an
        /// unexpected error only says "GetHmiObject failed"; the cause is what the caller needs.
        /// </summary>
        private static string DescribeHmiError(PortalException pex)
        {
            var reason = pex.InnerException?.Message;

            return string.IsNullOrWhiteSpace(reason) || pex.Message.Contains(reason!)
                ? pex.Message
                : $"{pex.Message}: {reason}";
        }

        #endregion
    }
}
