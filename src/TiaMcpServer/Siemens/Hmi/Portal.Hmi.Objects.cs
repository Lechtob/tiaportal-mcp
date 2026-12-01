using Siemens.Engineering;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;

namespace TiaMcpServer.Siemens
{
    public partial class Portal
    {
        // Generic reader for the WinCC Unified object model.
        //
        // Callers: the GetHmiObject tool in McpServer.Hmi.Objects.cs. Affected API: none existing -
        // every member here is new. Reads and writes no data files.
        //
        // Why generic: Openness V21 has no export for screens, so the only way to read one is to
        // walk its objects. The Unified assembly holds some 50 screen item types, 89 part types and
        // 108 enums; a typed reader per type would never be complete. Every one of those objects is
        // an IEngineeringObject that describes itself through GetAttributeInfos and
        // GetCompositionInfos, so one walker covers them all - including types a later TIA Portal
        // version adds.
        //
        // Object path grammar: '/'-separated, starting at the HMI software. A segment below an
        // object names one of its compositions ("Screens", "ScreenItems", "EventHandlers", "Font");
        // a segment below a composition names one of its items by key, or by position as "[0]".
        // The key is the item's Name where it has one, else PropertyName (dynamizations),
        // "PropertyName:EventType" (property event handlers), EventType (event handlers) or the
        // culture name (multilingual text items). Example:
        // "Screens/Main/ScreenItems/Button_1/EventHandlers/Tapped".
        //
        // Parts are not compositions: Openness hands out a button's Font, an event handler's Script
        // or a dynamization's ValueConverter as the value of an attribute. Such an object is shown
        // inline with the attributes of its owner, together with its own non-empty compositions,
        // and its attribute name is a valid path segment too (".../EventHandlers/Tapped/Script").
        //
        // Failure handling: one attribute or composition that cannot be read is reported in place
        // and the read goes on. A run of failures, or a TIA Portal process that has gone away,
        // stops the read with a message naming where the run began - a getter can take TIA Portal
        // down, and that message is then the only trace of which one it was.

        #region generic object reader

        /// <summary>Most objects one call describes in full; beyond it the rest come back as stubs.</summary>
        public const int HmiObjectBudget = 1500;

        /// <summary>
        /// Reads the object or composition at <paramref name="objectPath"/> below the HMI software.
        /// </summary>
        /// <param name="softwarePath">Path of the HMI software, e.g. "HMI_1/HMI_RT_1".</param>
        /// <param name="objectPath">Object path as described above; empty reads the HMI software itself.</param>
        /// <param name="depth">
        /// How many levels below the target are described in full. Items one level further are
        /// listed as stubs (key and type only), so depth 0 still shows what is there.
        /// </param>
        /// <param name="includeAttributes">False lists structure only, which is much faster.</param>
        /// <param name="attributeFilter">Optional regular expression on the attribute name.</param>
        /// <param name="maxItems">Most items listed per composition.</param>
        /// <param name="includeMeta">
        /// Adds what Openness reports about the object itself: access mode and types of each
        /// attribute, the types a composition can create and the actions it offers.
        /// </param>
        public HmiReadResult GetHmiObject(
            string softwarePath,
            string objectPath,
            int depth = 0,
            bool includeAttributes = true,
            string attributeFilter = "",
            int maxItems = 50,
            bool includeMeta = false)
        {
            return Operation.Run(_logger, nameof(GetHmiObject), PortalErrorCode.NotFound,
                () =>
                {
                    var context = new HmiReadContext
                    {
                        Blocklist = CurrentHmiBlocklist,
                        IncludeAttributes = includeAttributes,
                        IncludeMeta = includeMeta,
                        MaxItems = Math.Max(1, maxItems),
                        Filter = BuildHmiAttributeFilter(attributeFilter),
                        Remaining = HmiObjectBudget,
                        PortalGone = IsCurrentPortalGone
                    };

                    var software = GetHmiSoftwareOrThrow(softwarePath);
                    var (target, path, name) = ResolveHmiPath(software, objectPath, context);
                    var levels = Math.Max(0, Math.Min(depth, 6));

                    var node = target is IEngineeringObject engineeringObject
                        ? DescribeHmiObject(engineeringObject, name, path, levels, context)
                        : DescribeHmiComposition(target, name, path, levels, context);

                    return new HmiReadResult
                    {
                        SoftwarePath = softwarePath,
                        ObjectPath = path,
                        Node = node,
                        Blocklist = context.Blocklist,
                        ObjectCount = HmiObjectBudget - context.Remaining,
                        Truncated = context.Truncated
                    };
                },
                ("softwarePath", softwarePath), ("objectPath", objectPath));
        }

        /// <summary>Failed reads in a row after which a read gives up.</summary>
        public const int HmiMaxConsecutiveFailures = 25;

        private sealed class HmiReadContext
        {
            public HmiBlocklistMode Blocklist;
            public bool BlocksAttribute(string name) => Blocklist != HmiBlocklistMode.Inactive && HmiUnsafeAttributes.Contains(name);
            public bool BlocksObject(object value) => Blocklist != HmiBlocklistMode.Inactive && HmiUnsafeTypes.Contains(value.GetType().Name);
            public bool IncludeAttributes;
            public bool IncludeMeta;
            public int MaxItems;
            public Regex? Filter;
            public int Remaining;
            public bool Truncated;

            /// <summary>True when the TIA Portal process behind this read has gone away.</summary>
            public Func<bool>? PortalGone;

            /// <summary>Key attribute names per item type, so a long list asks Openness only once.</summary>
            public readonly Dictionary<Type, string[]> KeyAttributes = new Dictionary<Type, string[]>();

            private int _consecutiveFailures;
            private string? _runStart;

            public void Succeeded()
            {
                _consecutiveFailures = 0;
                _runStart = null;
            }

            /// <summary>
            /// Records a read that threw. Returns normally for an isolated failure, which the
            /// caller then reports in place. Throws when TIA Portal is gone or the failures no
            /// longer look isolated, naming the read the run started with.
            /// </summary>
            public void Failed(string where, Exception ex)
            {
                _consecutiveFailures++;
                _runStart ??= $"{where}: {OneLine(ex.Message)}";

                var gone = false;

                try
                {
                    gone = PortalGone?.Invoke() ?? false;
                }
                catch (Exception)
                {
                    // Not being able to tell is not a reason to stop.
                }

                if (gone)
                {
                    throw new PortalException(
                        PortalErrorCode.InvalidState,
                        $"TIA Portal went away while the HMI object model was being read. First failed read: {_runStart}. " +
                        "Check TIA Portal for a crash dialog, restart it if needed and call 'Connect' again.",
                        null,
                        ex);
                }

                if (_consecutiveFailures >= HmiMaxConsecutiveFailures)
                {
                    throw new PortalException(
                        PortalErrorCode.InvalidState,
                        $"{_consecutiveFailures} reads in a row failed, so the read was stopped. First failed read: {_runStart}. " +
                        "TIA Portal may have stopped answering; check it for a dialog or a crash before reading again.",
                        null,
                        ex);
                }
            }

            private static string OneLine(string? text)
            {
                return Regex.Replace(text ?? string.Empty, @"\s+", " ").Trim();
            }
        }

        private bool IsCurrentPortalGone()
        {
            var context = Current;

            return context != null && !IsAlive(context);
        }

        private static Regex? BuildHmiAttributeFilter(string? attributeFilter)
        {
            if (string.IsNullOrWhiteSpace(attributeFilter))
            {
                return null;
            }

            try
            {
                return new Regex(attributeFilter, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            }
            catch (ArgumentException ex)
            {
                throw new PortalException(
                    PortalErrorCode.InvalidParams,
                    $"'attributeFilter' is not a valid regular expression: {ex.Message}");
            }
        }

        #endregion

        #region path resolution

        private static IEnumerable<string> SplitHmiPath(string? objectPath)
        {
            return (objectPath ?? string.Empty)
                .Replace('\\', '/')
                .Split(['/'], StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Trim())
                .Where(s => s.Length > 0 && s != ".");
        }

        private static string JoinHmiPath(string path, string segment)
        {
            return string.IsNullOrEmpty(path) ? segment : $"{path}/{segment}";
        }

        /// <summary>
        /// Walks an object path down from the HMI software. Returns the target (an
        /// IEngineeringObject or a composition), its canonical path and the name of its last
        /// segment. Every miss names what would have been valid at that point, so a caller can
        /// correct the path without a second lookup.
        /// </summary>
        private static (object Target, string Path, string Name) ResolveHmiPath(
            IEngineeringObject software, string? objectPath, HmiReadContext context)
        {
            object current = software;
            var path = string.Empty;
            var name = ReadHmiText(software, "Name") ?? software.GetType().Name;

            foreach (var segment in SplitHmiPath(objectPath))
            {
                if (current is IEngineeringObject engineeringObject)
                {
                    if (context.BlocksObject(engineeringObject))
                    {
                        throw new PortalException(
                            PortalErrorCode.NotSupported,
                            $"'{path}' ({engineeringObject.GetType().Name}) cannot be read. {HmiSkippedReason}");
                    }

                    var infos = engineeringObject.GetCompositionInfos();
                    var info = infos.FirstOrDefault(i => i.Name.Equals(segment, StringComparison.OrdinalIgnoreCase));

                    if (info == null)
                    {
                        // A part: an object Openness hands out as the value of an attribute.
                        var attribute = engineeringObject.GetAttributeInfos()
                            .FirstOrDefault(a => a.Name.Equals(segment, StringComparison.OrdinalIgnoreCase));

                        if (attribute != null && context.BlocksAttribute(attribute.Name))
                        {
                            throw new PortalException(
                                PortalErrorCode.NotSupported,
                                $"'{JoinHmiPath(path, attribute.Name)}' cannot be read. {HmiSkippedReason}");
                        }

                        if (attribute != null && engineeringObject.GetAttribute(attribute.Name) is IEngineeringObject part)
                        {
                            current = part;
                            name = attribute.Name;
                            path = JoinHmiPath(path, attribute.Name);

                            continue;
                        }

                        throw new PortalException(
                            PortalErrorCode.NotFound,
                            $"'{segment}' is neither a composition nor an object-valued attribute of " +
                            $"{DescribeHmiPosition(path, engineeringObject)}. Compositions: {JoinHmiNames(infos.Select(i => i.Name))}.");
                    }

                    var next = engineeringObject.GetComposition(info.Name);

                    if (next == null)
                    {
                        throw new PortalException(
                            PortalErrorCode.NotFound,
                            $"'{info.Name}' of {DescribeHmiPosition(path, engineeringObject)} is empty.");
                    }

                    current = next;
                    name = info.Name;
                    path = JoinHmiPath(path, info.Name);
                }
                else
                {
                    var (item, key) = FindHmiItem(current, segment, context);

                    if (item == null)
                    {
                        var keys = EnumerateHmiItems(current)
                            .Take(30)
                            .Select((element, index) => GetHmiItemKey(element, context) ?? $"[{index}]");

                        throw new PortalException(
                            PortalErrorCode.NotFound,
                            $"No item '{segment}' in '{path}'. Available: {JoinHmiNames(keys)}. " +
                            "An item can also be addressed by position, e.g. '[0]'.");
                    }

                    current = item;
                    name = key;
                    path = JoinHmiPath(path, key);
                }
            }

            return (current, path, name);
        }

        private static string DescribeHmiPosition(string path, IEngineeringObject engineeringObject)
        {
            return string.IsNullOrEmpty(path)
                ? $"the HMI software ({engineeringObject.GetType().Name})"
                : $"'{path}' ({engineeringObject.GetType().Name})";
        }

        private static string JoinHmiNames(IEnumerable<string> names)
        {
            var list = names.ToList();

            return list.Count == 0 ? "(none)" : string.Join(", ", list);
        }

        private static IEnumerable<IEngineeringObject> EnumerateHmiItems(object composition)
        {
            if (composition is not IEnumerable sequence)
            {
                yield break;
            }

            foreach (var item in sequence)
            {
                if (item is IEngineeringObject engineeringObject)
                {
                    yield return engineeringObject;
                }
            }
        }

        private static (IEngineeringObject? Item, string Key) FindHmiItem(object composition, string segment, HmiReadContext context)
        {
            var position = ParseHmiPosition(segment);
            var index = 0;

            foreach (var item in EnumerateHmiItems(composition))
            {
                // By position: only the addressed item needs its key read.
                if (position < 0 || position == index)
                {
                    var key = GetHmiItemKey(item, context);

                    if (position == index || (key != null && key.Equals(segment, StringComparison.OrdinalIgnoreCase)))
                    {
                        return (item, key ?? $"[{index}]");
                    }
                }

                index++;
            }

            return (null, segment);
        }

        /// <summary>The index of a "[3]" segment, or -1 when the segment is a key.</summary>
        private static int ParseHmiPosition(string segment)
        {
            if (segment.Length > 2 && segment[0] == '[' && segment[segment.Length - 1] == ']' &&
                int.TryParse(segment.Substring(1, segment.Length - 2), NumberStyles.None, CultureInfo.InvariantCulture, out var position))
            {
                return position;
            }

            return -1;
        }

        /// <summary>
        /// The text that addresses an item inside its composition, or null when the item has no
        /// identifying attribute and can only be addressed by position.
        /// </summary>
        private static string? GetHmiItemKey(IEngineeringObject item, HmiReadContext context)
        {
            var type = item.GetType();

            if (!context.KeyAttributes.TryGetValue(type, out var attributes))
            {
                attributes = ChooseHmiKeyAttributes(item, context);
                context.KeyAttributes[type] = attributes;
            }

            if (attributes.Length == 0)
            {
                return null;
            }

            var parts = attributes.Select(a => ReadHmiText(item, a, context)).ToList();

            return parts.Any(string.IsNullOrEmpty) ? null : string.Join(":", parts);
        }

        private static string[] ChooseHmiKeyAttributes(IEngineeringObject item, HmiReadContext context)
        {
            if (context.BlocksObject(item))
            {
                return [];
            }

            HashSet<string> names;

            try
            {
                names = new HashSet<string>(item.GetAttributeInfos().Select(a => a.Name), StringComparer.Ordinal);
                context.Succeeded();
            }
            catch (Exception ex) when (ex is not PortalException)
            {
                // Reported like any other failed read: this call has ended TIA Portal before,
                // and swallowing it here would hide where a run of failures began.
                context.Failed($"an item of type {item.GetType().Name} (listing its attributes to find its key)", ex);

                return [];
            }

            if (names.Contains("Name"))
            {
                return ["Name"];
            }

            if (names.Contains("PropertyName"))
            {
                return names.Contains("EventType") ? ["PropertyName", "EventType"] : ["PropertyName"];
            }

            if (names.Contains("EventType"))
            {
                return ["EventType"];
            }

            return names.Contains("Language") ? ["Language"] : [];
        }

        /// <summary>An attribute as text, or null when it is missing, empty or cannot be read.</summary>
        /// <param name="context">When given, a failed read counts towards the failure run of that read.</param>
        private static string? ReadHmiText(IEngineeringObject engineeringObject, string attribute, HmiReadContext? context = null)
        {
            try
            {
                var value = engineeringObject.GetAttribute(attribute);

                context?.Succeeded();

                return value is Language language
                    ? HmiValueConverter.LanguageName(language)
                    : Convert.ToString(value, CultureInfo.InvariantCulture);
            }
            catch (Exception ex) when (ex is not PortalException)
            {
                context?.Failed($"attribute '{attribute}' of an item of type {engineeringObject.GetType().Name} (its key)", ex);

                return null;
            }
        }

        #endregion

        #region describing

        private static HmiNode DescribeHmiObject(
            IEngineeringObject engineeringObject, string name, string path, int depth, HmiReadContext context)
        {
            context.Remaining--;

            var node = new HmiNode
            {
                Kind = HmiNode.ObjectKind,
                Name = name,
                TypeName = engineeringObject.GetType().Name,
                Path = path
            };

            if (context.BlocksObject(engineeringObject))
            {
                node.Error = HmiSkippedReason;

                return node;
            }

            if (context.IncludeAttributes)
            {
                node.Attributes = ReadHmiAttributes(engineeringObject, path, context.Filter, 0, context);
            }

            if (context.IncludeMeta)
            {
                node.AttributeInfos = DescribeHmiAttributeInfos(engineeringObject);
                node.Invocations = DescribeHmiInvocations(() => engineeringObject.GetInvocationInfos());
            }

            var children = new List<HmiNode>();

            foreach (var info in ReadHmiCompositionInfos(engineeringObject, path, node, context))
            {
                var childPath = JoinHmiPath(path, info.Name);

                try
                {
                    var target = engineeringObject.GetComposition(info.Name);

                    context.Succeeded();

                    if (target is MultilingualText text)
                    {
                        // A text that Openness hands out as a child (the comment of an HMI tag)
                        // reads like one that is an attribute (the text of a button).
                        if (context.IncludeAttributes && (context.Filter == null || context.Filter.IsMatch(info.Name)))
                        {
                            node.Attributes ??= new Dictionary<string, object?>(StringComparer.Ordinal);
                            node.Attributes[info.Name] = HmiValueConverter.MultilingualTextToPlain(text);
                        }
                    }
                    else if (target is IEngineeringObject part)
                    {
                        children.Add(DescribeOrStub(part, info.Name, childPath, depth, context));
                    }
                    else if (target != null)
                    {
                        children.Add(DescribeHmiComposition(target, info.Name, childPath, depth, context));
                    }
                }
                catch (Exception ex) when (ex is not PortalException)
                {
                    context.Failed($"'{childPath}'", ex);

                    // One unreadable composition must not hide the rest of the object.
                    children.Add(new HmiNode
                    {
                        Kind = HmiNode.CompositionKind,
                        Name = info.Name,
                        Path = childPath,
                        Error = ex.Message
                    });
                }
            }

            node.Children = children.Count > 0 ? children : null;

            return node;
        }

        private static HmiNode DescribeHmiComposition(
            object composition, string name, string path, int depth, HmiReadContext context)
        {
            var node = new HmiNode
            {
                Kind = HmiNode.CompositionKind,
                Name = name,
                TypeName = composition.GetType().Name,
                Path = path
            };

            var items = new List<HmiNode>();

            try
            {
                node.Count = CountHmiItems(composition);

                if (context.IncludeMeta && composition is IEngineeringComposition engineeringComposition)
                {
                    node.Creatable = DescribeHmiCreationInfos(engineeringComposition);
                    node.Invocations = DescribeHmiInvocations(() => engineeringComposition.GetInvocationInfos());
                }

                var index = 0;

                foreach (var item in EnumerateHmiItems(composition))
                {
                    if (index >= context.MaxItems)
                    {
                        node.Truncated = true;
                        break;
                    }

                    var key = GetHmiItemKey(item, context) ?? $"[{index}]";

                    items.Add(DescribeOrStub(item, key, JoinHmiPath(path, key), depth, context));
                    index++;
                }
            }
            catch (Exception ex) when (ex is not PortalException)
            {
                context.Failed($"'{path}' (listing its items)", ex);
                node.Error = ex.Message;
            }

            node.Children = items.Count > 0 ? items : null;

            return node;
        }

        /// <summary>
        /// Describes a child in full while depth and budget last, and as a stub (name, type and
        /// path only) afterwards - so the caller always sees what exists and how to address it.
        /// </summary>
        private static HmiNode DescribeOrStub(
            IEngineeringObject engineeringObject, string name, string path, int depth, HmiReadContext context)
        {
            if (depth > 0)
            {
                if (context.Remaining > 0)
                {
                    return DescribeHmiObject(engineeringObject, name, path, depth - 1, context);
                }

                context.Truncated = true;
            }

            return new HmiNode
            {
                Kind = HmiNode.ObjectKind,
                Name = name,
                TypeName = engineeringObject.GetType().Name,
                Path = path
            };
        }

        private static IEnumerable<EngineeringCompositionInfo> ReadHmiCompositionInfos(
            IEngineeringObject engineeringObject, string path, HmiNode node, HmiReadContext context)
        {
            try
            {
                return engineeringObject.GetCompositionInfos().ToList();
            }
            catch (Exception ex) when (ex is not PortalException)
            {
                context.Failed($"'{path}' (listing its compositions)", ex);
                node.Error = ex.Message;

                return [];
            }
        }

        // Reads that are never made, because they end the TIA Portal process instead of throwing.
        //
        // Observed on TIA Portal V21 with a Unified Basic Panel (6AV2 123-3GB32-0AW0, firmware
        // 21.0.1.0), each of them reproducibly or with the TIA Portal message quoted:
        //  - GetAttribute("ConfirmationType") on an HmiTag;
        //  - listing the attributes of the HmiRuntimeSetting of the HMI software, where TIA Portal
        //    reports "property GMPEnabled is not supported by this device version" and then exits;
        //  - reading the key of an HmiDiscreteAlarm, which lists its attributes first (an alarm
        //    carries the audit attribute AuditClass).
        // Both belong to the GMP and audit option, which that panel does not have. The remaining
        // entries are the other members of the same option in the Unified assembly; they are
        // skipped as a precaution and have not been tried one by one, because a try that goes
        // wrong costs the user their TIA Portal session and whatever was not saved in it.
        //
        // A skipped attribute is reported in place, keyed "$skipped"; a skipped object carries the
        // reason in its Error. The request uses the release of its attached instance for every check.

        /// <summary>Attribute names that are never read, whatever the type that carries them.</summary>
        private static readonly HashSet<string> HmiUnsafeAttributes = new HashSet<string>(StringComparer.Ordinal)
        {
            "ConfirmationType",
            "GmpRelevant",
            "MandatoryCommenting",
            "RequiredFunctionRights",
            "GMPEnabled",
            "IsGmpEnabled",
            "GeneralESIGCommentsStrategy",
            "AuditClass",
            "CommentRequired",
            "ConfirmationMode",
            "RuntimeSettings"
        };

        /// <summary>Types whose objects are never read at all, not even to list their attributes.</summary>
        private static readonly HashSet<string> HmiUnsafeTypes = new HashSet<string>(StringComparer.Ordinal)
        {
            "HmiRuntimeSetting",
            "HmiAuditClass",
            "HmiAlarmAuditClass",
            "HmiAuditTrail",
            "HmiDiscreteAlarm",
            "HmiAnalogAlarm"
        };

        public const string HmiSkippedReason =
            "Not read: on TIA Portal V21 this read has ended the TIA Portal process, or it belongs to the same GMP and audit option as one that did.";

        /// <summary>
        /// Every attribute of an object as a JSON-safe value. An attribute whose getter throws is
        /// reported in place, keyed "$error", rather than failing the whole read.
        /// </summary>
        private static Dictionary<string, object?> ReadHmiAttributes(
            IEngineeringObject engineeringObject, string path, Regex? filter, int nesting, HmiReadContext context)
        {
            var result = new Dictionary<string, object?>(StringComparer.Ordinal);

            if (context.BlocksObject(engineeringObject))
            {
                result["$skipped"] = HmiSkippedReason;

                return result;
            }

            IEnumerable<EngineeringAttributeInfo> infos;

            try
            {
                infos = engineeringObject.GetAttributeInfos().ToList();
            }
            catch (Exception ex) when (ex is not PortalException)
            {
                context.Failed($"'{path}' (listing its attributes)", ex);
                result["$error"] = ex.Message;

                return result;
            }

            foreach (var info in infos)
            {
                if (filter != null && !filter.IsMatch(info.Name))
                {
                    continue;
                }

                if (IsHmiSecretName(info.Name))
                {
                    result[info.Name] = HmiRedacted;

                    continue;
                }

                if (context.BlocksAttribute(info.Name))
                {
                    result[info.Name] = new Dictionary<string, object?> { ["$skipped"] = HmiSkippedReason };

                    continue;
                }

                object? value;

                try
                {
                    value = engineeringObject.GetAttribute(info.Name);
                    context.Succeeded();
                }
                catch (Exception ex) when (ex is not PortalException)
                {
                    context.Failed($"attribute '{info.Name}' of '{path}' ({engineeringObject.GetType().Name})", ex);
                    result[info.Name] = new Dictionary<string, object?> { ["$error"] = ex.Message };

                    continue;
                }

                result[info.Name] = HmiValueConverter.ToPlain(
                    value,
                    nested => ReadNestedHmiObject(nested, JoinHmiPath(path, info.Name), nesting, context));
            }

            // A connection keeps its PLC password as the Value of a driver property that is only
            // named by its PropertyName.
            if (result.TryGetValue("PropertyName", out var propertyName) && result.ContainsKey("Value") &&
                propertyName is string text && IsHmiSecretName(text))
            {
                result["Value"] = HmiRedacted;
            }

            return result;
        }

        /// <summary>Shown instead of a value that is a password or another secret.</summary>
        public const string HmiRedacted = "(redacted)";

        private static bool IsHmiSecretName(string name)
        {
            return name.IndexOf("Password", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("Secret", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>Levels of objects-inside-attribute-values that are followed.</summary>
        private const int HmiMaxPartNesting = 4;

        /// <summary>
        /// An engineering object found as an attribute value - a part such as a font, a script or
        /// a value converter: its attributes and its non-empty compositions, tagged with its type.
        /// Bounded by nesting and by the object budget, because such a value can point back at
        /// its owner.
        /// </summary>
        private static object ReadNestedHmiObject(IEngineeringObject nested, string path, int nesting, HmiReadContext context)
        {
            var result = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["$type"] = nested.GetType().Name
            };

            if (context.BlocksObject(nested))
            {
                result["$skipped"] = HmiSkippedReason;

                return result;
            }

            if (nesting >= HmiMaxPartNesting || context.Remaining <= 0)
            {
                if (context.Remaining <= 0)
                {
                    context.Truncated = true;
                }

                result["$truncated"] = true;

                return result;
            }

            context.Remaining--;

            foreach (var pair in ReadHmiAttributes(nested, path, null, nesting + 1, context))
            {
                result[pair.Key] = pair.Value;
            }

            foreach (var info in ReadHmiCompositionInfos(nested, path, new HmiNode(), context))
            {
                var childPath = JoinHmiPath(path, info.Name);

                try
                {
                    var target = nested.GetComposition(info.Name);

                    context.Succeeded();

                    if (target is IEngineeringObject part)
                    {
                        result[info.Name] = ReadNestedHmiObject(part, childPath, nesting + 1, context);
                    }
                    else if (target != null && CountHmiItems(target) > 0)
                    {
                        var items = new List<object?>();

                        foreach (var item in EnumerateHmiItems(target))
                        {
                            if (items.Count >= context.MaxItems)
                            {
                                items.Add($"... (more than {context.MaxItems} items, list cut)");
                                break;
                            }

                            items.Add(ReadNestedHmiObject(item, $"{childPath}/[{items.Count}]", nesting + 1, context));
                        }

                        result[info.Name] = items;
                    }
                }
                catch (Exception ex) when (ex is not PortalException)
                {
                    context.Failed($"'{childPath}'", ex);
                    result[info.Name] = new Dictionary<string, object?> { ["$error"] = ex.Message };
                }
            }

            return result;
        }

        private static int CountHmiItems(object composition)
        {
            if (composition is ICollection collection)
            {
                return collection.Count;
            }

            var property = composition.GetType().GetProperty("Count", BindingFlags.Public | BindingFlags.Instance);

            if (property != null && property.GetIndexParameters().Length == 0 && property.GetValue(composition) is int count)
            {
                return count;
            }

            return EnumerateHmiItems(composition).Count();
        }

        #endregion

        #region meta

        private static Dictionary<string, string> DescribeHmiAttributeInfos(IEngineeringObject engineeringObject)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);

            try
            {
                foreach (var info in engineeringObject.GetAttributeInfos())
                {
                    result[info.Name] = $"{info.AccessMode}: {JoinHmiTypes(info.SupportedTypes)}";
                }
            }
            catch (Exception ex)
            {
                result["$error"] = ex.Message;
            }

            return result;
        }

        /// <summary>One line per creatable type: "HmiButton(Name: String*)", '*' marking a mandatory parameter.</summary>
        private static List<string> DescribeHmiCreationInfos(IEngineeringComposition composition)
        {
            var result = new List<string>();

            try
            {
                foreach (var info in composition.GetCreationInfos())
                {
                    var parameters = info.ParameterInfos
                        .Select(p => $"{p.Name}: {JoinHmiTypes(p.SupportedTypes)}{(p.IsMandatory ? "*" : string.Empty)}");

                    result.Add($"{HmiTypeName(info.Type)}({string.Join(", ", parameters)})");
                }
            }
            catch (Exception ex)
            {
                result.Add($"$error: {ex.Message}");
            }

            return result;
        }

        /// <summary>One line per action: "Export(path: DirectoryInfo): IEnumerable`1".</summary>
        private static List<string> DescribeHmiInvocations(Func<IEnumerable<EngineeringInvocationInfo>> read)
        {
            var result = new List<string>();

            try
            {
                foreach (var info in read())
                {
                    var parameters = info.ParameterInfos.Select(p => $"{p.Name}: {HmiTypeName(p.Type)}");

                    result.Add($"{info.Name}({string.Join(", ", parameters)}): {HmiTypeName(info.Type)}");
                }
            }
            catch (Exception ex)
            {
                result.Add($"$error: {ex.Message}");
            }

            return result;
        }

        private static string JoinHmiTypes(IEnumerable? types)
        {
            if (types == null)
            {
                return string.Empty;
            }

            var names = new List<string>();

            foreach (var type in types)
            {
                var name = type is Type runtimeType
                    ? HmiTypeName(runtimeType)
                    : Convert.ToString(type, CultureInfo.InvariantCulture) ?? string.Empty;

                if (!names.Contains(name))
                {
                    names.Add(name);
                }
            }

            return string.Join("|", names);
        }

        /// <summary>"Int32?" for Nullable&lt;Int32&gt; and "IList&lt;String&gt;" for a generic, instead of "Nullable`1".</summary>
        private static string HmiTypeName(Type? type)
        {
            if (type == null)
            {
                return string.Empty;
            }

            var underlying = Nullable.GetUnderlyingType(type);

            if (underlying != null)
            {
                return HmiTypeName(underlying) + "?";
            }

            if (!type.IsGenericType)
            {
                return type.Name;
            }

            var tick = type.Name.IndexOf('`');
            var name = tick < 0 ? type.Name : type.Name.Substring(0, tick);

            return $"{name}<{string.Join(", ", type.GetGenericArguments().Select(HmiTypeName))}>";
        }

        #endregion
    }

    /// <summary>The answer of one generic HMI read.</summary>
    public class HmiReadResult
    {
        public HmiBlocklistMode Blocklist { get; set; }

        public string SoftwarePath { get; set; } = string.Empty;

        /// <summary>The canonical form of the requested path, with keys spelled as stored.</summary>
        public string ObjectPath { get; set; } = string.Empty;

        public HmiNode Node { get; set; } = new HmiNode();

        /// <summary>Objects described in full.</summary>
        public int ObjectCount { get; set; }

        /// <summary>True when the object budget ran out and some children came back as stubs.</summary>
        public bool Truncated { get; set; }
    }

    /// <summary>
    /// One object or composition of the HMI object model. A stub carries only Kind, Name,
    /// TypeName and Path; read it again by its Path to get the rest.
    /// </summary>
    public class HmiNode
    {
        public const string ObjectKind = "Object";

        public const string CompositionKind = "Composition";

        /// <summary>"Object" or "Composition".</summary>
        public string? Kind { get; set; }

        /// <summary>The composition name below an object, or the item key below a composition.</summary>
        public string? Name { get; set; }

        public string? TypeName { get; set; }

        /// <summary>Object path from the HMI software to this node; feed it back into GetHmiObject.</summary>
        public string? Path { get; set; }

        /// <summary>Compositions only: number of items, also when Children was cut at maxItems.</summary>
        public int? Count { get; set; }

        /// <summary>Compositions only: true when Children holds fewer items than Count.</summary>
        public bool? Truncated { get; set; }

        /// <summary>Objects only: attribute name to JSON-safe value.</summary>
        public Dictionary<string, object?>? Attributes { get; set; }

        /// <summary>An object's compositions and parts, or a composition's items.</summary>
        public List<HmiNode>? Children { get; set; }

        /// <summary>Set when this node could not be read; the message is the Openness reason.</summary>
        public string? Error { get; set; }

        /// <summary>With includeMeta: attribute name to "AccessMode: Type|Type".</summary>
        public Dictionary<string, string>? AttributeInfos { get; set; }

        /// <summary>With includeMeta, compositions only: the types that can be created.</summary>
        public List<string>? Creatable { get; set; }

        /// <summary>With includeMeta: the actions Openness offers on this node.</summary>
        public List<string>? Invocations { get; set; }
    }
}
