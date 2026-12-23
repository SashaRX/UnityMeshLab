// UiTheme.cs — the one place for the colours and sizes of Mesh Lab's tabs.
//
// A tab never writes a colour literal, a button height or a field width: it names
// a role (UiRole) or a state (UiState) and the theme answers. The rules behind the
// numbers are in Documentation~/Dev/UI_GUIDELINES.md.
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>What a button does, which decides its colour. Most buttons are <see cref="Neutral"/>.</summary>
    internal enum UiRole
    {
        /// <summary>No colour: everything that is not one of the roles below.</summary>
        Neutral,
        /// <summary>The tab's main action (Calculate, Generate, Run): one per screen.</summary>
        Primary,
        /// <summary>Writes the result where it belongs, or fixes what a check found (Apply, Fix, Save).</summary>
        Apply,
        /// <summary>Looks and changes nothing (Check, Scan, Preview).</summary>
        Check,
        /// <summary>Replaces a file on disk (Overwrite FBX).</summary>
        Overwrite,
        /// <summary>Removes or resets something that cannot be read back from the screen (Delete, Clear, Reset).</summary>
        Danger,
    }

    /// <summary>The state of a step, a check or a row, shown as an icon and a colour.</summary>
    internal enum UiState
    {
        /// <summary>Not run yet.</summary>
        NotRun,
        Ok,
        /// <summary>Works, and the user should look at it.</summary>
        Warning,
        /// <summary>Blocks the next step.</summary>
        Error,
        /// <summary>Calculated before its inputs changed.</summary>
        Stale,
        Running,
        /// <summary>Turned off or not needed for this input.</summary>
        Skipped,
    }

    internal static class UiTheme
    {
        // ── Buttons ──
        /// <summary>The tab's main action.</summary>
        internal const float PrimaryHeight = 30f;
        /// <summary>A section's action.</summary>
        internal const float ActionHeight = 24f;
        /// <summary>A button in a list or table row.</summary>
        internal const float RowButtonHeight = 18f;
        internal const float RowButtonWidth = 50f;
        /// <summary>A row button whose word does not fit the short one (Delete, Deselect).</summary>
        internal const float RowWideButtonWidth = 70f;
        /// <summary>A row's button of one sign: take the row out of its list.</summary>
        internal const float RowIconButtonWidth = 22f;
        internal const int PrimaryFontSize = 13;

        // ── Lists ──
        internal const float RowHeight = 20f;
        internal const float StateIconWidth = 16f;
        /// <summary>How far small text is lowered to stand in the middle of a row as tall as a state's icon or a row's button.</summary>
        internal const int SmallTextDrop = 2;
        /// <summary>The name of a check in a table of checks, each with its state, numbers and buttons (Cleanup's Mesh checks).</summary>
        internal const float CheckNameWidth = 118f;
        /// <summary>The side of a colour square in a key to the Scene view's colours (UiStatus.Swatch).</summary>
        internal const float SwatchSize = 12f;
        /// <summary>A source image's thumbnail in a slot: also what a file is dropped on.</summary>
        internal const float ThumbnailSize = 48f;
        /// <summary>The least side of a preview of what a tab would write.</summary>
        internal const float PreviewSize = 160f;
        /// <summary>A slot a file is dropped on, empty: darker than the panel, so it is seen before a drag.</summary>
        internal static Color DropZone => new Color(0f, 0f, 0f, .28f);
        /// <summary>A slot while a file is dragged over it.</summary>
        internal static Color DropZoneHover => new Color(PrimaryColor.r, PrimaryColor.g, PrimaryColor.b, .45f);
        // A list in a pane that stands under the settings in one scrolling column has no window height to fill.
        internal const float StackedListHeight = 320f;
        // The least height of either of two panes one above the other (UiSplit.Stack).
        internal const float PaneMinHeight = 80f;

        // ── Spacing ──
        /// <summary>Between sections.</summary>
        internal const float SectionGap = 6f;
        /// <summary>Between rows of one section.</summary>
        internal const float RowGap = 2f;
        /// <summary>Over the first line of a full-window tab's panes.</summary>
        internal const float PaneTopGap = 4f;

        // ── The settings of a tab beside the canvas ──
        /// <summary>
        /// The sidebar's width until the user drags it: a label and a field that holds the longest words of a choice
        /// ("Ambient Occlusion") with its arrow.
        /// </summary>
        internal const float SidebarWidth = 330f;
        /// <summary>
        /// The canvas keeps this much beside a tab's right column, which gives way down to its least first: less is left to
        /// the canvas only by a divider the user drags.
        /// </summary>
        internal const float CanvasMinWidth = 420f;
        /// <summary>A tab's right column at its least: a label and a list beside it.</summary>
        internal const float RightColumnMinWidth = 220f;

        // ── The settings column of a full-window tab ──
        // A label and a field (150 + 180), a section's box and margins around them, and
        // the column's own scrollbar: SettingsChrome is that surround.
        internal const float SettingsWidth = 370f;
        internal const float SettingsChrome = 36f;
        // The divider between the two can be dragged: the settings keep a label and a field
        // with their surround (the fields do not shrink, and the column has no horizontal
        // scrollbar), the result the rows of a list with its buttons.
        internal const float SettingsMinWidth = LabelWidth + FieldWidth + SettingsChrome;
        internal const float ResultMinWidth = 420f;
        // A result pane this wide holds two short toolbars on one line (UiFlow.Toolbars).
        internal const float ToolbarJoinWidth = 700f;
        internal const float SplitWidth = 6f;
        // The grip in the middle of a divider: this many square dots, a dot apart.
        internal const int SplitGripDots = 5;
        internal const float SplitGripDot = 2f;
        /// <summary>A window narrower than this stacks the settings above the result.</summary>
        internal const float StackBelowWidth = 760f;

        // ── The list of steps of a tab that works in steps (UiSteps) ──
        internal const float StepsWidth = 230f;
        // The list keeps a step's name and the action under it readable.
        internal const float StepsMinWidth = 170f;
        // A step's own two columns at their least: the settings at their default width, the divider, the result.
        internal const float StepColumnsWidth = SettingsWidth + SplitWidth + ResultMinWidth;
        // The list stands beside the step from the width that still leaves the step those; a narrower window has the
        // steps as a row of tabs over the step.
        internal const float StepsBesideWidth = StepColumnsWidth + StepsWidth + SplitWidth;
        /// <summary>Before a step that stands apart from the numbered ones.</summary>
        internal const float StepsApartGap = 8f;
        internal const int StepSummaryFontSize = 10;

        // ── Fields: fixed, never stretched to the window ──
        internal const float LabelWidth = 150f;
        internal const float NumberWidth = 64f;
        /// <summary>A slider, a popup, a text or an object field after a label.</summary>
        internal const float FieldWidth = 180f;
        // In a settings column the user dragged wider, a wide field grows with it up to this (UiFields.FieldWidth).
        internal const float FieldMaxWidth = 2f * FieldWidth;
        // In a column narrower than a label and a field (a sidebar the user dragged narrow), a wide field gives way
        // to this and no further: a slider keeps its number readable.
        internal const float FieldMinWidth = 96f;
        /// <summary>The label of a row that holds several short numbers.</summary>
        internal const float RowLabelWidth = 92f;
        internal const float SmallLabelWidth = 38f;
        internal const float SmallNumberWidth = 34f;
        internal const float CheckWidth = 16f;
        /// <summary>One level of a tree of objects, as the Hierarchy indents it.</summary>
        internal const float TreeIndent = 14f;
        /// <summary>An object's icon in a row of a tree (UiTree), as the Hierarchy draws it.</summary>
        internal const float TreeIconSize = 16f;
        internal const float DefaultsWidth = 70f;
        // A from–to slider with its two numbers is as wide as a field.
        internal const float RangeSliderWidth = 104f;
        // A list's search box: this wide where there is room, never under its minimum.
        internal const float SearchWidth = 220f;
        internal const float SearchMinWidth = 100f;

        // ── Roles ──
        static readonly Color PrimaryColor = new Color(.35f, .75f, 1f);
        static readonly Color ApplyColor = new Color(.4f, .8f, .4f);
        static readonly Color CheckColor = new Color(.6f, .75f, .9f);
        static readonly Color OverwriteColor = new Color(.95f, .6f, .2f);
        static readonly Color DangerColor = new Color(.9f, .3f, .3f);

        // ── States (text colours, readable on both skins) ──
        static readonly Color OkColor = new Color(.35f, .78f, .35f);
        static readonly Color WarningColor = new Color(.95f, .7f, .2f);
        static readonly Color ErrorColor = new Color(.95f, .35f, .3f);
        static readonly Color MutedColor = new Color(.6f, .6f, .6f);

        /// <summary>The line between two blocks of a panel.</summary>
        internal static readonly Color Separator = new Color(.3f, .3f, .3f);

        // A divider between two panes: a bar darker than the panes on either skin, so that it
        // reads as the edge of a pane, and the dots of its grip.
        static readonly Color SplitBarDark = new Color(.13f, .13f, .13f);
        static readonly Color SplitBarLight = new Color(.52f, .52f, .52f);
        static readonly Color SplitGripDark = new Color(.55f, .55f, .55f);
        static readonly Color SplitGripLight = new Color(.25f, .25f, .25f);

        /// <summary>A divider between two panes at rest.</summary>
        internal static Color SplitBar => EditorGUIUtility.isProSkin ? SplitBarDark : SplitBarLight;
        /// <summary>The dots of a divider's grip.</summary>
        internal static Color SplitGrip => EditorGUIUtility.isProSkin ? SplitGripDark : SplitGripLight;
        /// <summary>A divider under the pointer: on the way to the primary colour.</summary>
        internal static Color SplitHover => Color.Lerp(SplitBar, PrimaryColor, .55f);

        // A tree of objects (UiTree) in the Hierarchy's own colours: the picked row's band, blue while the window
        // has the focus and grey without it, and the row under the cursor lit a little.
        static readonly Color TreePickedDark = new Color(.17f, .36f, .53f);
        static readonly Color TreePickedLight = new Color(.23f, .45f, .69f);
        static readonly Color TreePickedIdleDark = new Color(.30f, .30f, .30f);
        static readonly Color TreePickedIdleLight = new Color(.68f, .68f, .68f);
        internal static Color TreePicked(bool focused) => EditorGUIUtility.isProSkin
            ? focused ? TreePickedDark : TreePickedIdleDark
            : focused ? TreePickedLight : TreePickedIdleLight;
        internal static Color TreeHover => EditorGUIUtility.isProSkin ? new Color(1f, 1f, 1f, .06f) : new Color(0f, 0f, 0f, .06f);
        /// <summary>The name on the picked row while the window has the focus.</summary>
        internal static Color TreePickedText => Color.white;
        /// <summary>What a row says after the name (a change waiting to be written), quieter than the name.</summary>
        internal static Color TreeNote => MutedColor;
        /// <summary>A divider while it is dragged: the primary colour.</summary>
        internal static Color SplitDragged => PrimaryColor;

        static readonly Color DefaultTabAccent = new Color(.70f, .76f, .82f);

        // ── A picture beside the settings it explains (UiDiagram): dark on either skin, as a viewport ──
        internal const float DiagramWidth = 372f, DiagramHeight = 212f;
        internal const float DiagramGap = 10f;
        internal const float DiagramKnob = 5f;
        internal const int DiagramFontSize = 10;
        // The bar at the left of the setting the picture shows now.
        internal const float SettingBarWidth = 3f;
        internal static readonly Color DiagramBack = new Color(.16f, .16f, .16f);
        internal static readonly Color DiagramFloor = new Color(.21f, .21f, .21f);
        internal static readonly Color DiagramWall = new Color(.55f, .55f, .55f);
        internal static readonly Color DiagramObject = new Color(.38f, .38f, .38f);
        internal static readonly Color DiagramText = new Color(.8f, .8f, .8f);
        internal static readonly Color DiagramFaint = new Color(1f, 1f, 1f, .16f);
        // Behind words that stand over what a picture draws.
        internal static readonly Color DiagramPlate = new Color(.16f, .16f, .16f);
        // The rim of a knob: what is dragged is told from a dot of the same colour.
        internal static readonly Color DiagramKnobRim = Color.white;
        /// <summary>The measure a setting sets, and the knob it is dragged by.</summary>
        internal static Color DiagramMeasure => PrimaryColor;
        internal static Color DiagramWash => new Color(PrimaryColor.r, PrimaryColor.g, PrimaryColor.b, .13f);

        /// <summary>The bar on a tab whose work is in flight: what is done of it, and the rest.</summary>
        internal static Color TabProgress => PrimaryColor;
        internal static Color TabProgressTrack => Color.Lerp(SplitBar, PrimaryColor, .25f);
        /// <summary>The whole bar while the progress is not known.</summary>
        internal static Color TabProgressUnknown => Color.Lerp(SplitBar, PrimaryColor, .6f);
        /// <summary>
        /// The tint over the done part of the tab's button, light enough to read the name through. It pulses while
        /// the work goes on: <paramref name="pulse"/> 0 is its dimmest, 1 its brightest.
        /// </summary>
        internal static Color TabProgressWash(float pulse)
        {
            Color wash = PrimaryColor;
            wash.a = Mathf.Lerp(TabProgressWashDim, TabProgressWashBright, Mathf.Clamp01(pulse));
            return wash;
        }
        const float TabProgressWashDim = .14f, TabProgressWashBright = .46f;
        /// <summary>
        /// A step's work in flight on its button (UiSteps): the done part washed in the colour of the step's state,
        /// the primary colour while the state says only that it runs; the wash pulses as a tab's does.
        /// </summary>
        internal static Color StepProgress(UiState? state) =>
            !state.HasValue || state.Value == UiState.Running || state.Value == UiState.NotRun ? PrimaryColor : StateColor(state.Value);

        internal static Color StepProgressWash(UiState? state, float pulse)
        {
            Color wash = StepProgress(state);
            wash.a = Mathf.Lerp(TabProgressWashDim, TabProgressWashBright, Mathf.Clamp01(pulse));
            return wash;
        }

        /// <summary>The bar along a step's lower edge under the wash.</summary>
        internal const float StepProgressHeight = 3f;
        /// <summary>A pipeline stage's header (UiStageRow): its icon, switch and fold on one line.</summary>
        internal const float StageHeaderHeight = 20f;

        /// <summary>The glint that runs along the bar of a tab at work.</summary>
        internal static Color TabProgressGlint => Color.Lerp(PrimaryColor, Color.white, .65f);

        // ── The guide: its pane beside a tab, and what it points at in the tab ──
        internal const float GuideWidth = 340f, GuideMinWidth = 260f, GuideMaxWidth = 640f;
        /// <summary>A tab's body keeps this much beside the guide: its settings, the divider and a view wide enough for its UV | 3D switch.</summary>
        internal const float GuideLeaves = SidebarWidth + SplitWidth + 200f;
        internal const float GuidePadding = 8f;
        internal const int GuideTitleFontSize = 15, GuideHeadingFontSize = 12;
        /// <summary>A link's words, readable on both skins.</summary>
        internal const string GuideLinkHtml = "#3c96dc";
        internal const float GuideIndent = 14f;
        /// <summary>The frame round the control a lesson points at.</summary>
        internal const float GuideFrame = 2f;
        internal static Color GuidePoint(float pulse) => Color.Lerp(PrimaryColor, Color.white, .5f * Mathf.Clamp01(pulse));
        /// <summary>Over the rest of the window for a moment when a lesson points at a new place.</summary>
        internal static Color GuideShade(float strength) => new Color(0f, 0f, 0f, .5f * Mathf.Clamp01(strength));
        internal static Color GuideNote => new Color(PrimaryColor.r, PrimaryColor.g, PrimaryColor.b, .12f);
        internal static Color GuideCallout => EditorGUIUtility.isProSkin ? new Color(.12f, .20f, .28f, .97f) : new Color(.86f, .93f, 1f, .97f);
        internal const float GuideCalloutWidth = 230f;

        // ── A bar of a toolbar dragged for a value (UiToolbar.Bar) ──
        internal const float ToolbarBarHeight = 14f;
        internal static Color ToolbarBarTrack => new Color(.15f, .15f, .15f);
        internal static Color ToolbarBarFill => new Color(.35f, .55f, .85f, .7f);
        internal static Color ToolbarExposureFill => new Color(.85f, .7f, .3f, .7f);

        // ── Cards of the Start tab ──
        internal const float CardMinWidth = 250f;
        internal const float CardBarHeight = 3f;

        /// <summary>A button's background tint, or null when the role has none.</summary>
        internal static Color? Tint(UiRole role) => role switch
        {
            UiRole.Primary => PrimaryColor,
            UiRole.Apply => ApplyColor,
            UiRole.Check => CheckColor,
            UiRole.Overwrite => OverwriteColor,
            UiRole.Danger => DangerColor,
            _ => (Color?)null,
        };

        internal static Color StateColor(UiState state) => state switch
        {
            UiState.Ok => OkColor,
            UiState.Warning => WarningColor,
            UiState.Error => ErrorColor,
            _ => MutedColor,
        };

        /// <summary>
        /// A state's words on the blue of a picked row or of a pressed chip: its own colour is too dark to be read there.
        /// </summary>
        internal static Color StateColorOnPicked(UiState state) => Color.Lerp(StateColor(state), Color.white, .75f);

        internal static string Glyph(UiState state) => state switch
        {
            UiState.Ok => "✓",
            UiState.Warning => "!",
            UiState.Error => "✗",
            UiState.Stale => "↻",
            UiState.Running => "…",
            UiState.Skipped => "⏭",
            _ => "·",
        };

        /// <summary>
        /// A tab's colour in the hub's tab bar, by its stable tool id, so a tab keeps it
        /// when tabs are reordered or modules are hidden. The accent marks where the
        /// user is; inside a tab the buttons are coloured by role, never by the tab.
        /// </summary>
        internal static Color TabAccent(string toolId) => toolId switch
        {
            "uv2_transfer" => new Color(.45f, .72f, .96f),
            "lod_generation" => new Color(.55f, .82f, .60f),
            "remesh_bake" => new Color(.96f, .66f, .43f),
            "collision_mesh" => new Color(.91f, .54f, .57f),
            "prefab_builder" => new Color(.45f, .81f, .79f),
            "cleanup" => new Color(.85f, .80f, .50f),
            "vertex_color_baking" => new Color(.87f, .58f, .80f),
            "foliage_normals" => new Color(.68f, .82f, .43f),
            "texture_channel_packer" => new Color(.51f, .76f, .86f),
            "prepare" => new Color(.93f, .75f, .42f),
            "light_probes" => new Color(.95f, .87f, .47f),
            "visibility" => new Color(.47f, .86f, .70f),
            "pivot" => new Color(.62f, .70f, .98f),
            "diagnostics" => new Color(.72f, .72f, .78f),
            "start" => new Color(.60f, .80f, 1f),
            _ => DefaultTabAccent,
        };

        /// <summary>Whether a tool id has its own tab colour (a new tab adds one to <see cref="TabAccent"/>).</summary>
        internal static bool HasTabAccent(string toolId) => TabAccent(toolId) != DefaultTabAccent;
    }
}
