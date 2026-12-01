using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using TiaMcpServer.Siemens;

namespace TiaMcpServer.Test
{
    /// <summary>
    /// Tests for the conversion of Openness attribute values into JSON-safe values, which is what
    /// keeps a WinCC Unified read from failing during serialization. These tests need TIA Portal
    /// to be installed (the converter knows Openness types) but do not connect to it and do not
    /// open a project.
    /// </summary>
    [TestClass]
    public class Test9HmiValueConverter
    {
        [TestInitialize]
        public void ClassInit()
        {
            Engineering.TiaMajorVersion = Settings.TiaMajorVersion;
            Openness.Initialize(Engineering.TiaMajorVersion);
        }

        [TestMethod]
        public void Test_900_ToPlain_KeepsNullStringAndBool()
        {
            // Act and assert
            Assert.IsNull(HmiValueConverter.ToPlain(null));
            Assert.AreEqual("Text", HmiValueConverter.ToPlain("Text"));
            Assert.AreEqual(true, HmiValueConverter.ToPlain(true));
        }

        [TestMethod]
        public void Test_901_ToPlain_WidensIntegersAndKeepsFloatingPoint()
        {
            // Act and assert
            Assert.AreEqual(7L, HmiValueConverter.ToPlain((byte)7));
            Assert.AreEqual(-3L, HmiValueConverter.ToPlain((short)-3));
            Assert.AreEqual(10L, HmiValueConverter.ToPlain(10));
            Assert.AreEqual(1.5d, HmiValueConverter.ToPlain(1.5f));
            Assert.AreEqual(2.25d, HmiValueConverter.ToPlain(2.25d));
        }

        [TestMethod]
        public void Test_902_ToPlain_WritesValuesJsonCannotHoldAsText()
        {
            // Act and assert: JSON has no NaN, no Infinity and no unsigned 64 bit range
            Assert.AreEqual("NaN", HmiValueConverter.ToPlain(double.NaN));
            Assert.AreEqual("Infinity", HmiValueConverter.ToPlain(float.PositiveInfinity));
            Assert.AreEqual("18446744073709551615", HmiValueConverter.ToPlain(ulong.MaxValue));
        }

        [TestMethod]
        public void Test_903_ToPlain_WritesEnumsByNameAndDatesInvariant()
        {
            // Act and assert
            Assert.AreEqual("Friday", HmiValueConverter.ToPlain(DayOfWeek.Friday));
            Assert.AreEqual("2026-10-08T08:00:00.0000000Z",
                HmiValueConverter.ToPlain(new DateTime(2026, 10, 8, 8, 0, 0, DateTimeKind.Utc)));
            Assert.AreEqual("de-DE", HmiValueConverter.ToPlain(new CultureInfo("de-DE")));
        }

        [TestMethod]
        public void Test_904_ToPlain_WritesColorsAsHex()
        {
            // Arrange: System.Drawing.Color through reflection, as the converter reads it
            var opaque = Color(255, 0, 128, 255);
            var transparent = Color(128, 1, 2, 3);

            // Act and assert
            Assert.AreEqual("#0080FF", HmiValueConverter.ToPlain(opaque));
            Assert.AreEqual("#80010203", HmiValueConverter.ToPlain(transparent));
        }

        [TestMethod]
        public void Test_905_ToPlain_ConvertsListsItemByItem()
        {
            // Act
            var list = HmiValueConverter.ToPlain(new object?[] { 1, "a", null, new[] { 2, 3 } }) as List<object?>;

            // Assert
            Assert.IsNotNull(list);
            Assert.AreEqual(4, list!.Count);
            Assert.AreEqual(1L, list[0]);
            Assert.AreEqual("a", list[1]);
            Assert.IsNull(list[2]);
            CollectionAssert.AreEqual(new object?[] { 2L, 3L }, (List<object?>)list[3]!);
        }

        [TestMethod]
        public void Test_906_ToPlain_CutsLongListsAndSaysSo()
        {
            // Act
            var list = HmiValueConverter.ToPlain(Enumerable.Range(0, HmiValueConverter.MaxListItems + 50).ToArray()) as List<object?>;

            // Assert: the items up to the limit plus one marker entry
            Assert.IsNotNull(list);
            Assert.AreEqual(HmiValueConverter.MaxListItems + 1, list!.Count);
            StringAssert.Contains(list[list.Count - 1] as string, "list cut");
        }

        [TestMethod]
        public void Test_907_ToPlain_FallsBackToToStringForUnknownTypes()
        {
            // Act and assert: an unknown type must degrade, never throw
            Assert.AreEqual("1.2", HmiValueConverter.ToPlain(new Version(1, 2)));
        }

        private static object Color(int a, int r, int g, int b)
        {
            var type = Type.GetType("System.Drawing.Color, System.Drawing, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b03f5f7f11d50a3a", throwOnError: true)!;
            var fromArgb = type.GetMethod("FromArgb", new[] { typeof(int), typeof(int), typeof(int), typeof(int) })!;

            return fromArgb.Invoke(null, new object[] { a, r, g, b })!;
        }
    }
}
