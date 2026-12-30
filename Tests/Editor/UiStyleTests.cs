using NUnit.Framework;
using UnityEngine;

namespace SashaRX.MeshLab.Tests
{
    public class UiStyleTests
    {
        [Test]
        public void AStyleIsKeptWithinAThemeAndMadeAnewForTheOther()
        {
            int made = 0;
            var style = new UiStyle(() => { ++made; return new GUIStyle(); });
            Assert.AreEqual(0, made, "the editor's styles are there only within an event");
            var dark = style.For(true);
            Assert.AreSame(dark, style.For(true));
            Assert.AreEqual(1, made);
            var light = style.For(false);
            Assert.AreNotSame(dark, light);
            Assert.AreSame(light, style.For(false));
            Assert.AreEqual(2, made);
        }
    }
}
