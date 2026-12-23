---
name: unity-editor-tooling
description: Write and review the editor code of Mesh Lab, that is a tab of the window (MeshLabTab, IUvTool), its interface through Editor/Ui, its long work as a UiJob, menu items and load hooks. Use when creating or changing files under Editor/Tools, Editor/Framework or Editor/Ui, adding a tab, a button, a setting or a list, writing [MenuItem] or [InitializeOnLoadMethod], or when a handler scans, imports or calculates. Not for prefab and scene mutation (unity-undo-prefab-safety) or asset imports (unity-assetdatabase-tools).
paths: ["**/Editor/**/*.cs"]
---

# unity-editor-tooling

How interface code is written here. The full rules are in `Documentation~/Dev/UI_GUIDELINES.md`; `CLAUDE.md` names every type of the layer. Read those two before a new tab. This file is the short way in: the shape of a tab, the shape of its work, and what CI refuses.

The whole interface is IMGUI inside one window, `UvToolHub`. There is no UI Toolkit in the package, and no second window for a new feature: it becomes a tab, or a part of one.

## Scope and delegations

- **Scene objects, components, prefabs** → `unity-undo-prefab-safety`.
- **Imports, moves, postprocessors** → `unity-assetdatabase-tools`.
- **`CustomEditor`, `SerializedObject`** → `unity-serialized-workflow`. The package has one inspector of its own (`TestSuiteAsset`); a setting belongs to a tab or to Project Settings.
- **Which assembly a file goes to** → `repo-conventions`, `unity-package-architect`.

## A tab

```csharp
[MeshLabTool("triangle_count", MeshLabLibraries.Geometry)]
internal sealed class TriangleCountTool : MeshLabTab
{
    public override string ToolName => "Triangle Count";
    public override string ToolId => "triangle_count";
    public override int ToolOrder => 90;

    long total = -1;

    // The model changed: what was for the old meshes goes.
    public override void OnRefresh() => total = -1;

    public override void OnDrawSidebar()
    {
        if (Context.MeshEntries.Count == 0)
        {
            UiEmptyState.Draw("No model", "Select an object with a LODGroup in the Hierarchy.");
            return;
        }
        if (UiActions.Primary("Count Triangles", "Counts the triangles of every mesh of the model.", JobBlockedBy)) Later(Count);
        if (total >= 0) UiStatus.Line(UiState.Ok, total.ToString("N0") + " triangles");
    }

    void Count()
    {
        var indices = new List<int[]>();
        long sum = 0;
        Run(new UiJob("Count Triangles")
            .InSlices("Reading meshes", () => ReadIndices(indices))
            .OnWorker("Counting", worker =>
            {
                for (int i = 0; i < indices.Count; i++)
                {
                    worker.ThrowIfCancelled();
                    worker.Report((float)i / indices.Count);
                    sum += indices[i].Length / 3;
                }
            })
            .Then((outcome, error) => { if (outcome == UiJobOutcome.Done) total = sum; }));
    }

    // One mesh a step. Unity objects are read here; the worker gets plain arrays.
    IEnumerator<float> ReadIndices(List<int[]> into)
    {
        var entries = Context.MeshEntries;
        for (int i = 0; i < entries.Count; i++)
        {
            var mesh = MeshAccess.Readable(entries[i].originalMesh, out bool isCopy);
            try { into.Add(mesh.triangles); }
            finally { if (isCopy) Object.DestroyImmediate(mesh); }
            yield return (i + 1f) / entries.Count;
        }
    }
}
```

What goes with a new tab:

- `[MeshLabTool]` with the same id as `ToolId`, and the libraries it needs. The hub finds the class by itself. The id is kept in settings, so it never changes.
- A colour for the id in `UiTheme.TabAccent`. `UiLayerTests` fails without it.
- Its files in the `Migrated` list of `Tests/Editor/UiMigratedTabsTests.cs`.
- No reference to another tab's type. What two tabs share is a library in its own folder; `Tools~/check_tool_dependencies.py` refuses the rest.
- `IUvToolFullWindow` when the tab takes the whole window instead of the sidebar beside the canvas. `VisibilityTool` is the one to read for that kind, `RemeshBakeTool` for a pipeline in the sidebar, `CleanupTool` for checks and fixes.

## Drawing

- Drawing only draws. No scan of the scene, the selection or the asset database in `OnGUI`: read on an event (selection, hierarchy, a button) and keep the answer.
- Draw through `UiActions`, `UiFields`, `UiSection`, `UiStatus`, `UiList` and their siblings. A tab holds no `new Color(...)`, `GUI.backgroundColor`, numeric `GUILayout.Width` or `Height`, `HelpBox`, or copy of a helper the layer has. The test above reads the files for exactly these.
- Every field has a tooltip: what it does, and what more or less of it costs. A button that is off says why (`blockedBy`).
- One primary action per screen. The button's colour says what it does (`UiRole`), never which tab it is in.
- `Later(...)` for what a button starts. Never `EditorApplication.delayCall`: Unity holds it back while its window is not in focus.

## Work

- Anything over about 100 ms is a `UiJob`. A step of `InSlices` is one mesh or one object, a few milliseconds. A worker stage holds no Unity object and looks at its cancel about once a second.
- Progress and Cancel are in the strip at the bottom of the window. A tab draws neither.
- Work goes on when the tab is left. `OnDeactivating` gives back what showing the tab needs, `OnClosing` stops the rest.
- What the job writes, it writes in its last stages on the main thread, each file through `WholeFile` or `FbxExport`.
- A project scan (`AssetDatabase.FindAssets`, `GetDependencies`, `Resources.FindObjectsOfTypeAll`) grows with the project. It is not free because it runs in a handler instead of `OnGUI`: bound it by a filter and a folder, cut it into steps, or do without.

`Tools~/check_main_thread.py` refuses `AtOnce`, a synchronous `UvProgress.Begin`, blocking waits, `Thread.Sleep`, modal progress bars, `Refresh`, synchronous imports, project scans and `SaveAssets`, unless `Tools~/main_thread_holds.txt` lists the place with its reason. Only a Unity call that cannot be split may be added there.

## Menu items and load hooks

- Menu paths: `_shared/naming-conventions.md`. A command that needs a selection has a validating twin (`validate: true`) that returns a `bool` and reads only the selection.
- `[InitializeOnLoadMethod]` runs on every domain reload, in Unity's import workers as well (`AssetDatabase.IsAssetImportWorkerProcess()`). Subscribe and set hooks there. No scan, no file reading, no log line.
- Static state is gone after a reload. A subscription to a static event is given back by the one who took it.

## Before the pull request

```bash
python3 Tools~/compile_check.py
python3 Tools~/check_main_thread.py
python3 Tools~/check_tool_dependencies.py
```

## Further reading

- `Documentation~/Dev/UI_GUIDELINES.md`
- `_shared/anti-patterns.md`
