// VisibilityPalette.cs — the colours of the Visibility tab. An object's state is
// one of the interface's states (never seen is an error, mostly hidden a warning,
// visible is fine, too far to tell was not judged), so the list, the wire boxes and the fill take the theme's
// colour for it. What only the Scene view draws (places, the eyes that saw the
// selected object) has its colour here, in one place.
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static class VisibilityPalette
    {
        /// <summary>The places at the edges of the walking, where they stand closer.</summary>
        internal static readonly Color EdgePlace = new Color(1f, .85f, .3f, .9f);

        /// <summary>The places in the open, and a result's places.</summary>
        internal static readonly Color OpenPlace = new Color(.3f, .8f, 1f, .8f);

        /// <summary>The places whose eyes saw the selected object.</summary>
        internal static readonly Color SeenFrom = new Color(1f, .9f, .2f);

        /// <summary>The lines from those eyes to the object: the same colour, faint.</summary>
        internal static readonly Color SeenFromLine = new Color(SeenFrom.r, SeenFrom.g, SeenFrom.b, .3f);

        // The fill over a listed object's mesh: fainter through walls, where it covers what is in front.
        const float FillAlpha = .7f, FillThroughWallsAlpha = .45f;

        internal static UiState Ui(VisibilityState state) => state switch
        {
            VisibilityState.Hidden => UiState.Error,
            VisibilityState.MostlyHidden => UiState.Warning,
            _ => UiState.Ok,
        };

        /// <summary>An object's state as the tab shows it: one too far from every place to tell was not judged.</summary>
        internal static UiState Ui(VisibilityResult result) =>
            result.state == VisibilityState.Hidden && result.tooFar ? UiState.NotRun : Ui(result.state);

        internal static Color Of(VisibilityState state) => UiTheme.StateColor(Ui(state));

        internal static Color Of(VisibilityResult result) => UiTheme.StateColor(Ui(result));

        internal static Color Fill(VisibilityState state, bool throughWalls) => Fill(Ui(state), throughWalls);

        internal static Color Fill(UiState state, bool throughWalls)
        {
            var colour = UiTheme.StateColor(state);
            colour.a = throughWalls ? FillThroughWallsAlpha : FillAlpha;
            return colour;
        }
    }
}
