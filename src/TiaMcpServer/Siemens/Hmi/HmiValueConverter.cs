using Siemens.Engineering;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;

namespace TiaMcpServer.Siemens
{
    /// <summary>
    /// Turns an Openness attribute value into something a JSON serializer can always write:
    /// null, string, bool, a number, a list or a string-keyed dictionary.
    ///
    /// Callers: the generic HMI reader in Portal.Hmi.Objects.cs and Test9HmiValueConverter.
    /// Affected API: none existing - this is a new type. Reads and writes no data files.
    /// Pure value handling, no Openness call - tested without TIA Portal.
    ///
    /// Why: WinCC Unified attributes are frequently not primitives - multilingual texts, colors,
    /// enums and nested engineering objects. Handing such a value to the MCP SDK as-is fails
    /// during serialization, after the tool has already returned, so the client only sees
    /// "An error occurred invoking ..." without a reason. Converting here keeps every read
    /// answerable, and an unknown type degrades to its ToString() instead of failing the call.
    /// </summary>
    public static class HmiValueConverter
    {
        /// <summary>Lists longer than this are cut; a marker entry says how many were dropped.</summary>
        public const int MaxListItems = 200;

        private const int MaxListNesting = 3;

        /// <param name="value">The raw value as Openness returned it.</param>
        /// <param name="nested">
        /// Called for an engineering object found as a value (other than a multilingual text).
        /// Null renders such an object as its type name only.
        /// </param>
        public static object? ToPlain(object? value, Func<IEngineeringObject, object?>? nested = null)
        {
            return ToPlain(value, nested, 0);
        }

        private static object? ToPlain(object? value, Func<IEngineeringObject, object?>? nested, int nesting)
        {
            switch (value)
            {
                case null:
                    return null;

                case string text:
                    return text;

                case bool flag:
                    return flag;

                case char character:
                    return character.ToString();

                case sbyte or byte or short or ushort or int or uint or long:
                    return Convert.ToInt64(value, CultureInfo.InvariantCulture);

                case ulong large:
                    return large <= long.MaxValue ? (object)(long)large : large.ToString(CultureInfo.InvariantCulture);

                case float single:
                    return FiniteOrText(single);

                case double number:
                    return FiniteOrText(number);

                case decimal exact:
                    return exact;

                case DateTime dateTime:
                    return dateTime.ToString("o", CultureInfo.InvariantCulture);

                case DateTimeOffset dateTimeOffset:
                    return dateTimeOffset.ToString("o", CultureInfo.InvariantCulture);

                case TimeSpan timeSpan:
                    return timeSpan.ToString("c", CultureInfo.InvariantCulture);

                case Guid guid:
                    return guid.ToString();

                case Enum enumValue:
                    return enumValue.ToString();

                case Type type:
                    return type.Name;

                case CultureInfo culture:
                    return culture.Name;

                case FileSystemInfo file:
                    return file.FullName;

                case MultilingualText multilingualText:
                    return MultilingualTextToPlain(multilingualText);

                case Language language:
                    return LanguageName(language);
            }

            var color = ColorToText(value!);
            if (color != null)
            {
                return color;
            }

            if (value is IEngineeringObject engineeringObject)
            {
                return nested != null
                    ? nested(engineeringObject)
                    : new Dictionary<string, object?> { ["$type"] = engineeringObject.GetType().Name };
            }

            if (value is IEnumerable sequence)
            {
                if (nesting >= MaxListNesting)
                {
                    return value!.ToString();
                }

                var list = new List<object?>();

                foreach (var item in sequence)
                {
                    if (list.Count >= MaxListItems)
                    {
                        list.Add($"... (more than {MaxListItems} items, list cut)");
                        break;
                    }

                    list.Add(ToPlain(item, nested, nesting + 1));
                }

                return list;
            }

            return value!.ToString();
        }

        /// <summary>
        /// One entry per project language, keyed by culture name: { "de-DE": "...", "en-US": "..." }.
        /// A language that cannot be named is keyed by its position instead of being dropped.
        /// </summary>
        public static Dictionary<string, object?> MultilingualTextToPlain(MultilingualText text)
        {
            var result = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            var index = 0;

            foreach (var item in text.Items)
            {
                var key = LanguageName(item.Language) ?? $"[{index}]";

                result[key] = item.Text;
                index++;
            }

            return result;
        }

        public static string? LanguageName(Language? language)
        {
            try
            {
                return language?.Culture?.Name;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// "#RRGGBB", or "#AARRGGBB" when the color is not opaque. Detected by type name and read
        /// through reflection so this file does not need a System.Drawing reference; anything
        /// that is not a System.Drawing.Color returns null.
        /// </summary>
        public static string? ColorToText(object value)
        {
            var type = value.GetType();

            if (type.FullName != "System.Drawing.Color")
            {
                return null;
            }

            try
            {
                var a = ReadByte(type, value, "A");
                var r = ReadByte(type, value, "R");
                var g = ReadByte(type, value, "G");
                var b = ReadByte(type, value, "B");

                return a == 255
                    ? $"#{r:X2}{g:X2}{b:X2}"
                    : $"#{a:X2}{r:X2}{g:X2}{b:X2}";
            }
            catch (Exception)
            {
                return value.ToString();
            }
        }

        private static byte ReadByte(Type type, object instance, string property)
        {
            var info = type.GetProperty(property, BindingFlags.Public | BindingFlags.Instance);

            return Convert.ToByte(info?.GetValue(instance), CultureInfo.InvariantCulture);
        }

        // JSON has no NaN or Infinity; a serializer throws on them.
        private static object FiniteOrText(double number)
        {
            return double.IsNaN(number) || double.IsInfinity(number)
                ? number.ToString(CultureInfo.InvariantCulture)
                : (object)number;
        }
    }
}
