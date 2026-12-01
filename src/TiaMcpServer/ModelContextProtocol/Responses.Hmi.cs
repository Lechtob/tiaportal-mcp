using System.Collections.Generic;
using TiaMcpServer.Siemens;

namespace TiaMcpServer.ModelContextProtocol
{
    // Response types of the WinCC Unified tools in McpServer.Hmi.*.cs.

    public class ResponseHmiSummary : ResponseMessage
    {
        public string? Name { get; set; }

        public string? SoftwarePath { get; set; }

        public string? TypeName { get; set; }

        /// <summary>Name of the device that hosts the HMI software.</summary>
        public string? DeviceName { get; set; }

        /// <summary>Type identifier of that device, usually its order number and version.</summary>
        public string? DeviceTypeIdentifier { get; set; }

        /// <summary>
        /// One entry per composition of the HMI software with its item count. A section name is
        /// the first segment of an object path for GetHmiObject.
        /// </summary>
        public IEnumerable<HmiSection>? Sections { get; set; }
    }

    public class ResponseHmiObject : ResponseMessage
    {
        public string? SoftwarePath { get; set; }

        /// <summary>The canonical form of the requested path, with keys spelled as stored.</summary>
        public string? ObjectPath { get; set; }

        /// <summary>The object or composition at ObjectPath, with its children.</summary>
        public HmiNode? Object { get; set; }

        /// <summary>Objects described in full in this answer.</summary>
        public int? ObjectCount { get; set; }

        /// <summary>
        /// True when the object budget ran out, so some children came back as stubs. Read those
        /// by their Path, or narrow the call with a lower depth or includeAttributes false.
        /// </summary>
        public bool? Truncated { get; set; }
    }
}
