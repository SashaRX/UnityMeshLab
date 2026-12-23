// JsonTextTests.cs — the JSON a command takes and answers with (JsonText): what is read comes back the same, a slip in
// it is named with its line and column, and numbers are written as JSON has them whatever the machine's language.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using NUnit.Framework;

namespace SashaRX.UnityMeshLab.Tests
{
    public class JsonTextTests
    {
        enum Kind { StaticProp }

        [Test]
        public void EveryKindOfValueIsReadAsItsOwn()
        {
            var read = JsonText.ParseObject("{\"text\": \"a\\\"b\\\\c\\n\\u0041\", \"whole\": -12, \"part\": 1.5e2, \"yes\": true, \"no\": false, \"none\": null, \"list\": [1, [], {}]}");

            Assert.AreEqual("a\"b\\c\nA", read["text"]);
            Assert.AreEqual(-12L, read["whole"]);
            Assert.AreEqual(150.0, read["part"]);
            Assert.AreEqual(true, read["yes"]);
            Assert.AreEqual(false, read["no"]);
            Assert.IsNull(read["none"]);
            var list = (List<object>)read["list"];
            Assert.AreEqual(1L, list[0]);
            Assert.AreEqual(0, ((List<object>)list[1]).Count);
            Assert.AreEqual(0, ((Dictionary<string, object>)list[2]).Count);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void WhatIsWrittenIsReadBackTheSame(bool indented)
        {
            const string text = "Кресло \"SM_Chair\"\t\\ \u0001 €";
            var value = new Dictionary<string, object>
            {
                ["text"] = text, ["whole"] = 9007199254740993L, ["part"] = 0.1, ["flag"] = true, ["none"] = null,
                ["list"] = new List<object> { "a", 2L, new Dictionary<string, object> { ["b"] = "c" } }, ["empty"] = new List<object>(),
            };

            var read = JsonText.ParseObject(JsonText.Write(value, indented));

            CollectionAssert.AreEqual(value.Keys, read.Keys);
            Assert.AreEqual(text, read["text"]);
            Assert.AreEqual(9007199254740993L, read["whole"]);
            Assert.AreEqual(0.1, read["part"]);
            Assert.AreEqual("c", ((Dictionary<string, object>)((List<object>)read["list"])[2])["b"]);
        }

        [Test]
        public void WhatJsonDoesNotHaveIsWrittenAsWhatItHas()
        {
            string json = JsonText.Write(new Dictionary<string, object>
            {
                ["enum"] = Kind.StaticProp, ["not_a_number"] = double.NaN, ["endless"] = float.PositiveInfinity, ["array"] = new[] { 1, 2 }, ["query"] = new[] { "b", "a" }.OrderBy(s => s),
            }, false);

            var read = JsonText.ParseObject(json);
            Assert.AreEqual("StaticProp", read["enum"]);
            Assert.IsNull(read["not_a_number"]);
            Assert.IsNull(read["endless"]);
            CollectionAssert.AreEqual(new object[] { 1L, 2L }, (List<object>)read["array"]);
            CollectionAssert.AreEqual(new object[] { "a", "b" }, (List<object>)read["query"]);
        }

        [Test]
        public void ANumberHasAPointInEveryLanguage()
        {
            var before = Thread.CurrentThread.CurrentCulture;
            Thread.CurrentThread.CurrentCulture = new CultureInfo("ru-RU");
            try
            {
                StringAssert.Contains("0.5", JsonText.Write(new Dictionary<string, object> { ["part"] = 0.5f }));
                Assert.AreEqual(0.5, JsonText.ParseObject("{\"part\": 0.5}")["part"]);
            }
            finally { Thread.CurrentThread.CurrentCulture = before; }
        }

        [TestCase("{\"a\": 1,\n \"b\" 2}", "line 2")]
        [TestCase("{'a': 1}", "line 1")]
        [TestCase("{\"a\": 1} more", "line 1")]
        [TestCase("{\"a\": [1, 2", "line 1")]
        [TestCase("{\"a\": tru}", "line 1")]
        [TestCase("", "line 1")]
        public void ASlipIsNamedWithItsPlace(string text, string place)
        {
            var error = Assert.Throws<FormatException>(() => JsonText.ParseObject(text));
            StringAssert.Contains(place, error.Message);
        }

        [Test]
        public void AListIsNoObject() => Assert.Throws<FormatException>(() => JsonText.ParseObject("[1]"));

        [Test]
        public void ATextNestedWithoutEndIsRefusedAndNotFollowedToTheStacksEnd()
            => Assert.Throws<FormatException>(() => JsonText.Parse(new string('[', 100000)));
    }
}
