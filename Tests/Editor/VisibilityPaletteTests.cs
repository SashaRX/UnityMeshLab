using NUnit.Framework;

namespace SashaRX.UnityMeshLab.Tests
{
    /// <summary>The Visibility tab's colours: an object's state is drawn in the interface's colour for it, everywhere.</summary>
    public class VisibilityPaletteTests
    {
        [Test]
        public void AStateTakesTheThemesColour()
        {
            Assert.AreEqual(UiState.Error, VisibilityPalette.Ui(VisibilityState.Hidden));
            Assert.AreEqual(UiState.Warning, VisibilityPalette.Ui(VisibilityState.MostlyHidden));
            Assert.AreEqual(UiState.Ok, VisibilityPalette.Ui(VisibilityState.Visible));
            Assert.AreEqual(UiTheme.StateColor(UiState.Error), VisibilityPalette.Of(VisibilityState.Hidden));
        }

        [Test]
        public void AnObjectTooFarToTellIsNotDrawnAsNeverSeen()
        {
            var never = new VisibilityResult { state = VisibilityState.Hidden };
            var far = new VisibilityResult { state = VisibilityState.Hidden, tooFar = true };
            Assert.AreEqual(UiState.Error, VisibilityPalette.Ui(never));
            Assert.AreEqual(UiState.NotRun, VisibilityPalette.Ui(far));
            Assert.AreEqual(UiTheme.StateColor(UiState.NotRun), VisibilityPalette.Of(far));
        }

        [Test]
        public void TheFillIsTheStatesColourAndFainterThroughWalls()
        {
            var seen = VisibilityPalette.Fill(VisibilityState.Hidden, false);
            var through = VisibilityPalette.Fill(VisibilityState.Hidden, true);
            var state = VisibilityPalette.Of(VisibilityState.Hidden);
            Assert.AreEqual(state.r, seen.r);
            Assert.AreEqual(state.g, through.g);
            Assert.That(through.a, Is.LessThan(seen.a));
            Assert.That(through.a, Is.GreaterThan(0f));
            Assert.That(VisibilityPalette.SeenFromLine.a, Is.LessThan(VisibilityPalette.SeenFrom.a));
        }
    }
}
