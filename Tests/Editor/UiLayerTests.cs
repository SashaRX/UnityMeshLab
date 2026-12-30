using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace SashaRX.MeshLab.Tests
{
    /// <summary>The shared interface layer (Editor/Ui): its numbers and words, away from any tab.</summary>
    public class UiLayerTests
    {
        const string FoldKey = "UiLayerTests.Fold";
        const string SizeKey = "UiLayerTests.Size";

        [SetUp]
        public void SetUp() => Forget();

        [TearDown]
        public void TearDown() => Forget();

        static void Forget()
        {
            UiFolds.Forget(FoldKey);
            UiSizes.Forget(SizeKey);
        }

        static IEnumerable<string> ToolIds() => MeshLabModuleRegistry.ToolTypes()
            .Where(type => type.Assembly == typeof(UvToolHub).Assembly)
            .Select(type => MeshLabModuleRegistry.Metadata(type)?.Id)
            .Where(id => !string.IsNullOrEmpty(id));

        [Test]
        public void EveryTabHasItsOwnColour()
        {
            var ids = ToolIds().ToList();
            Assert.That(ids.Count, Is.GreaterThanOrEqualTo(13), "The package's tabs are found (13 since UV1 Hierarchy went)");
            foreach (string id in ids)
                Assert.IsTrue(UiTheme.HasTabAccent(id), $"The tab '{id}' has no colour in UiTheme.TabAccent");
            var colours = ids.Select(UiTheme.TabAccent).Distinct().ToList();
            Assert.AreEqual(ids.Count, colours.Count, "Two tabs share a colour");
            Assert.IsFalse(UiTheme.HasTabAccent("no_such_tab"));
        }

        [Test]
        public void OnlyNamedRolesAreTinted()
        {
            Assert.IsNull(UiTheme.Tint(UiRole.Neutral));
            var tints = new List<Color>();
            foreach (UiRole role in Enum.GetValues(typeof(UiRole)))
            {
                if (role == UiRole.Neutral) continue;
                Color? tint = UiTheme.Tint(role);
                Assert.IsTrue(tint.HasValue, role + " has a colour");
                tints.Add(tint.Value);
            }
            Assert.AreEqual(tints.Count, tints.Distinct().Count(), "Two roles share a colour");
        }

        [Test]
        public void EveryStateHasItsOwnIcon()
        {
            var glyphs = new List<string>();
            foreach (UiState state in Enum.GetValues(typeof(UiState)))
            {
                string glyph = UiTheme.Glyph(state);
                Assert.IsFalse(string.IsNullOrEmpty(glyph), state + " has an icon");
                glyphs.Add(glyph);
            }
            Assert.AreEqual(glyphs.Count, glyphs.Distinct().Count(), "Two states share an icon");
            Assert.AreNotEqual(UiTheme.StateColor(UiState.Ok), UiTheme.StateColor(UiState.Warning));
            Assert.AreNotEqual(UiTheme.StateColor(UiState.Warning), UiTheme.StateColor(UiState.Error));
            Assert.AreEqual(UiTheme.StateColor(UiState.NotRun), UiTheme.StateColor(UiState.Stale), "What is not a verdict stays grey");
            foreach (var state in new[] { UiState.Ok, UiState.Warning, UiState.Error, UiState.NotRun })
                Assert.Greater(UiTheme.StateColorOnPicked(state).grayscale, .75f, state + " is read on the blue of a picked row");
            Assert.AreNotEqual(UiTheme.StateColorOnPicked(UiState.Warning), UiTheme.StateColorOnPicked(UiState.Error), "and is still told from another");
        }

        [Test]
        public void TheWorstStateWins()
        {
            Assert.AreEqual(UiState.Error, UiStatus.Worst(UiState.Warning, UiState.Error));
            Assert.AreEqual(UiState.Warning, UiStatus.Worst(UiState.Warning, UiState.Ok));
            Assert.AreEqual(UiState.Stale, UiStatus.Worst(UiState.Ok, UiState.Stale));
            Assert.AreEqual(UiState.Ok, UiStatus.Worst(UiState.NotRun, UiState.Ok));
            Assert.AreEqual(UiState.Ok, UiStatus.Worst(UiState.Ok, UiState.Skipped));
        }

        [Test]
        public void OnlyWhatNeedsActionGetsAWarningBox()
        {
            Assert.AreEqual(MessageType.Error, UiStatus.Box(UiState.Error));
            Assert.AreEqual(MessageType.Warning, UiStatus.Box(UiState.Warning));
            Assert.AreEqual(MessageType.Warning, UiStatus.Box(UiState.Stale));
            Assert.AreEqual(MessageType.Info, UiStatus.Box(UiState.Ok));
        }

        [Test]
        public void AClosedFoldSaysWhatIsInside()
        {
            Assert.AreEqual("What blocks the view: doors open, glass", UiSection.HeaderText("What blocks the view", "doors open, glass", false));
            Assert.AreEqual("What blocks the view", UiSection.HeaderText("What blocks the view", "doors open, glass", true));
            Assert.AreEqual("Places", UiSection.HeaderText("Places", null, false));
            Assert.AreEqual("Fine-tuning", UiSection.TuningText(true));
            Assert.AreEqual("Fine-tuning (changed)", UiSection.TuningText(false));
            Assert.AreEqual("Player (changed)", UiSection.BoxText("Player", false, false));
            Assert.AreEqual("Player", UiSection.BoxText("Player", false, true), "Open, Defaults beside the title says it");
            Assert.AreEqual("Player", UiSection.BoxText("Player", true, false));
        }

        [Test]
        public void ABoxKeepsItsFoldByItsPlaceAndTheFixedPartOfItsTitle()
        {
            string areas = UiSection.BoxKey(@"C:\Repo\Editor\Tools\LightProbesAreas.cs", "DrawAreas", "Areas: 3");
            Assert.AreEqual("Box.LightProbesAreas.DrawAreas.Areas", areas);
            Assert.AreEqual(areas, UiSection.BoxKey("/repo/Editor/Tools/LightProbesAreas.cs", "DrawAreas", "Areas: 12"));
            Assert.AreEqual("Box.LodGenerationTool.DrawRatios.Generate LOD+",
                UiSection.BoxKey("/repo/Editor/Tools/LodGenerationTool.cs", "DrawRatios", "Generate LOD2+"));
            Assert.AreEqual("Box.X.M.Wall", UiSection.BoxKey("X.cs", "M", "Wall \u25B8 Brick"));
            Assert.AreNotEqual(UiSection.BoxKey("A.cs", "M", "Result"), UiSection.BoxKey("B.cs", "M", "Result"));
            Assert.AreNotEqual(UiSection.BoxKey("A.cs", "M", "Source"), UiSection.BoxKey("A.cs", "M", "Result"));
        }

        [Test]
        public void AStageHeaderSaysWhatItHoldsAndWhetherItIsOutOfDate()
        {
            Assert.AreEqual("2  Simplify", UiStageRow.HeaderText(new UiStage { Number = 2, Title = "Simplify", State = UiState.NotRun }));
            Assert.AreEqual("2  Simplify: 2,340 tris", UiStageRow.HeaderText(new UiStage { Number = 2, Title = "Simplify", Summary = "2,340 tris", State = UiState.Ok }));
            Assert.AreEqual("2  Simplify: 2,340 tris" + UiStageRow.StaleWords,
                UiStageRow.HeaderText(new UiStage { Number = 2, Title = "Simplify", Summary = "2,340 tris", State = UiState.Stale }));
            Assert.AreEqual("2  Simplify: 2,340 tris (earlier stage changed)",
                UiStageRow.HeaderText(new UiStage { Number = 2, Title = "Simplify", Summary = "2,340 tris", State = UiState.Stale, StaleWords = "earlier stage changed" }),
                "Out of date for a reason other than its own settings");
            Assert.AreEqual("Output", UiStageRow.HeaderText(new UiStage { Title = "Output" }), "No number: a stage outside the count");
        }

        [Test]
        public void ABlockedButtonSaysWhy()
        {
            Assert.AreEqual("Calculates the probes.", UiActions.Tooltip("Calculates the probes.", null));
            Assert.AreEqual("Calculates the probes.", UiActions.Tooltip("Calculates the probes.", ""));
            Assert.AreEqual("Tick a room first.\n\nCalculates the probes.", UiActions.Tooltip("Calculates the probes.", "Tick a room first."),
                "Why it is off comes first, what it is for stays");
            Assert.AreEqual("Tick a room first.", UiActions.Tooltip(null, "Tick a room first."));
        }

        [Test]
        public void WordsAreSplitAtCommasAndTrimmed()
        {
            CollectionAssert.AreEqual(new[] { "door", "gate" }, UiFields.ParseWords(" door ,gate,, "));
            CollectionAssert.IsEmpty(UiFields.ParseWords(""));
            CollectionAssert.IsEmpty(UiFields.ParseWords(null));
            Assert.AreEqual("door, gate", UiFields.JoinWords(new List<string> { "door", "gate" }));
            Assert.AreEqual("", UiFields.JoinWords(null));
            CollectionAssert.AreEqual(new[] { "door", "gate" }, UiFields.ParseWords(UiFields.JoinWords(new List<string> { "door", "gate" })));
        }

        [Test]
        public void ALayerMaskSurvivesThePopupOfNamedLayers()
        {
            // Named layers 0, 4 and 9: the popup shows them as its bits 0, 1 and 2.
            int[] layers = { 0, 4, 9 };
            int mask = (1 << 4) | (1 << 9);
            Assert.AreEqual(0b110, UiFields.CompactMask(mask, layers));
            Assert.AreEqual(mask, UiFields.ExpandMask(0b110, layers));
            Assert.AreEqual(0, UiFields.ExpandMask(0, layers));
            Assert.AreEqual(~0, UiFields.ExpandMask(-1, layers), "Everything is every layer, the unnamed too");
            Assert.AreEqual(0b001, UiFields.CompactMask(1 | (1 << 7), layers), "A layer without a name is not in the popup");
        }

        [Test]
        public void DrawingTheLayerFieldDoesNotChangeTheMask()
        {
            int[] layers = { 0, 4, 9 };
            int withUnnamed = 1 | (1 << 7);
            Assert.AreEqual(withUnnamed, UiFields.EditedMask(withUnnamed, UiFields.CompactMask(withUnnamed, layers), layers),
                "An untouched popup leaves a layer without a name in the mask");
            Assert.AreEqual(~0, UiFields.EditedMask(~0, UiFields.CompactMask(~0, layers), layers),
                "An untouched popup leaves Everything as it is");

            Assert.AreEqual((1 << 4) | (1 << 7), UiFields.EditedMask(withUnnamed, 0b010, layers),
                "A change sets the named layers and keeps the unnamed ones");
            Assert.AreEqual(0, UiFields.EditedMask(withUnnamed, 0, layers), "Nothing is no layer at all");
            Assert.AreEqual(~0, UiFields.EditedMask(withUnnamed, -1, layers), "Everything is every layer");
        }

        [Test]
        public void AFoldIsKeptBetweenSessions()
        {
            string prefs = UiFolds.PrefsKey(FoldKey);
            Assert.IsFalse(EditorPrefs.HasKey(prefs));
            Assert.IsTrue(UiFolds.Get(FoldKey, true), "Unknown: the default");
            Assert.IsFalse(EditorPrefs.HasKey(prefs), "Reading writes nothing");

            UiFolds.Set(FoldKey, false);
            Assert.IsFalse(UiFolds.Get(FoldKey, true));
            Assert.IsTrue(EditorPrefs.HasKey(prefs));
            Assert.IsFalse(EditorPrefs.GetBool(prefs, true));

            UiFolds.Forget(FoldKey);
            Assert.IsFalse(EditorPrefs.HasKey(prefs));
            Assert.IsTrue(UiFolds.Get(FoldKey, true));
        }

        [Test]
        public void ARowOfFieldsFitsTheSettingsColumn()
        {
            float room = UiTheme.SettingsWidth - UiTheme.SettingsChrome;
            Assert.That(UiTheme.LabelWidth + UiTheme.FieldWidth, Is.LessThanOrEqualTo(room), "A label and a slider, inside a section's box beside the scrollbar");
            Assert.That(UiTheme.RowLabelWidth + 3 * (UiTheme.SmallLabelWidth + UiTheme.SmallNumberWidth), Is.LessThanOrEqualTo(room),
                "A row of three short numbers");
            Assert.That(2 * UiTheme.SettingsWidth, Is.LessThanOrEqualTo(UiTheme.StackBelowWidth), "Side by side, the result gets at least the settings' width");
            Assert.That(UiTheme.PrimaryHeight, Is.GreaterThan(UiTheme.ActionHeight));
            Assert.That(UiTheme.ActionHeight, Is.GreaterThan(UiTheme.RowButtonHeight));
            Assert.That(UiTheme.RangeSliderWidth + 2 * UiTheme.SmallNumberWidth, Is.LessThanOrEqualTo(UiTheme.FieldWidth),
                "A from–to slider with its numbers is no wider than a field");
        }

        [Test]
        public void ANarrowWindowStacksTheColumns()
        {
            Assert.IsTrue(UiColumns.Stacked(UiTheme.StackBelowWidth - 1f));
            Assert.IsFalse(UiColumns.Stacked(UiTheme.StackBelowWidth));
            Assert.IsFalse(UiColumns.Stacked(1900f));
        }

        [Test]
        public void FieldsFlowIntoTheColumnsAPaneHolds()
        {
            Assert.AreEqual(1, UiFlow.Columns(UiTheme.ResultMinWidth, 5), "The narrowest result pane: one column");
            Assert.AreEqual(1, UiFlow.Columns(2f * UiTheme.SettingsWidth - 1f, 5));
            Assert.AreEqual(2, UiFlow.Columns(2f * UiTheme.SettingsWidth, 5), "Room for two columns of a label and a field");
            Assert.AreEqual(4, UiFlow.Columns(4f * UiTheme.SettingsWidth + 20f, 5));
            Assert.AreEqual(5, UiFlow.Columns(10000f, 5), "Never more columns than rows");
            Assert.AreEqual(1, UiFlow.Columns(0f, 5));
            Assert.AreEqual(1, UiFlow.Columns(10000f, 0));

            // Down a column before the next one starts; the first columns take the remainder; every row is drawn once.
            for (int rows = 1; rows <= 9; rows++)
                for (int columns = 1; columns <= rows; columns++)
                {
                    int sum = 0;
                    for (int column = 0; column < columns; column++)
                    {
                        int count = UiFlow.RowsIn(column, columns, rows);
                        if (column > 0) Assert.That(count, Is.LessThanOrEqualTo(UiFlow.RowsIn(column - 1, columns, rows)), "No column is longer than the one before it");
                        Assert.That(count, Is.GreaterThanOrEqualTo(1), $"{rows} rows in {columns} columns: no empty column");
                        sum += count;
                    }
                    Assert.AreEqual(rows, sum, $"{rows} rows in {columns} columns");
                }
            Assert.AreEqual(3, UiFlow.RowsIn(0, 2, 5));
            Assert.AreEqual(2, UiFlow.RowsIn(1, 2, 5));
            Assert.AreEqual(2, UiFlow.RowsIn(1, 4, 6), "Six rows in four columns: two, two, one, one");
            Assert.AreEqual(1, UiFlow.RowsIn(2, 4, 6));

            // A column of the flow is wider than the default settings column: its wide fields take the room.
            float pane = 2.5f * UiTheme.SettingsWidth;
            float each = pane / UiFlow.Columns(pane, 5);
            Assert.That(UiFields.FieldWidthIn(each), Is.GreaterThan(UiTheme.FieldWidth));
        }

        [Test]
        public void TheResultPaneKnowsItsWidth()
        {
            Assert.AreEqual(0f, UiColumns.ResultWidth, "Outside a result pane");
            Assert.AreEqual(1300f - UiTheme.SettingsWidth - UiTheme.SplitWidth, UiColumns.ResultWidthFor(1300f, UiTheme.SettingsWidth));
            Assert.AreEqual(UiTheme.StackBelowWidth - 1f, UiColumns.ResultWidthFor(UiTheme.StackBelowWidth - 1f, UiTheme.SettingsWidth),
                "Stacked: the result has the window's width");
            Assert.That(UiColumns.ResultWidthFor(800f, UiColumns.SettingsWidthFor(UiTheme.SettingsWidth, 800f)), Is.GreaterThanOrEqualTo(UiTheme.ResultMinWidth));

            Assert.IsFalse(UiFlow.Joined(UiTheme.ResultMinWidth, UiTheme.ToolbarJoinWidth), "The narrowest pane keeps two toolbars on two lines");
            Assert.IsTrue(UiFlow.Joined(UiTheme.ToolbarJoinWidth, UiTheme.ToolbarJoinWidth));
        }

        [Test]
        public void TheStepsStandBesideAStepOnlyWhereItKeepsItsTwoColumns()
        {
            Assert.IsFalse(UiSteps.Beside(UiTheme.StepsBesideWidth - 1f), "Narrower: the steps are a row of tabs over the step");
            Assert.IsTrue(UiSteps.Beside(UiTheme.StepsBesideWidth));
            Assert.AreEqual(800f, UiSteps.ContentWidthFor(800f, UiTheme.StepsWidth), "Under a row of tabs the step has the window's width");
            Assert.IsFalse(UiColumns.Stacked(UiSteps.ContentWidthFor(800f, UiTheme.StepsWidth)), "The narrowest window still has a step's two columns");

            // From the width the list appears at, the step beside it is never stacked, wherever the divider is dragged.
            foreach (float window in new[] { UiTheme.StepsBesideWidth, 1300f, 1900f })
                foreach (float wanted in new[] { 0f, UiTheme.StepsWidth, 5000f })
                {
                    float list = UiSteps.ListWidthFor(wanted, window);
                    Assert.That(list, Is.GreaterThanOrEqualTo(UiTheme.StepsMinWidth), "A step's name stays readable");
                    float step = UiSteps.ContentWidthFor(window, list);
                    Assert.IsFalse(UiColumns.Stacked(step), $"A {window} px window, the list asked to be {wanted} px");
                    Assert.That(UiColumns.ResultWidthFor(step, UiColumns.SettingsWidthFor(UiTheme.SettingsWidth, step)), Is.GreaterThanOrEqualTo(UiTheme.ResultMinWidth),
                        "The step's result pane keeps its least width beside the list");
                }
            Assert.AreEqual(UiTheme.StepsWidth, UiSteps.ListWidthFor(UiTheme.StepsWidth, 1900f), "The default width is kept where it fits");
            Assert.AreEqual(1900f - UiTheme.StepsWidth - UiTheme.SplitWidth, UiSteps.ContentWidthFor(1900f, UiTheme.StepsWidth));
        }

        [Test]
        public void TwoPanesOneAboveTheOtherBothKeepAHeight()
        {
            Assert.AreEqual(220f, UiSplit.AboveHeightFor(220f, 0f), "Not measured yet: as asked");
            Assert.AreEqual(UiTheme.PaneMinHeight, UiSplit.AboveHeightFor(5f, 0f));
            Assert.AreEqual(220f, UiSplit.AboveHeightFor(220f, 800f));
            Assert.AreEqual(800f - UiTheme.SplitWidth - UiTheme.PaneMinHeight, UiSplit.AboveHeightFor(5000f, 800f), "The lower pane keeps its least height");
            Assert.AreEqual(UiTheme.PaneMinHeight, UiSplit.AboveHeightFor(5000f, 100f), "Too little for both: the upper keeps its least");
            Assert.IsFalse(UiColumns.ResultStacked, "Outside a result pane");
            Assert.That(UiTheme.StackedListHeight, Is.GreaterThan(4f * UiTheme.RowHeight), "A list under the settings still shows a few rows");
        }

        [Test]
        public void AStepsWorkIsDrawnOnItsButtonInItsStatesColour()
        {
            var button = new Rect(10f, 20f, 202f, 42f);
            Assert.AreEqual(100f, UiSteps.ProgressDone(button, .5f).width, 1e-3f, "Half of the button inside its frame");
            Assert.AreEqual(200f, UiSteps.ProgressDone(button, -1f).width, 1e-3f, "All of it while the fraction is not known");
            Assert.AreEqual(200f, UiSteps.ProgressDone(button, 3f).width, 1e-3f);
            Assert.AreEqual(0f, UiSteps.ProgressDone(button, 0f).width, 1e-3f);

            var row = new Rect(0f, 0f, 600f, 20f);
            Assert.AreEqual(new Rect(200f, 0f, 100f, 20f), UiSteps.TabRect(row, 2, 6), "In a narrow window the steps are equal tabs of a row");

            Assert.AreEqual(UiTheme.StateColor(UiState.Warning), UiTheme.StepProgress(UiState.Warning), "A step with places to look at runs in its warning colour");
            Assert.AreEqual(UiTheme.StepProgress(null), UiTheme.StepProgress(UiState.Running), "Running alone is the primary colour");
            Assert.AreNotEqual(UiTheme.StateColor(UiState.Running), UiTheme.StepProgress(UiState.Running));
        }

        [Test]
        public void EveryWorkInFlightHasItsRowInTheStrip()
        {
            Assert.AreEqual(1, UvToolHub.OwnWorkStripRows(0, false), "The strip's row is always kept");
            Assert.AreEqual(1, UvToolHub.OwnWorkStripRows(0, true));
            Assert.AreEqual(1, UvToolHub.OwnWorkStripRows(1, false), "A tab's own run alone stands in the strip's place");
            Assert.AreEqual(2, UvToolHub.OwnWorkStripRows(1, true), "Beside a job it has a row of its own");
            Assert.AreEqual(3, UvToolHub.OwnWorkStripRows(2, true));
        }

        [Test]
        public void AStepSaysItsNameAndWhatItHoldsNow()
        {
            var step = new UiStep { Title = "2  Rooms", Summary = "3 ticked", Tooltip = "Probes inside the buildings" };
            StringAssert.StartsWith("<b>2  Rooms</b>", UiSteps.StepText(step));
            StringAssert.Contains("3 ticked", UiSteps.StepText(step));
            Assert.AreEqual("Probes inside the buildings: 3 ticked", UiSteps.TabTooltip(step), "In the row of tabs the summary moves to the tooltip");

            var view = new UiStep { Title = "Groups", Tooltip = "Every group of the scene" };
            Assert.AreEqual("<b>Groups</b>", UiSteps.StepText(view), "No summary: no empty second line");
            Assert.AreEqual("Every group of the scene", UiSteps.TabTooltip(view));
            Assert.IsNull(view.State, "A step is a view with no state until the tab gives it one");
        }

        [Test]
        public void TheDividerIsSeenBeforeThePointerFindsIt()
        {
            Assert.That(UiTheme.SplitBar, Is.Not.EqualTo(UiTheme.Separator), "A divider is no thin line of a panel: it has its own bar");
            Assert.That(UiTheme.SplitHover, Is.Not.EqualTo(UiTheme.SplitBar), "It answers the pointer");
            Assert.That(UiTheme.SplitDragged, Is.Not.EqualTo(UiTheme.SplitHover), "And the drag");
            Assert.That(UiTheme.SplitGrip, Is.Not.EqualTo(UiTheme.SplitBar), "The grip stands out on the bar");

            foreach (bool vertical in new[] { true, false })
            {
                Rect strip = vertical ? new Rect(370f, 40f, UiTheme.SplitWidth, 800f) : new Rect(10f, 300f, 600f, UiTheme.SplitWidth);
                Vector2 sum = Vector2.zero;
                for (int i = 0; i < UiTheme.SplitGripDots; i++)
                {
                    Rect dot = UiSplit.GripDot(strip, vertical, i);
                    Assert.That(dot.xMin >= strip.xMin && dot.xMax <= strip.xMax && dot.yMin >= strip.yMin && dot.yMax <= strip.yMax,
                        $"Dot {i} lies on the bar (vertical: {vertical})");
                    if (i > 0)
                    {
                        Rect before = UiSplit.GripDot(strip, vertical, i - 1);
                        Assert.That(vertical ? dot.yMin - before.yMax : dot.xMin - before.xMax, Is.EqualTo(UiTheme.SplitGripDot), "A dot apart");
                    }
                    sum += dot.center;
                }
                Vector2 middle = sum / UiTheme.SplitGripDots;
                Assert.That(Vector2.Distance(middle, strip.center), Is.LessThanOrEqualTo(1f), "The grip is in the middle of the bar");
            }
        }

        [Test]
        public void TheDividerKeepsBothPanesUsable()
        {
            const float wide = 1900f;
            Assert.AreEqual(UiTheme.SettingsWidth, UiColumns.SettingsWidthFor(UiTheme.SettingsWidth, wide), "The default width is left as it is");
            Assert.AreEqual(600f, UiColumns.SettingsWidthFor(600f, wide), "A wider column, as dragged");
            Assert.AreEqual(UiTheme.SettingsMinWidth, UiColumns.SettingsWidthFor(40f, wide), "Dragged to the left edge: a label and a field still fit");
            Assert.AreEqual(wide - UiTheme.SplitWidth - UiTheme.ResultMinWidth, UiColumns.SettingsWidthFor(5000f, wide),
                "Dragged to the right edge: the result keeps its minimum");

            // The narrowest window the hub allows: the default column still fits beside the result.
            Assert.That(UiColumns.SettingsWidthFor(UiTheme.SettingsWidth, 800f), Is.EqualTo(UiTheme.SettingsWidth));
            // A column dragged wide in a large window, then the window made small.
            Assert.That(UiColumns.SettingsWidthFor(900f, 800f), Is.EqualTo(800f - UiTheme.SplitWidth - UiTheme.ResultMinWidth));
            // No room for both minimums: the settings keep theirs.
            Assert.AreEqual(UiTheme.SettingsMinWidth, UiColumns.SettingsWidthFor(300f, 500f));
            // The fields keep their widths and the column has no horizontal scrollbar: the widest row fits the narrowest column.
            Assert.That(UiTheme.SettingsMinWidth, Is.GreaterThanOrEqualTo(UiTheme.LabelWidth + UiTheme.FieldWidth + UiTheme.SettingsChrome));
            Assert.That(UiTheme.SettingsMinWidth, Is.LessThanOrEqualTo(UiTheme.SettingsWidth));
            Assert.That(UiTheme.SettingsMinWidth + UiTheme.SplitWidth + UiTheme.ResultMinWidth, Is.LessThanOrEqualTo(800f),
                "Both minimums fit the narrowest window the hub allows");
        }

        [Test]
        public void ACheckLabelKeepsItsWordsAndItsBoxInTheColumn()
        {
            Assert.AreEqual(UiTheme.LabelWidth, UiFields.CheckLabelWidthIn(0f, 40f), "A short label keeps the label column");
            Assert.AreEqual(260f, UiFields.CheckLabelWidthIn(0f, 260f), "Outside a column a long label takes its words' width");
            Assert.AreEqual(260f, UiFields.CheckLabelWidthIn(UiTheme.SettingsWidth + 200f, 260f), "A column with room: the words on one line");
            // A narrow sidebar: the label gives way so the box stays inside, the words wrapping.
            for (float sidebar = 220f; sidebar < 600f; sidebar += 10f)
            {
                float width = UiFields.CheckLabelWidthIn(sidebar, 400f);
                Assert.That(width, Is.GreaterThanOrEqualTo(UiTheme.LabelWidth), $"sidebar {sidebar}: never under the label column");
                if (sidebar >= UiTheme.LabelWidth + UiTheme.CheckWidth + UiTheme.SettingsChrome)
                    Assert.That(width + UiTheme.CheckWidth + UiTheme.SettingsChrome, Is.LessThanOrEqualTo(sidebar + 0.01f), $"sidebar {sidebar}: the box inside");
            }
        }

        [Test]
        public void AWideFieldFollowsItsColumnUpToALimit()
        {
            Assert.AreEqual(UiTheme.FieldWidth, UiFields.FieldWidthIn(0f), "Outside a settings column: the theme's width");
            Assert.AreEqual(UiTheme.FieldWidth, UiFields.FieldWidthIn(UiTheme.SettingsWidth), "The default column");
            Assert.AreEqual(UiTheme.FieldWidth, UiFields.FieldWidthIn(UiTheme.SettingsMinWidth), "The narrowest column: fields do not shrink");
            Assert.AreEqual(UiTheme.FieldWidth + 100f, UiFields.FieldWidthIn(UiTheme.SettingsWidth + 100f), "A column dragged wider gives its fields the room");
            Assert.AreEqual(UiTheme.FieldMaxWidth, UiFields.FieldWidthIn(5000f), "but a field is never stretched across the window");
            // A sidebar narrower than a label and a field: the field takes what the label leaves, then stops giving way.
            for (float sidebar = UiTheme.LabelWidth + UiTheme.FieldMinWidth + UiTheme.SettingsChrome; sidebar < UiTheme.SettingsMinWidth; sidebar += 10f)
                Assert.AreEqual(sidebar, UiTheme.LabelWidth + UiFields.FieldWidthIn(sidebar) + UiTheme.SettingsChrome, 0.01f, $"sidebar {sidebar}");
            Assert.AreEqual(UiTheme.FieldMinWidth, UiFields.FieldWidthIn(220f), "The narrowest sidebar");
            Assert.AreEqual(300f, UiTheme.RowLabelWidth + UiFields.FieldWidthIn(300f, UiTheme.RowLabelWidth) + UiTheme.SettingsChrome, 0.01f,
                "A narrower label leaves its field the room");
            Assert.AreEqual(UiTheme.FieldWidth, UiFields.FieldWidthIn(UiTheme.SettingsMinWidth - 1f, 0f), "No jump there either");
            Assert.That(UiFields.FieldWidthIn(UiTheme.SettingsMinWidth - 1f), Is.LessThanOrEqualTo(UiTheme.FieldWidth), "No jump at the column's minimum");
            // At every width the window can leave the column, a label and a field fit it with their surround.
            for (float window = 800f; window <= 3840f; window += 40f)
                foreach (float wanted in new[] { 0f, UiTheme.SettingsWidth, 520f, 5000f })
                {
                    float column = UiColumns.SettingsWidthFor(wanted, window);
                    Assert.That(UiTheme.LabelWidth + UiFields.FieldWidthIn(column) + UiTheme.SettingsChrome, Is.LessThanOrEqualTo(column),
                        $"window {window}, column {column}");
                    Assert.That(window - column - UiTheme.SplitWidth, Is.GreaterThanOrEqualTo(UiTheme.ResultMinWidth), $"window {window}: the result keeps its minimum");
                }

            float outer = UiFields.BeginColumn(520f);
            try { Assert.AreEqual(UiFields.FieldWidthIn(520f), UiFields.FieldWidth); }
            finally { UiFields.EndColumn(outer); }
            Assert.AreEqual(UiTheme.FieldWidth, UiFields.FieldWidth, "Left as it was after the column");
        }

        [Test]
        public void AWidthKeptInAWideWindowComesBackWhenTheWindowGrowsAgain()
        {
            // The window only limits the kept width while it is narrow; nothing is written back.
            UiSizes.Set(SizeKey, 700f, keep: false);
            Assert.AreEqual(800f - UiTheme.SplitWidth - UiTheme.ResultMinWidth, UiColumns.SettingsWidthFor(UiSizes.Get(SizeKey, UiTheme.SettingsWidth), 800f));
            Assert.AreEqual(700f, UiSizes.Get(SizeKey, UiTheme.SettingsWidth));
            Assert.AreEqual(700f, UiColumns.SettingsWidthFor(UiSizes.Get(SizeKey, UiTheme.SettingsWidth), 1900f));
        }

        [Test]
        public void APaneSizeIsKeptOnlyWhenTheDragEnds()
        {
            string prefs = UiSizes.PrefsKey(SizeKey);
            Assert.AreEqual(370f, UiSizes.Get(SizeKey, 370f), "Unknown: the default");
            Assert.IsFalse(EditorPrefs.HasKey(prefs), "Reading writes nothing");

            UiSizes.Set(SizeKey, 410f, keep: false);
            Assert.AreEqual(410f, UiSizes.Get(SizeKey, 370f), "While dragged the size is live");
            Assert.IsFalse(EditorPrefs.HasKey(prefs), "and not yet written");

            UiSizes.Set(SizeKey, 455f, keep: true);
            Assert.AreEqual(455f, EditorPrefs.GetFloat(prefs, 0f), "Released: kept for the next session");

            UiSizes.Forget(SizeKey);
            Assert.IsFalse(EditorPrefs.HasKey(prefs));
            Assert.AreEqual(370f, UiSizes.Get(SizeKey, 370f));
        }

        [Test]
        public void ARangeStaysWholeOrderedAndInsideItsBound()
        {
            float low = 12.4f, high = 55.6f;
            UiFields.OrderRange(ref low, ref high, 0f, 100f);
            Assert.AreEqual(12f, low);
            Assert.AreEqual(56f, high);

            low = 80f;
            high = 30f;
            UiFields.OrderRange(ref low, ref high, 0f, 100f);
            Assert.AreEqual(30f, high, "To is what was typed");
            Assert.AreEqual(30f, low, "From never passes to");

            low = -5f;
            high = 250f;
            UiFields.OrderRange(ref low, ref high, 0f, 100f);
            Assert.AreEqual(0f, low);
            Assert.AreEqual(100f, high);
        }

        [Test]
        public void AListDrawsOnlyTheRowsInView()
        {
            // A view of ten rows, scrolled to row 100 of 5000.
            UiList.InView(100 * UiTheme.RowHeight, 10 * UiTheme.RowHeight, 5000, out int first, out int last);
            Assert.AreEqual(100, first);
            Assert.That(last - first, Is.InRange(10, 13), "The rows in view and a couple past its edge");

            UiList.InView(0f, 10 * UiTheme.RowHeight, 3, out first, out last);
            Assert.AreEqual(0, first);
            Assert.AreEqual(3, last, "A short list is drawn whole");

            // The list shrank under a scroll offset kept from before: nothing is drawn past its end.
            UiList.InView(4000 * UiTheme.RowHeight, 10 * UiTheme.RowHeight, 20, out first, out last);
            Assert.AreEqual(20, first);
            Assert.AreEqual(20, last);

            UiList.InView(0f, 0f, 0, out first, out last);
            Assert.AreEqual(0, first);
            Assert.AreEqual(0, last);
        }

        [Test]
        public void AClickOnAColumnTitleOrdersTheListThenTurnsItThenGivesItsOwnOrderBack()
        {
            var sort = default(UiSort);
            Assert.IsFalse(sort.Active, "A list starts in its own order");
            Assert.AreEqual(UiSort.Unsorted, sort.Mark("Seen"), "A title that orders says so before a click");

            sort = sort.Clicked("Seen");
            Assert.IsTrue(sort.By("Seen"));
            Assert.AreEqual(UiSort.Ascending, sort.Mark("Seen"));
            Assert.AreEqual(UiSort.Unsorted, sort.Mark("Tris"), "Only the column the list is ordered by is marked");
            Assert.Less(sort.Order(1.CompareTo(2)), 0, "Ascending: the smaller first");

            sort = sort.Clicked("Seen");
            Assert.AreEqual(UiSort.Descending, sort.Mark("Seen"));
            Assert.Greater(sort.Order(1.CompareTo(2)), 0, "Descending: the larger first");

            sort = sort.Clicked("Seen");
            Assert.IsFalse(sort.Active, "The third click gives the list's own order back");

            sort = new UiSort { by = "Seen", descending = true }.Clicked("Tris");
            Assert.IsTrue(sort.By("Tris"));
            Assert.AreEqual(UiSort.Ascending, sort.Mark("Tris"), "Another column starts ascending");
        }

        [Test]
        public void ACheckRowSaysWhatItsLastRunFound()
        {
            var row = new UiCheck { Name = "Colliders", Level = UiState.Error, Status = "2 objects", Found = 2, Fixable = true };
            Assert.AreEqual(UiState.NotRun, UiCheckRow.State(row));
            Assert.AreEqual(UiCheckRow.NotCheckedWords, UiCheckRow.StatusText(row), "Not checked: no finding counts yet");

            row.Run = UiCheckRun.Checked;
            Assert.AreEqual(UiState.Error, UiCheckRow.State(row));
            Assert.AreEqual("2 objects", UiCheckRow.StatusText(row));

            row.Run = UiCheckRun.Stale;
            Assert.AreEqual(UiState.Stale, UiCheckRow.State(row));
            Assert.AreEqual("2 objects" + UiCheckRow.StaleWords, UiCheckRow.StatusText(row));

            row.Run = UiCheckRun.Checked;
            row.Found = 0;
            Assert.AreEqual(UiState.Ok, UiCheckRow.State(row));
            Assert.AreEqual(UiCheckRow.OkWords, UiCheckRow.StatusText(row), "Nothing found is OK, whatever the words of a finding");

            row.Found = 3;
            row.Status = null;
            Assert.AreEqual("3", UiCheckRow.StatusText(row), "No words: the count");
        }

        [Test]
        public void ACheckThatReadNothingIsNotOk()
        {
            var row = new UiCheck { Name = "Bone weights", NothingRead = "nothing read: skinned meshes" };
            Assert.AreEqual(UiCheckRow.NotCheckedWords, UiCheckRow.StatusText(row), "Not run yet");
            row.Run = UiCheckRun.Checked;
            Assert.AreEqual("nothing read: skinned meshes", UiCheckRow.StatusText(row));
            Assert.AreEqual(UiState.Skipped, UiCheckRow.State(row));
            Assert.AreEqual(UiCheckRow.NothingReadWords, UiCheckRow.Summary(row));

            var ok = new UiCheck { Run = UiCheckRun.Checked };
            Assert.AreEqual(UiCheckRow.OkWords, UiCheckRow.Summary(row, ok), "One row that read something is an answer");
        }

        [Test]
        public void ACheckRowsButtonSaysWhatItsFixDoes()
        {
            var row = new UiCheck { Found = 2, Fixable = true, Run = UiCheckRun.NotChecked };
            Assert.AreEqual("Check", UiCheckRow.ButtonLabel(row), "Nothing found yet: nothing to fix");
            row.Run = UiCheckRun.Checked;
            Assert.AreEqual("Fix", UiCheckRow.ButtonLabel(row));
            row.FixLabel = "Fix in FBX\u2026";
            Assert.AreEqual("Fix in FBX\u2026", UiCheckRow.ButtonLabel(row), "A fix that writes a file says so on the button");
            row.Fixable = false;
            Assert.AreEqual("Check", UiCheckRow.ButtonLabel(row), "No fix exists: the button checks again");
        }

        [Test]
        public void AnEditThatSavesAPrefabNeverPromisesUndo()
        {
            var instance = new EditTargetLink(EditLevel.Instance, null, null) { PrefabInstance = true };
            var prefab = new EditTargetLink(EditLevel.Prefab, null, "Assets/Props/Barrier.prefab");
            var open = new EditTargetLink(EditLevel.Prefab, null, "Assets/Props/Barrier.prefab") { OpenInPrefabMode = true };
            StringAssert.Contains("Undo", UiEditTarget.UndoWords(instance));
            StringAssert.Contains("Undo", UiEditTarget.UndoWords(open), "Prefab Mode edits its contents with Undo");
            StringAssert.Contains("Barrier.prefab", UiEditTarget.UndoWords(prefab));
            StringAssert.DoesNotContain("Undo", UiEditTarget.UndoWords(prefab));
            Assert.IsTrue(UiEditTarget.SavesPrefab(prefab));
            Assert.IsFalse(UiEditTarget.SavesPrefab(open));
            Assert.IsFalse(UiEditTarget.SavesPrefab(null));
        }

        [Test]
        public void AGroupOfCheckRowsCountsItsRowsByLevel()
        {
            var error = new UiCheck { Run = UiCheckRun.Checked, Found = 4, Level = UiState.Error };
            var observation = new UiCheck { Run = UiCheckRun.Checked, Found = 1, Level = UiState.Warning };
            var ok = new UiCheck { Run = UiCheckRun.Checked };
            var notChecked = new UiCheck { Found = 9, Level = UiState.Error };
            Assert.AreEqual(UiCheckRow.NotCheckedWords, UiCheckRow.Summary(notChecked));
            Assert.AreEqual(UiCheckRow.OkWords, UiCheckRow.Summary(ok, notChecked));
            Assert.AreEqual("1 error, 1 observation", UiCheckRow.Summary(error, observation, ok, notChecked));
            Assert.AreEqual("2 errors", UiCheckRow.Counted(2, 0));
            Assert.AreEqual("3 observations", UiCheckRow.Counted(0, 3));
        }

        [Test]
        public void AToolbarGoesOnInAFurtherRowWhereOneHasNoRoom()
        {
            var starts = new List<bool>();
            UiToolbarRows.Settle(new[] { 200f, 150f, 100f }, 500f, starts);
            CollectionAssert.AreEqual(new[] { false, false, false }, starts, "all of them fit");
            UiToolbarRows.Settle(new[] { 200f, 150f, 100f }, 400f, starts);
            CollectionAssert.AreEqual(new[] { false, false, true }, starts);
            UiToolbarRows.Settle(new[] { 200f, 150f, 100f }, 180f, starts);
            CollectionAssert.AreEqual(new[] { false, true, true }, starts, "never an empty row before the first part");
            UiToolbarRows.Settle(new[] { 200f, 0f, 150f }, 300f, starts);
            CollectionAssert.AreEqual(new[] { false, false, true }, starts, "a part that draws nothing takes no row");
            UiToolbarRows.Settle(new[] { 200f, 150f, 100f }, 0f, starts);
            CollectionAssert.AreEqual(new[] { false, false, false }, starts, "a place of unknown width keeps one row");
        }

        [Test]
        public void AToolbarWhoseLastRowIsGoneIsDrawnAgain()
        {
            Assert.IsTrue(UiToolbarRows.TakesOtherRows(new[] { false, false }, new[] { false, false, true }), "its only part is no longer drawn");
            Assert.IsTrue(UiToolbarRows.TakesOtherRows(new[] { false, true }, new[] { false, false }));
            Assert.IsFalse(UiToolbarRows.TakesOtherRows(new[] { false, false }, new[] { false, false, false }), "the part gone stood in the same row");
            Assert.IsFalse(UiToolbarRows.TakesOtherRows(new[] { false, true }, new[] { false, true }));
        }

        [Test]
        public void ASliderTooNarrowForItsBarIsANumber()
        {
            Assert.IsTrue(UiFields.SliderHasBar(UiTheme.FieldWidth));
            Assert.IsFalse(UiFields.SliderHasBar(UiTheme.NumberWidth));
        }

        [TestCase(0, true)]
        [TestCase(2, true)]
        [TestCase(0, false)]
        public void AClickOnTheWordsOfATickTurnsItAsTheBoxDoes(int indent, bool enabled)
        {
            var window = ScriptableObject.CreateInstance<TexturePackingDropTestWindow>();
            bool value = false;
            int changes = 0;
            Rect row = default;
            Vector2 heard = default;
            window.HandleEvent = () =>
            {
                EditorGUI.indentLevel = indent;
                using (new EditorGUI.DisabledScope(!enabled))
                using (var change = new EditorGUI.ChangeCheckScope())
                {
                    value = UiFields.Check("Cast from Both Sides", "What it does.", value);
                    if (change.changed) changes++;
                }
                if (Event.current.type == EventType.MouseMove)
                {
                    row = GUILayoutUtility.GetLastRect();
                    heard = Event.current.mousePosition;
                }
                EditorGUI.indentLevel = 0;
            };
            try
            {
                window.wantsMouseMove = true;
                window.ShowUtility();
                void Send(EventType type, Vector2 at, int button = 0)
                {
                    window.SendEvent(new Event { type = type, mousePosition = at, button = button, clickCount = type == EventType.MouseMove ? 0 : 1 });
                    Assert.IsNull(window.Failure);
                }

                // Where the words are, and how far the window's own frame moves a position on its way to them.
                var sent = new Vector2(100f, 100f);
                Send(EventType.MouseMove, sent);
                Assert.Greater(row.width, 0f, "the row was drawn");
                var words = new Vector2(row.x + 20f, row.center.y) + sent - heard;
                Send(EventType.MouseDown, words);
                Send(EventType.MouseUp, words);
                Assert.AreEqual(enabled, value);
                Assert.AreEqual(enabled ? 1 : 0, changes, "the caller hears of the change once, as from the box itself");
                Send(EventType.MouseDown, words, 1);
                Send(EventType.MouseUp, words, 1);
                Assert.AreEqual(enabled, value, "the right button turns nothing, as on the box");
                Assert.AreEqual(enabled ? 1 : 0, changes);
            }
            finally { window.Close(); }
        }

        // The canvas above it moves with the middle button and takes no control of the mouse: its drag passes over the bar.
        [Test]
        public void AToolbarsBarIsDraggedOnlyFromAPressOfTheLeftButtonOnIt()
        {
            if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
                Assert.Ignore("IMGUI mouse input requires a graphics device; run without -nographics.");
            var window = ScriptableObject.CreateInstance<TexturePackingDropTestWindow>();
            float value = 1.5f;
            int left = 0, hot = 0;
            Rect bar = default;
            Vector2 heard = default;
            window.HandleEvent = () =>
            {
                GUILayout.Space(40f);
                UiToolbar.Bar(ref value, 0f, 2f, "Exposure", "Exposure", "What it does.", 100f, Color.grey);
                var e = Event.current;
                hot = GUIUtility.hotControl;
                if (e.type == EventType.MouseDrag) left++;
                if (e.type != EventType.MouseMove) return;
                bar = GUILayoutUtility.GetLastRect();
                heard = e.mousePosition;
            };
            try
            {
                window.wantsMouseMove = true;
                window.ShowUtility();
                Vector2 frame = Vector2.zero;
                void Send(EventType type, Vector2 at, int button = 0)
                {
                    window.SendEvent(new Event { type = type, mousePosition = at + frame, button = button, clickCount = type == EventType.MouseDown ? 1 : 0 });
                    Assert.IsNull(window.Failure);
                }

                // Where the bar is, and how far the window's own frame moves a position on its way to it.
                var sent = new Vector2(150f, 100f);
                Send(EventType.MouseMove, sent);
                Assert.Greater(bar.width, 0f, "the bar was drawn");
                frame = sent - heard;
                Vector2 quarter = new Vector2(bar.x + bar.width * .25f, bar.center.y);

                Send(EventType.MouseDrag, quarter, 2);
                Assert.AreEqual(1.5f, value, "a drag that began elsewhere");
                Assert.AreEqual(1, left, "it is left to what it began on");
                foreach (int button in new[] { 1, 2 })
                {
                    Send(EventType.MouseDown, quarter, button);
                    Send(EventType.MouseDrag, quarter, button);
                    Send(EventType.MouseUp, quarter, button);
                    Assert.AreEqual(1.5f, value, "another button");
                }

                Send(EventType.MouseDown, quarter);
                Assert.AreEqual(.5f, value, .02f, "a quarter of 2");
                Send(EventType.MouseDrag, new Vector2(bar.xMax + 30f, bar.yMax + 40f));
                Assert.AreEqual(2f, value, "past its right end and off its strip");
                Send(EventType.MouseDrag, new Vector2(bar.x - 30f, bar.y - 20f));
                Assert.AreEqual(0f, value, "past its left end");
                Send(EventType.MouseUp, new Vector2(bar.x - 30f, bar.y - 20f));
                Assert.AreEqual(0, hot, "let go wherever the pointer is");
                Send(EventType.MouseDrag, quarter);
                Assert.AreEqual(0f, value, "the drag is over");
            }
            finally
            {
                GUIUtility.hotControl = 0;
                window.Close();
            }
        }

        [Test]
        public void WhatAListIsOrderedByIsKeptWithATabsPreferences()
        {
            var kept = JsonUtility.FromJson<SortHolder>(JsonUtility.ToJson(new SortHolder { sort = new UiSort { by = "Tris", descending = true } }));
            Assert.IsTrue(kept.sort.By("Tris"));
            Assert.IsTrue(kept.sort.descending);
            Assert.IsFalse(JsonUtility.FromJson<SortHolder>("{}").sort.Active, "Preferences saved before the list could be ordered: its own order");
        }

        [System.Serializable]
        sealed class SortHolder
        {
            public UiSort sort;
        }
    }
}
