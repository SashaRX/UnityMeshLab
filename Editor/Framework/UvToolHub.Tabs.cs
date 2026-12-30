// UvToolHub.Tabs.cs — the two rows of tabs at the top of the window.
//
//   first row    the groups (HubTabGroups: Start, Model, Surface, Level, …); a press opens
//                the tab last used in the group. At its end: the version, Settings, the log level.
//   second row   the tabs of the group shown, in the order of the work.
//
// Which tab stands where is HubTabGroups' to say; the numbers of a row that scrolls are
// HubTabBar's. A tab whose work is in flight says so on its button, and on its group's
// button while another group is shown.
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace SashaRX.MeshLab
{
    public partial class UvToolHub
    {
        // The width kept at the first row's right end for what is no tab.
        const float SettingsButtonWidth = 60f, LogLabelWidth = 26f, LogPopupWidth = 64f, VersionWidth = 220f;
        // The version stands in the first row only where the groups leave it the room.
        const float VersionFromWidth = 1000f;

        static readonly GUIContent SettingsLabel = new GUIContent("Settings",
            "Open Project Settings > Mesh Lab: which tabs are shown, how files are saved, the values new work starts with, how a level is read, the recipes of Prepare.");
        static readonly GUIContent LogLabel = new GUIContent("Log",
            "How much Mesh Lab writes to the Console. Verbose is for a report to its author.");
        static readonly GUIContent GroupMenuLabel = new GUIContent("", "The tabs of this group: the window is too narrow to show every one in the row.");

        Vector2 toolTabsScroll;
        // The tab and the row width the tab row was last scrolled for: a change of either brings the active tab into view.
        int shownTab = -1;
        float shownTabsWidth = -1f;

        // The groups with a tab to show, worked out again when the tools or Show Debug UI change.
        List<HubTabGroups.Shown> tabGroups;
        readonly List<string> toolIds = new List<string>();
        List<IUvTool> groupedTools;
        int groupedCount;
        bool groupedDebug;
        // The tab last used in each group, by the group's id: what a press on the group opens.
        readonly Dictionary<string, string> lastInGroup = new Dictionary<string, string>();

        static float TabRowHeight => EditorGUIUtility.singleLineHeight + 2;

        /// <summary>The height of what stands over a tab's body: the rows of tabs, and the line on a model that is kept.</summary>
        float HubToolbarHeight => TabRowHeight * 2f + heldStripHeight;

        void DrawHubToolbar()
        {
            // Debug-only tabs (IUvToolDebugOnly) show with Show Debug UI on; when the
            // setting goes off while one is active, the hub falls back to the first tab.
            bool debug = DebugUi.Enabled;
            if (!debug && activeToolIndex >= 0 && activeToolIndex < tools.Count && tools[activeToolIndex] is IUvToolDebugOnly)
                SwitchTool(tools.FindIndex(t => !(t is IUvToolDebugOnly)));
            var groups = TabGroups(debug);
            int shown = ShownGroup(groups);
            if (shown >= 0 && ActiveTool != null) lastInGroup[groups[shown].Group.Id] = ActiveTool.ToolId;

            float height = TabRowHeight;
            GUI.Box(new Rect(0, 0, position.width, height), GUIContent.none, EditorStyles.toolbar);
            float controls = SettingsButtonWidth + LogLabelWidth + LogPopupWidth + 4f;
            float version = position.width >= VersionFromWidth ? VersionWidth : 0f;
            if (DrawGroupRow(groups, shown, height))
            {
                // Another tab is open, and one that failed to open has left the list: the rows are read again.
                groups = TabGroups(debug);
                shown = ShownGroup(groups);
            }
            DrawWindowControls(new Rect(position.width - controls - version, 0, controls + version, height), version);

            GUI.Box(new Rect(0, height, position.width, height), GUIContent.none, EditorStyles.toolbar);
            float tabsWidth = Mathf.Max(0, position.width - GuideButtonWidth);
            if (shown >= 0) DrawTabRow(groups[shown].Tools, new Rect(0, height, tabsWidth, height));
            DrawGuideButton(new Rect(tabsWidth, height, GuideButtonWidth, height));
        }

        List<HubTabGroups.Shown> TabGroups(bool debug)
        {
            if (tabGroups != null && ReferenceEquals(groupedTools, tools) && groupedCount == tools.Count && groupedDebug == debug)
                return tabGroups;
            toolIds.Clear();
            foreach (var tool in tools) toolIds.Add(tool.ToolId);
            tabGroups = HubTabGroups.Arrange(toolIds, i => !debug && tools[i] is IUvToolDebugOnly);
            groupedTools = tools;
            groupedCount = tools.Count;
            groupedDebug = debug;
            return tabGroups;
        }

        // The group of the active tab; -1 with no tab.
        int ShownGroup(List<HubTabGroups.Shown> groups)
        {
            for (int i = 0; i < groups.Count; i++)
                if (System.Array.IndexOf(groups[i].Tools, activeToolIndex) >= 0) return i;
            return -1;
        }

        // True when a press opened another tab.
        bool DrawGroupRow(List<HubTabGroups.Shown> groups, int shown, float height)
        {
            float x = 0;
            for (int i = 0; i < groups.Count; i++)
            {
                float width = TabWidth(groups[i].Group.Title, GroupStyle);
                if (DrawGroup(groups[i], i == shown, new Rect(x, 0, width, height))) return true;
                x += width;
            }
            return false;
        }

        bool DrawGroup(HubTabGroups.Shown group, bool selected, Rect rect)
        {
            // Work behind a tab of another group is seen on that group; in the group shown its own tab says it.
            IUvTool working = selected ? null : WorkingTool(group);
            float fraction = working is IUvToolBackground background ? background.WorkProgress : 0f;
            string tooltip = working != null ? HubTabBar.ProgressTooltip(working.ToolName, fraction) : group.Group.Tooltip;
            Color accent = selected && ActiveTool != null ? UiTheme.TabAccent(ActiveTool.ToolId) : Color.white;
            var bg = GUI.backgroundColor;
            GUI.backgroundColor = bg * Color.Lerp(Color.white, accent, TabTint(selected));
            bool pressed = GUI.Button(rect, new GUIContent(group.Group.Title, tooltip), GroupStyle);
            int mark = UiLandmarks.Mark(group.Group.Title, tooltip, rect);
            if (!selected) UiLandmarks.Ends(mark);
            GUI.backgroundColor = bg;
            if (selected) EditorGUI.DrawRect(new Rect(rect.x + 1, rect.yMax - 2, rect.width - 2, 2), accent);
            if (working != null && Event.current.type == EventType.Repaint) DrawTabProgress(rect, fraction);
            if (pressed) UiLandmarks.Pressed(group.Group.Title);
            if (!pressed || selected) return false;
            lastInGroup.TryGetValue(group.Group.Id, out string lastUsed);
            OpenTab(HubTabGroups.Entry(group, toolIds, lastUsed));
            return true;
        }

        IUvTool WorkingTool(HubTabGroups.Shown group)
        {
            foreach (int index in group.Tools)
                if (tools[index] is IUvToolBackground background && background.Working) return tools[index];
            return null;
        }

        void DrawWindowControls(Rect rect, float version)
        {
            float x = rect.x;
            if (version > 0)
            {
                GUI.Label(new Rect(x, rect.y, version, rect.height), VersionText(), EditorStyles.miniLabel);
                x += version;
            }
            if (GUI.Button(new Rect(x, rect.y, SettingsButtonWidth, rect.height), SettingsLabel, EditorStyles.toolbarButton))
                MeshLabProjectSettingsPage.Open();
            UiLandmarks.Mark(SettingsLabel.text, SettingsLabel.tooltip, new Rect(x, rect.y, SettingsButtonWidth, rect.height));
            x += SettingsButtonWidth + 2f;
            GUI.Label(new Rect(x, rect.y, LogLabelWidth, rect.height), LogLabel, EditorStyles.miniLabel);
            x += LogLabelWidth;
            var level = (UvtLog.Level)EditorGUI.EnumPopup(new Rect(x, rect.y, LogPopupWidth, rect.height), UvtLog.Current, EditorStyles.toolbarPopup);
            UiLandmarks.Mark(LogLabel.text, LogLabel.tooltip, new Rect(x - LogLabelWidth, rect.y, LogLabelWidth + LogPopupWidth, rect.height));
            if (level != UvtLog.Current) UvtLog.Current = level;
        }

        // The tabs of a group, in a row that scrolls when the window is too narrow for every one: the wheel over it moves
        // it (either axis), the active tab is brought into view when it or the row's width changes, and a menu at the
        // row's end lists them all.
        void DrawTabRow(int[] tabs, Rect row)
        {
            float contentWidth = MeasureTabs(tabs, out float activeStart, out float activeWidth);
            bool overflows = HubTabBar.Overflows(contentWidth, row.width);
            float tabsWidth = overflows ? Mathf.Max(0, row.width - HubTabBar.MenuWidth) : row.width;
            if (shownTab != activeToolIndex || !Mathf.Approximately(shownTabsWidth, tabsWidth))
            {
                toolTabsScroll.x = HubTabBar.Reveal(toolTabsScroll.x, activeStart, activeWidth, contentWidth, tabsWidth);
                shownTab = activeToolIndex;
                shownTabsWidth = tabsWidth;
            }
            var view = new Rect(row.x, row.y, tabsWidth, row.height);
            var e = Event.current;
            if (overflows && e.type == EventType.ScrollWheel && view.Contains(e.mousePosition))
            {
                toolTabsScroll.x = HubTabBar.Wheel(toolTabsScroll.x, e.delta, contentWidth, tabsWidth);
                e.Use();
                Repaint();
            }
            toolTabsScroll.x = HubTabBar.Clamp(toolTabsScroll.x, contentWidth, tabsWidth);
            toolTabsScroll = GUI.BeginScrollView(view, toolTabsScroll,
                new Rect(0, 0, contentWidth, row.height), false, false, GUIStyle.none, GUIStyle.none);
            float x = 0;
            foreach (int index in tabs)
            {
                float width = TabWidth(tools[index].ToolName, EditorStyles.toolbarButton);
                // Opened: a tab that failed to open has left the list, and the places of the row with it.
                if (DrawTab(index, new Rect(x, 0, width, row.height))) break;
                x += width;
            }
            GUI.EndScrollView();
            if (overflows) DrawTabMenu(tabs, new Rect(row.x + tabsWidth, row.y, HubTabBar.MenuWidth, row.height));
        }

        // The width of the group's tabs, and where the active one stands among them.
        float MeasureTabs(int[] tabs, out float activeStart, out float activeWidth)
        {
            float contentWidth = 0;
            activeStart = activeWidth = 0;
            foreach (int index in tabs)
            {
                float width = TabWidth(tools[index].ToolName, EditorStyles.toolbarButton);
                if (index == activeToolIndex) { activeStart = contentWidth; activeWidth = width; }
                contentWidth += width;
            }
            return contentWidth;
        }

        // How strongly a button takes its tab's colour: more while it is the one shown, less on the light skin.
        static float TabTint(bool selected)
        {
            if (EditorGUIUtility.isProSkin) return selected ? .7f : .35f;
            return selected ? .4f : .2f;
        }

        // True when a press opened it.
        bool DrawTab(int index, Rect rect)
        {
            var tool = tools[index];
            var bg = GUI.backgroundColor;
            bool selected = index == activeToolIndex;
            Color accent = UiTheme.TabAccent(tool.ToolId);
            GUI.backgroundColor = bg * Color.Lerp(Color.white, accent, TabTint(selected));
            // A tab whose work is in flight says so wherever the user is: the work goes on behind the tab shown.
            var background = tool as IUvToolBackground;
            bool working = background != null && background.Working;
            float fraction = working ? background.WorkProgress : 0f;
            string tooltip = working ? HubTabBar.ProgressTooltip(tool.ToolName, fraction) : HubTabGroups.Info(tool.ToolId)?.About;
            bool pressed = GUI.Button(rect, new GUIContent(tool.ToolName, tooltip), EditorStyles.toolbarButton);
            UiLandmarks.Mark(tool.ToolName, tooltip, rect);
            GUI.backgroundColor = bg;
            if (pressed) UiLandmarks.Pressed(tool.ToolName);
            if (pressed && !selected)
            {
                OpenTab(index);
                return true;
            }
            if (selected) EditorGUI.DrawRect(new Rect(rect.x + 1, rect.yMax - 2, rect.width - 2, 2), accent);
            if (working && Event.current.type == EventType.Repaint) DrawTabProgress(rect, fraction);
            return false;
        }

        // A hold of this event is the switch (the old tab let go, the new one opened and drawn): named after it.
        void OpenTab(int index)
        {
            UiHoldMeter.Pressed("the " + tools[index].ToolName + " tab");
            SwitchTool(index);
        }

        // The done part of the button tinted over the bar; the tint pulses and a glint runs along the bar, so the
        // work is seen to be alive from any tab, also while its percentage stands still. Nothing repaints the row
        // for it: the window's OnInspectorUpdate already repaints it ten times a second.
        static void DrawTabProgress(Rect tab, float fraction)
        {
            double time = EditorApplication.timeSinceStartup;
            var track = HubTabBar.ProgressTrack(tab);
            EditorGUI.DrawRect(HubTabBar.ProgressWash(tab, fraction), UiTheme.TabProgressWash(HubTabBar.Pulse(time)));
            EditorGUI.DrawRect(track, fraction < 0f ? UiTheme.TabProgressUnknown : UiTheme.TabProgressTrack);
            if (fraction >= 0f) EditorGUI.DrawRect(HubTabBar.ProgressFill(track, fraction), UiTheme.TabProgress);
            EditorGUI.DrawRect(HubTabBar.ProgressGlint(track, time), UiTheme.TabProgressGlint);
        }

        static readonly UiStyle groupStyle = new UiStyle(() => new GUIStyle(EditorStyles.toolbarButton) { fontStyle = FontStyle.Bold });
        static GUIStyle GroupStyle => groupStyle.Value;

        // A button's width by its words and the style's font, measured once: the rows measure every button on every event
        // of the window. A font of another size (the editor's text size changed) measures again.
        static readonly Dictionary<(string name, FontStyle weight, int size, int font), float> tabWidths =
            new Dictionary<(string, FontStyle, int, int), float>();

        static float TabWidth(string name, GUIStyle style)
        {
            var key = (name ?? "", style.fontStyle, style.fontSize, style.font ? style.font.SessionId() : 0);
            if (!tabWidths.TryGetValue(key, out float width))
                tabWidths[key] = width = Mathf.Max(80, style.CalcSize(new GUIContent(key.Item1)).x);
            return width;
        }

        // Every tab of the group by name, the active one ticked: what the row cannot show is one click away.
        void DrawTabMenu(int[] tabs, Rect rect)
        {
            if (!EditorGUI.DropdownButton(rect, GroupMenuLabel, FocusType.Passive, EditorStyles.toolbarDropDown)) return;
            var menu = new GenericMenu();
            foreach (int tab in tabs)
            {
                int index = tab;
                menu.AddItem(new GUIContent(tools[tab].ToolName), tab == activeToolIndex, () => OpenTab(index));
            }
            menu.DropDown(rect);
        }
    }
}
