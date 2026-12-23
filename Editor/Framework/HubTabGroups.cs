// HubTabGroups.cs — the hub's tabs by the work they are for, as the window's first row shows them.
//
// A dozen tabs in one row told a new user nothing: which one comes first, which ones
// belong to one model and which to a whole level. Here every tab has its group and its
// place in it (the order of the work, not of the code), and one line that says what the
// user gets from it: the tab's tooltip, and its card on the Start tab.
//
// Plain data the hub draws from. A tab the table does not know (a project's own IUvTool)
// goes to the last group and is told by its name.
using System;
using System.Collections.Generic;

namespace SashaRX.UnityMeshLab
{
    /// <summary>What a tab is for, in the user's words.</summary>
    internal sealed class HubTabInfo
    {
        /// <summary>The tab's stable id (<see cref="IUvTool.ToolId"/>).</summary>
        internal readonly string ToolId;
        /// <summary>The job as the user would name it ("Make LOD levels"): a card's title on the Start tab.</summary>
        internal readonly string Job;
        /// <summary>What it takes and what comes out, in a sentence or two.</summary>
        internal readonly string About;
        /// <summary>Its work is seen on the UV layout: the canvas opens there, and on the model in every other tab.</summary>
        internal readonly bool WorksInUv;

        internal HubTabInfo(string toolId, string job, string about, bool worksInUv = false)
        {
            ToolId = toolId;
            Job = job;
            About = about;
            WorksInUv = worksInUv;
        }
    }

    /// <summary>Tabs of one kind of work, in the order the work is done.</summary>
    internal sealed class HubTabGroup
    {
        internal readonly string Id;
        internal readonly string Title;
        internal readonly string Tooltip;
        internal readonly HubTabInfo[] Tabs;

        internal HubTabGroup(string id, string title, string tooltip, params HubTabInfo[] tabs)
        {
            Id = id;
            Title = title;
            Tooltip = tooltip;
            Tabs = tabs;
        }
    }

    internal static class HubTabGroups
    {
        internal const string StartId = "start";
        internal const string OtherId = "other";

        /// <summary>The groups in the order of the window's first row.</summary>
        internal static readonly HubTabGroup[] All =
        {
            new HubTabGroup("home", "Start", "What Mesh Lab can do, and which tab does it.",
                new HubTabInfo(StartId, "Find the tab for a job", "Every job Mesh Lab does, with the tab that does it and a lesson for it.")),
            new HubTabGroup("model", "Model", "Work on one model and its FBX file, in the order it is usually done.",
                new HubTabInfo("cleanup", "Check a model and fix it",
                    "Finds what is wrong with a model (LOD levels, colliders, meshes, materials, file settings) and fixes it a row at a time."),
                new HubTabInfo("pivot", "Change what is inside an FBX",
                    "Moves pivots, renames, splits, merges and regroups the objects of an FBX, and writes the file."),
                new HubTabInfo("lod_generation", "Make LOD levels",
                    "Makes simpler copies of a mesh for the distance and puts them in a LODGroup."),
                new HubTabInfo("uv2_transfer", "Give every LOD the same lightmap UVs",
                    "Packs the lightmap UVs (UV2) of LOD0 and lays the same layout on the other levels, so that the baked light does not jump when the levels switch.", worksInUv: true),
                new HubTabInfo("collision_mesh", "Make colliders",
                    "Makes simple collision shapes for a model, a part at a time, and saves them in its FBX."),
                new HubTabInfo("prefab_builder", "Arrange a model's LOD levels",
                    "Sets the distance of each LOD level, moves objects between levels, renames them and checks the model before a save."),
                new HubTabInfo("prepare", "Prepare many models at once",
                    "Checks the selected models against your project's recipe and makes them ready: repairs in the FBX, import settings, materials, LODs, a lightmap UV, collision, colliders and a prefab.")),
            new HubTabGroup("surface", "Surface", "What a model's surface carries: baked shading, new textures, normals, packed maps.",
                new HubTabInfo("vertex_color_baking", "Bake shading into vertex colours or a texture",
                    "Bakes soft shadows, the scene's light or layers of colour into a mesh's vertices or a texture, and saves colour variants of a model."),
                new HubTabInfo("remesh_bake", "Rebuild a mesh and bake its textures anew",
                    "Makes one clean mesh of a complex model, unwraps it and bakes the old textures onto it."),
                new HubTabInfo("foliage_normals", "Soften the shading of foliage",
                    "Bends the normals of leaves so that a bush is lit as one volume."),
                new HubTabInfo("texture_channel_packer", "Pack textures into channels",
                    "Puts grey maps (metallic, occlusion, smoothness) into the channels of one texture.")),
            new HubTabGroup("level", "Level", "Work on a whole scene rather than one model.",
                new HubTabInfo("light_probes", "Place light probes in a level",
                    "Finds where light probes are needed in rooms and in the open, and writes them to a Light Probe Group."),
                new HubTabInfo("visibility", "Find what the player never sees",
                    "Marks the objects of a scene that cannot be seen from anywhere the player can walk.")),
            new HubTabGroup("developer", "Developer", "Measurements and reports for whoever works on Mesh Lab itself (Show Debug UI is on).",
                new HubTabInfo("diagnostics", "Measure Mesh Lab",
                    "Captures UV2 runs for the developer, compares settings and methods, writes reports and filters the log.", worksInUv: true)),
        };

        static readonly HubTabGroup Other = new HubTabGroup(OtherId, "Other", "Tabs this project added to Mesh Lab.");

        /// <summary>The group a tab stands in; one the table does not name is in <see cref="OtherId"/>.</summary>
        internal static HubTabGroup Of(string toolId)
        {
            foreach (var group in All)
                if (PlaceIn(group, toolId) >= 0) return group;
            return Other;
        }

        /// <summary>What the table says of a tab; null for one it does not name.</summary>
        internal static HubTabInfo Info(string toolId)
        {
            foreach (var group in All)
                foreach (var tab in group.Tabs)
                    if (tab.ToolId == toolId) return tab;
            return null;
        }

        static int PlaceIn(HubTabGroup group, string toolId) => Array.FindIndex(group.Tabs, tab => tab.ToolId == toolId);

        /// <summary>A group as the window shows it: its tabs present now, as indices into the hub's list of tools.</summary>
        internal readonly struct Shown
        {
            internal readonly HubTabGroup Group;
            internal readonly int[] Tools;

            internal Shown(HubTabGroup group, int[] tools)
            {
                Group = group;
                Tools = tools;
            }
        }

        /// <summary>
        /// The groups that have a tab to show, each with its tabs in the order of the work. <paramref name="toolIds"/>
        /// are the hub's tools in the hub's order; <paramref name="hidden"/> says which of them are not shown now
        /// (a debug tab with Show Debug UI off). A tool the table does not name comes last, in the hub's order.
        /// </summary>
        internal static List<Shown> Arrange(IReadOnlyList<string> toolIds, Func<int, bool> hidden)
        {
            var shown = new List<Shown>();
            var placed = new bool[toolIds.Count];
            var tabs = new List<int>();
            foreach (var group in All)
            {
                foreach (var tab in group.Tabs) Take(tab.ToolId);
                Close(group);
            }
            Take(null);
            Close(Other);
            return shown;

            // The tools of this id not placed yet (null: every one left).
            void Take(string toolId)
            {
                for (int i = 0; i < toolIds.Count; i++)
                {
                    if (placed[i] || toolId != null && toolIds[i] != toolId) continue;
                    placed[i] = true;
                    if (!hidden(i)) tabs.Add(i);
                }
            }

            void Close(HubTabGroup group)
            {
                if (tabs.Count > 0) shown.Add(new Shown(group, tabs.ToArray()));
                tabs.Clear();
            }
        }

        /// <summary>
        /// The tab a press on a group opens: the one last used in it while it is still shown, else its first.
        /// </summary>
        internal static int Entry(Shown group, IReadOnlyList<string> toolIds, string lastUsed)
        {
            if (!string.IsNullOrEmpty(lastUsed))
                foreach (int index in group.Tools)
                    if (toolIds[index] == lastUsed) return index;
            return group.Tools[0];
        }
    }
}
