using ModelContextProtocol.Server;
using System.ComponentModel;

namespace TiaMcpServer.ModelContextProtocol
{
    public static partial class McpPrompts
    {
        #region HMI Templates

        [McpServerPrompt(Name = "GetHmiSummary"), Description("Summarize one WinCC Unified HMI software: device and item counts")]
        public static string GetHmiSummary(string softwarePath)
        {
            return $@"Counts of everything one WinCC Unified HMI software holds - screens, HMI tags and tag tables, connections, alarms, logs, script modules, text and graphic lists - plus the hosting device and its type identifier, in a single call. Each section name is the first segment of an object path for GetHmiObject.

Common parameter values:
- softwarePath: the path of the HMI software as GetProjectTree shows it on the line starting with 'HmiSoftware:', normally something like 'HMI_1/HMI_RT_1'

Use the GetHmiSummary tool with these parameters:
- softwarePath: {softwarePath}";
        }

        [McpServerPrompt(Name = "GetHmiObject"), Description("Read any object of a WinCC Unified HMI software by object path")]
        public static string GetHmiObject(string softwarePath, string objectPath = "", string depth = "", string includeAttributes = "", string attributeFilter = "", string maxItems = "", string includeMeta = "")
        {
            return $@"Read any object or composition of a WinCC Unified HMI software by object path: its attributes, its child compositions and parts, and optionally the levels below. Covers screens, screen items, dynamizations, event handlers with their script code, HMI tags, connections and alarms.

Common parameter values:
- softwarePath: the path of the HMI software, normally something like 'HMI_1/HMI_RT_1'
- objectPath: '/'-separated path below the HMI software, alternating composition name and item key, e.g. 'Screens/Main/ScreenItems/Button_1'; an item can also be addressed by position as '[0]'; leave empty to read the HMI software itself
- depth: levels below the target that are described in full, 0 to 6, default 0
- includeAttributes: 'false' lists the structure without attribute values, default 'true'
- attributeFilter: optional regular expression on the attribute name, e.g. '^(Left|Top|Width|Height|Text)$'
- maxItems: most items listed per composition, default 50
- includeMeta: 'true' also reports access mode and types of every attribute, the types a composition can create and the available actions

Use the GetHmiObject tool with these parameters:
- softwarePath: {softwarePath}{OptionalParameter("objectPath", objectPath)}{OptionalParameter("depth", depth)}{OptionalParameter("includeAttributes", includeAttributes)}{OptionalParameter("attributeFilter", attributeFilter)}{OptionalParameter("maxItems", maxItems)}{OptionalParameter("includeMeta", includeMeta)}";
        }

        [McpServerPrompt(Name = "CompileHmiSoftware"), Description("Compile WinCC Unified HMI software and show the full compiler report")]
        public static string CompileHmiSoftware(string softwarePath)
        {
            return $@"Compile the WinCC Unified HMI software and show the complete compiler report.

Common parameter values:
- softwarePath: the HmiSoftware path shown by GetProjectTree, e.g. 'HMI_1/HMI_RT_1'

Use the CompileHmiSoftware tool with these parameters:
- softwarePath: {softwarePath}";
        }

        #endregion
    }
}
