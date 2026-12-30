using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

namespace SashaRX.MeshLab
{
    // Owned by the active Mesh Lab texture packing tab.
    internal sealed class TextureChannelPackerPanel : ScriptableObject
    {
        internal Action RequestRepaint { private get; set; }
        private void Repaint() => RequestRepaint?.Invoke();
        // The base name before a model or a typed name gave another one.
        private const string DefaultName = "Texture";
        private static readonly string[] Suffixes = { "_Albedo", "_Normal", "_MRCA" };
        private static readonly string[] Channels = { "R", "G", "B", "A" };
        private static readonly int[] Sizes = { 64, 128, 256, 512, 1024, 2048, 4096, 8192 };
        private static readonly string[] SizeLabels = { "64", "128", "256", "512", "1024", "2048", "4096", "8192" };

        [Serializable]
        private sealed class Slot
        {
            public string path = "";
            public int channel;
            public int constant = 255;
            // The base name the image was dropped for; empty while none was given yet.
            public string model = "";
            // What the channel means in the user's shader: a reminder, no texture is made by it.
            public string meaning = "";
            // The image was put in by hand and has not been looked at yet: an A slot then chooses what it reads.
            public bool justPut;
            // The A slot reads R by itself, for an image without an alpha: the next image with one is read by its alpha again.
            public bool redForAlpha;
        }

        [Serializable]
        private sealed class Output
        {
            public bool enabled;
            public int suffix;
            public bool split;
            public bool sourceAlpha = true;
            public Slot rgb = new Slot();
            public Slot[] slots = { new Slot(), new Slot { channel = 1 },
                new Slot { channel = 2 }, new Slot { channel = 3 } };
        }

        private sealed class LoadedSource
        {
            public TexturePackingImage image;
            public Texture2D thumbnail;
            // The file as it was when it was read; null for an image that came from no file.
            public (long length, DateTime written)? stamp;
        }

        // A file that could not be read: why, and as what it stood then (null where it could not even be opened).
        private struct Unread
        {
            public string why;
            public (long length, DateTime written)? stamp;
        }

        // A look at the files on a worker: a slow disk or a network path never holds the window that got the focus back.
        private sealed class DiskLook
        {
            public List<string> changed;
            public volatile bool done;
        }

        [SerializeField] private Output albedo = new Output { suffix = 0 };
        [SerializeField] private Output mrca = new Output { suffix = 2, split = true };
        [SerializeField] private Output normal = new Output { suffix = 1 };
        [SerializeField] private string textureName = DefaultName;
        [SerializeField] private string outputFolder = "";
        [SerializeField] private bool prefix = true;
        [SerializeField] private bool followFbx = true;
        [SerializeField] private int widthIndex = 4;
        [SerializeField] private int heightIndex = 4;
        [SerializeField] private bool square = true;
        private readonly Dictionary<string, LoadedSource> loaded = new Dictionary<string, LoadedSource>();
        private readonly Dictionary<Output, Texture2D> previews = new Dictionary<Output, Texture2D>();
        // The texture whose preview was just made: scrolled into view once, when it is drawn.
        private Output previewMade;
        private readonly HashSet<string> pendingSources = new HashSet<string>();
        private readonly Dictionary<string, TexturePackingLoad> activeLoads = new Dictionary<string, TexturePackingLoad>();
        private readonly Dictionary<string, Unread> unread = new Dictionary<string, Unread>();
        private DiskLook diskLook;
        private bool editorActive = true;
        // The outputs of a save that waits for files changed on disk to be read again.
        private List<Output> saveNext;
        private string changedNote = "";
        // Why the selected object gave no name.
        private string followNote = "";
        private Vector2 scroll;
        private Vector2 texturesScroll;
        private string error = "";
        private string status = "";
        private Task<List<SaveRequest>> saveTask;
        private bool snapshotPending;
        private Task importTask;
        private List<SaveRequest> committedRequests;
        private CancellationTokenSource saveCancellation;
        private bool selectionPending;
        private bool shown;
        private bool cancelled;

        private sealed class SaveRequest
        {
            public string path;
            public string staged;
            public string assetPath;
            public Func<CancellationToken, TexturePackingImage> build;
            public bool isNormal;
            public bool isAlbedo;
            public bool existed;
            public bool metaExisted;
            public long length;
            public DateTime modified;
            public byte[] contentHash;
            public TexturePackingFiles.PendingFile pending;
        }

        internal void RestoreWindowPreferences()
        {
            string json = EditorPrefs.GetString(MeshLabWindowPreferences.Key("TexturePacker"), "");
            if (!string.IsNullOrEmpty(json))
            {
                try { JsonUtility.FromJsonOverwrite(json, this); }
                catch (ArgumentException exception) { UvtLog.Warn("Could not restore texture packer settings: " + exception.Message); }
            }
            // Images kept from before belong to the name kept with them: the selection may bring another one now.
            foreach (var slot in FilledSlots())
                if (string.IsNullOrEmpty(slot.model)) slot.model = NameForImages;
            ReloadSources();
            OnSelectionChanged();
            Repaint();
        }

        internal void SaveWindowPreferences() => MeshLabWindowPreferences.Save("TexturePacker", this);

        private void OnEnable()
        {
            SubscribeSelection(OnSelectionChanged);
            SubscribeSave(TickLoads);
            if (string.IsNullOrEmpty(outputFolder)) outputFolder = Application.dataPath;
            ReloadSources();
            OnSelectionChanged();
        }

        private void OnDisable()
        {
            UnsubscribeSelection(OnSelectionChanged);
            UnsubscribeSave(TickSave);
            UnsubscribeSave(TickLoads);
            CancelLoads();
            selectionPending = false;
            CancelSaveOnClose();
            ClearPreviews();
            foreach (var source in loaded.Values) DestroyImmediate(source.thumbnail);
            loaded.Clear();
        }

        /// <summary>The tab is the one shown: behind another tab the panel only ends its work, it follows no selection.</summary>
        internal bool Shown
        {
            get => shown;
            set
            {
                bool back = value && !shown;
                shown = value;
                if (!back) return;
                OnSelectionChanged();
                LookAtDisk();
            }
        }

        private bool Saving => saveTask != null || saveNext != null;

        private void OnSelectionChanged()
        {
            if (!followFbx || !shown) return;
            if (Saving) { selectionPending = true; return; }
            followNote = "";
            var selected = Selection.activeGameObject;
            string path = AssetDatabase.GetAssetPath(Selection.activeObject);
            if (!IsFbx(path) && selected != null)
            {
                path = AssetDatabase.GetAssetPath(PrefabUtility.GetCorrespondingObjectFromOriginalSource(selected));
                if (!IsFbx(path)) path = ModelOf(selected, out followNote);
            }
            if (IsFbx(path))
            {
                TakeModelName(ModelBaseName(path));
                outputFolder = Path.GetDirectoryName(Path.GetFullPath(path));
            }
            Repaint();
        }

        private static bool IsFbx(string path) =>
            string.Equals(Path.GetExtension(path), ".fbx", StringComparison.OrdinalIgnoreCase);

        // The one FBX the meshes of a prefab or a scene object come from; null, with the reason, where there is no
        // such one. An object without a mesh (a light, a camera) is nothing to say a word about.
        private static string ModelOf(GameObject root, out string note)
        {
            note = "";
            string model = null;
            var meshes = new HashSet<Mesh>();
            foreach (var filter in root.GetComponentsInChildren<MeshFilter>(true))
                if (filter.sharedMesh != null) meshes.Add(filter.sharedMesh);
            foreach (var skin in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                if (skin.sharedMesh != null) meshes.Add(skin.sharedMesh);
            foreach (var mesh in meshes)
            {
                string path = AssetDatabase.GetAssetPath(mesh);
                if (!IsFbx(path) || path == model) continue;
                if (model != null)
                {
                    note = "Select the FBX: " + root.name + " is made from several models.";
                    return null;
                }
                model = path;
            }
            if (model == null && meshes.Count > 0) note = "Select an FBX: " + root.name + " is not made from one.";
            return model;
        }

        // Another model's name for the files. Images dropped before there was any name are for this one.
        private void TakeModelName(string name)
        {
            textureName = name;
            foreach (var slot in FilledSlots())
                if (string.IsNullOrEmpty(slot.model)) slot.model = name;
        }

        private string NameForImages => textureName == DefaultName ? "" : textureName;

        // The slots whose image goes into a texture: those hidden by the choice of one image or one a channel do not.
        private IEnumerable<Slot> FilledSlots()
        {
            foreach (var output in Outputs)
            {
                if (output != normal)
                    for (int i = output.split ? 0 : 3; i < 4; i++)
                        if (!string.IsNullOrEmpty(output.slots[i].path)) yield return output.slots[i];
                if (!output.split && !string.IsNullOrEmpty(output.rgb.path)) yield return output.rgb;
            }
        }

        private Output[] Outputs => new[] { albedo, mrca, normal };

        // Images dropped for one name and about to be saved under another; null when there are none.
        private string ForeignImages()
        {
            var names = new List<string>();
            foreach (var slot in FilledSlots())
                if (!string.IsNullOrEmpty(slot.model) && !names.Contains(slot.model) &&
                    !string.Equals(slot.model, textureName, StringComparison.OrdinalIgnoreCase)) names.Add(slot.model);
            return names.Count == 0 ? null : "Images are from " + string.Join(", ", names) + ", the name is now " + textureName + ".";
        }

        private void KeepImages()
        {
            foreach (var slot in FilledSlots()) slot.model = textureName;
        }

        private void ClearSlots()
        {
            foreach (var output in Outputs)
            {
                output.enabled = false;
                output.rgb.path = output.rgb.model = "";
                foreach (var slot in output.slots) slot.path = slot.model = "";
            }
            error = status = changedNote = "";
            ClearPreviews();
            PruneSources();
        }

        private static void SubscribeSelection(Action callback) => Selection.selectionChanged += callback;
        private static void UnsubscribeSelection(Action callback) => Selection.selectionChanged -= callback;
        private static void SubscribeSave(EditorApplication.CallbackFunction callback) => EditorApplication.update += callback;
        private static void UnsubscribeSave(EditorApplication.CallbackFunction callback) => EditorApplication.update -= callback;

        public static string ModelBaseName(string path)
        {
            string name = Path.GetFileNameWithoutExtension(path);
            return name.StartsWith("SM_", StringComparison.OrdinalIgnoreCase) ? name.Substring(3) : name;
        }

        const string ColumnsKey = "TexturePacker.Columns";
        static GUIStyle dropStyle;
        static GUIStyle DropStyle => dropStyle ??= new GUIStyle(EditorStyles.centeredGreyMiniLabel);
        static readonly string[] RgbInputs = { "Whole RGB image", "Separate R / G / B" };

        /// <summary>A load or an export is in flight: the tab keeps the panel while it is, and the hub shows it in its strip.</summary>
        internal bool Working => Saving || SourcesLoading();

        /// <summary>Where the work is, in a few words.</summary>
        internal string WorkWords
        {
            get
            {
                if (saveTask == null)
                {
                    if (!SourcesLoading()) return null;
                    return (saveNext != null ? "Reading changed images again, then saving: " : "Reading images: ") + pendingSources.Count + " left";
                }
                if (snapshotPending) return "Checking the files already there";
                return importTask == null ? "Resizing and encoding" : "Importing the saved textures (too late to cancel)";
            }
        }

        /// <summary>Cancel was asked of the export and it has not ended yet.</summary>
        internal bool WorkCancelling => saveTask != null && saveCancellation != null && saveCancellation.IsCancellationRequested;

        /// <summary>The strip's Cancel: the export while its files are not yet in place, else the loading of sources.</summary>
        internal void CancelWork()
        {
            if (saveTask != null)
            {
                if (importTask == null) saveCancellation.Cancel();
            }
            else
            {
                CancelLoads();
                // It said that the changed files were read again: what had not been read by now is not.
                changedNote = "";
                FollowPendingSelection();
            }
            Repaint();
        }

        // A model selected while a save was at work gives its name once that save is over.
        private void FollowPendingSelection()
        {
            if (!selectionPending) return;
            selectionPending = false;
            OnSelectionChanged();
        }

        internal void DrawContent() => UiColumns.Draw(ColumnsKey, ref scroll, DrawSettingsColumn, DrawTextures);

        // The left column: the images, where the textures go and how large, then the one action of the tab.
        private void DrawSettingsColumn()
        {
            using (new EditorGUI.DisabledScope(Saving))
            {
                UiSection.Draw("Images", DrawImages, "The images the three textures are made of: where to drop them, and what came of the ones dropped.");
                UiSection.Gap();
                UiSection.Draw("Output", DrawSettings, "What the saved textures are called, where they go and how large they are.");
            }
            UiSection.Gap();
            UiStatus.Message(UiState.Error, error.TrimEnd());
            if (!string.IsNullOrEmpty(status)) UiStatus.Message(cancelled ? UiState.Skipped : UiState.Ok, status);
            int included = 0;
            foreach (var output in Outputs)
                if (output.enabled) included++;
            if (UiActions.Primary(included == 0 ? "Save Included" : "Save Included (" + included + ")",
                "Writes every texture marked Included as a TGA file into the output folder. Asks before it replaces a file.", SaveBlockedBy()))
                SaveEnabled();
        }

        // What the user has to do before Save, as the button says under itself; null when it can run.
        private string SaveBlockedBy()
        {
            if (Saving) return "An export is running: its progress and Cancel are at the bottom of the window.";
            if (SourcesLoading()) return "The images are still being read.";
            bool any = false;
            foreach (var output in Outputs)
            {
                if (!output.enabled) continue;
                if (!HasInput(output)) return NoImage(output);
                any = true;
            }
            return any ? null : "Nothing is included: drop an image into a texture's slot.";
        }

        private string Title(Output output) => output == albedo ? "Albedo" : output == mrca ? "Mask (MRCA)" : "Normal";

        private string TitleHelp(Output output) =>
            output == albedo ? "The colour texture, with opacity in A if you need it." :
            output == mrca ? "Grey maps, one in each channel: your shader decides which goes where. MRCA in the name is only the ending of the file, and Suffix changes it: it does not say what goes where." :
            "The normal map, from a whole image.";

        private string NoImage(Output output) => Title(output) + " has no image: drop one or untick Included.";

        private void DrawImages()
        {
            UiStatus.Note("Drop PNG, JPG, TGA, PSD or TIFF files on a texture's rows, from the Project window or from a folder. " +
                "The files stay where they are; an image is resized whole, never cropped.");
            string foreign = ForeignImages();
            UiStatus.Message(UiState.Warning, foreign);
            if (!string.IsNullOrEmpty(changedNote)) UiStatus.Line(UiState.Ok, changedNote);
            bool any = false;
            foreach (var output in Outputs) any |= HasInput(output);
            if (foreign != null && UiActions.Button("Keep the Images", "The images are right for " + textureName + ": they are saved under this name."))
                KeepImages();
            using (new EditorGUILayout.HorizontalScope())
            {
                string empty = any ? null : "All slots are empty.";
                if (UiActions.Button("Clear All Slots", "Takes every image out of the three textures, to start with the next model. The files on disk stay.",
                    UiRole.Neutral, empty))
                    ClearSlots();
                if (UiActions.Button("Read Files Again", "Reads every image from disk again. A file changed on disk is read again by itself when you come back to Unity and before a save: this is for one that was missed.",
                    UiRole.Neutral, empty))
                    ReloadSources();
            }
        }

        private void DrawSettings()
        {
            EditorGUI.BeginChangeCheck();
            followFbx = UiFields.Check("Follow selected model", "The base name and the folder are taken from the FBX you select, or from the one FBX a selected prefab or scene object is made from. " +
                "Turns itself off when you type a name or choose a folder.", followFbx);
            if (EditorGUI.EndChangeCheck() && followFbx) OnSelectionChanged();
            if (followFbx && !string.IsNullOrEmpty(followNote)) UiStatus.Line(UiState.Warning, followNote);
            EditorGUI.BeginChangeCheck();
            string typed = UiFields.Text("Base name", "The files are named after it: the prefix, this name, the texture's suffix.", textureName);
            if (EditorGUI.EndChangeCheck() && typed != textureName) TypeName(typed);
            prefix = UiFields.Check("T_ prefix", "Puts T_ in front of the base name unless it is there already.", prefix);
            EditorGUI.BeginChangeCheck();
            string folder = UiFields.Text("Folder", "Where the TGA files are written. Inside Assets they are imported with the right settings for their kind.\n\nNow: " + outputFolder,
                FolderWords(outputFolder, ProjectFolder));
            if (EditorGUI.EndChangeCheck()) ChooseFolder(folder);
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.FlexibleSpace();
                if (UiActions.Row("Browse…", "Choose the output folder.", UiTheme.RowWideButtonWidth))
                    ChooseFolder(UiDialogs.OpenFolder("Output folder", outputFolder, ""));
            }
            EditorGUI.BeginChangeCheck();
            widthIndex = UiFields.Popup("Width", "The saved textures' width in pixels, for all three. An image of another size is resized to it.", widthIndex, SizeLabels);
            square = UiFields.Check("Square", "The height follows the width.", square);
            if (square) heightIndex = widthIndex;
            else heightIndex = UiFields.Popup("Height", "The saved textures' height in pixels, for all three.", heightIndex, SizeLabels);
            if (EditorGUI.EndChangeCheck()) ClearPreviews();
        }

        // A name typed by hand stays until the user takes the selected model's again, and the images are for it.
        private void TypeName(string name)
        {
            textureName = name;
            followFbx = false;
            KeepImages();
        }

        private void ChooseFolder(string folder)
        {
            if (string.IsNullOrEmpty(folder)) return;
            folder = FullFolder(folder, ProjectFolder);
            if (folder == outputFolder) return;
            outputFolder = folder;
            followFbx = false;
        }

        private static string ProjectFolder => Path.GetDirectoryName(Application.dataPath);

        // A folder of the project as the user knows it, "Assets/Props": the whole path is cut in the field before it
        // comes to the folder itself. Any other folder, and the project's own, by its whole path.
        internal static string FolderWords(string folder, string project)
        {
            string whole = Slashes(folder), root = Slashes(project).TrimEnd('/') + "/";
            return whole.Length > root.Length && whole.StartsWith(root, StringComparison.Ordinal) ? whole.Substring(root.Length) : folder;
        }

        // The whole path of a folder typed or chosen: one written from the project on is in the project.
        internal static string FullFolder(string folder, string project)
        {
            try { return Path.GetFullPath(Path.Combine(project, folder)); }
            // Letters no path may have: the save says that there is no such folder.
            catch (Exception exception) when (exception is ArgumentException || exception is NotSupportedException || exception is IOException) { return folder; }
        }

        private static string Slashes(string path) => (path ?? "").Replace(Path.DirectorySeparatorChar, '/');

        // The right pane: the three textures, side by side in as many columns as the pane holds.
        // Stacked under the settings the whole tab scrolls; beside them the pane scrolls on its own, up and down
        // only, for a pane too narrow for the three side by side. The bar takes its width from either.
        private void DrawTextures()
        {
            bool own = !UiColumns.ResultStacked;
            if (own)
                texturesScroll = EditorGUILayout.BeginScrollView(texturesScroll, false, false, GUIStyle.none, GUI.skin.verticalScrollbar, GUIStyle.none);
            using (new EditorGUI.DisabledScope(Saving))
                UiFlow.Fields(UiColumns.ResultWidth - GUI.skin.verticalScrollbar.fixedWidth,
                    () => DrawOutput(albedo, false),
                    () => DrawOutput(mrca, false),
                    () => DrawOutput(normal, true));
            if (own) EditorGUILayout.EndScrollView();
        }

        private void DrawOutput(Output output, bool isNormal)
        {
            UiSection.Draw(Title(output), () =>
            {
                output.enabled = UiFields.Check("Included", "Save Included writes this texture with the others. Turns itself on when you drop an image here, and off when the last one is taken out.", output.enabled);
                output.suffix = UiFields.Popup("Suffix", "What ends the file's name.", output.suffix, Suffixes);
                UiStatus.Note(FileName(output));
                EditorGUI.BeginChangeCheck();
                if (!isNormal)
                    output.split = UiFields.Popup("RGB input", "One image for the three colour channels, or a channel of an image for each.",
                        output.split ? 1 : 0, RgbInputs) == 1;
                if (EditorGUI.EndChangeCheck()) ClearPreviews();
                bool mask = output == mrca;
                if (isNormal || !output.split)
                {
                    DrawSlot(output, output.rgb, "RGB", "The image whose red, green and blue are the texture's.", false, false);
                    EditorGUI.BeginChangeCheck();
                    output.sourceAlpha = UiFields.Check("Alpha from RGB image", isNormal
                        ? "The RGB image's own alpha is the texture's. Off: the alpha is white."
                        : "The RGB image's own alpha is the texture's, unless the A slot has an image of its own.", output.sourceAlpha);
                    if (EditorGUI.EndChangeCheck()) ClearPreviews();
                }
                else
                {
                    DrawSlot(output, output.slots[0], "R", "What the red channel is taken from.", true, mask);
                    DrawSlot(output, output.slots[1], "G", "What the green channel is taken from.", true, mask);
                    DrawSlot(output, output.slots[2], "B", "What the blue channel is taken from.", true, mask);
                }
                if (!isNormal) DrawSlot(output, output.slots[3], "A", "What the alpha channel is taken from: an image here goes before the RGB image's alpha. One without an alpha of its own is read by its R.", true, mask);
                if (!isNormal && (output.split || mask))
                    UiStatus.Note("A channel without an image is its Value everywhere, 255 (white) at first." +
                        (mask ? " White in a metallic channel makes the whole surface metal." : ""));
                string loading = SourcesLoading() ? "The images are still being read." : null;
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (UiActions.Button("Preview", "Builds this texture small and shows it here.", UiRole.Neutral, loading))
                        RunAction(() => BuildPreview(output));
                    if (UiActions.Button("Save This One", "Writes this texture alone, included or not, as a TGA file.", UiRole.Neutral,
                        loading ?? (HasInput(output) ? null : "Drop an image into one of its slots first.")))
                        RunAction(() => SaveOutputs(new[] { output }));
                }
                if (previews.TryGetValue(output, out var preview))
                {
                    Rect rect = GUILayoutUtility.GetRect(UiTheme.PreviewSize, UiTheme.PreviewSize, GUILayout.ExpandWidth(true));
                    EditorGUI.DrawTextureTransparent(rect, preview, ScaleMode.ScaleToFit);
                    ShowMadePreview(output, rect);
                }
            }, TitleHelp(output));
            UiSection.Gap();
        }

        // The picture comes under the button, most often past the pane's edge. The scroll view takes the new place when the
        // window is drawn next.
        private void ShowMadePreview(Output output, Rect rect)
        {
            if (previewMade != output || Event.current.type != EventType.Repaint) return;
            previewMade = null;
            GUI.ScrollTo(rect);
            Repaint();
        }

        // A slot, its whole row the drop target: what it feeds, the image's thumbnail, its name and size, and for a
        // single channel which channel of the image it reads, or the value it holds without one. "named": the row also
        // keeps the user's word for what the channel means.
        private void DrawSlot(Output output, Slot slot, string label, string tooltip, bool scalar, bool named)
        {
            int mark;
            using (var row = new EditorGUILayout.HorizontalScope())
            {
                if (GUI.enabled && DragAndDrop.paths.Length > 0 && row.rect.Contains(Event.current.mousePosition))
                    EditorGUI.DrawRect(row.rect, UiTheme.DropZoneHover);
                HandleDrop(row.rect, output, slot);
                GUILayout.Label(UiContent.Temp(label, tooltip), GUILayout.Width(UiTheme.SmallLabelWidth));
                mark = UiLandmarks.MarkLast(label, tooltip);
                Rect rect = GUILayoutUtility.GetRect(UiTheme.ThumbnailSize, UiTheme.ThumbnailSize,
                    GUILayout.Width(UiTheme.ThumbnailSize), GUILayout.Height(UiTheme.ThumbnailSize));
                bool has = !string.IsNullOrEmpty(slot.path);
                EditorGUI.DrawRect(rect, UiTheme.DropZone);
                if (loaded.TryGetValue(slot.path, out var source))
                    EditorGUI.DrawTextureTransparent(rect, source.thumbnail, ScaleMode.ScaleToFit);
                else if (!has) GUI.Label(rect, new GUIContent("Drop", "Drop a texture file on this row."), DropStyle);
                using (new EditorGUILayout.VerticalScope())
                {
                    EditorGUILayout.LabelField(new GUIContent(has ? Path.GetFileName(slot.path) : "Drop a texture here", slot.path));
                    if (pendingSources.Contains(slot.path)) UiStatus.Note(source != null ? "Changed on disk: reading it again…" : "Reading…");
                    else if (source != null) UiStatus.Note(source.image.Width + " × " + source.image.Height);
                    else if (unread.TryGetValue(slot.path, out var failure)) UiStatus.Line(UiState.Error, "Could not be read", failure.why);
                    else if (has) UiStatus.Line(UiState.Warning, "Not read yet: press Read Files Again.", "The reading was cancelled before this image.");
                    if (scalar) DrawChannel(output, slot, has, named);
                }
                if (UiActions.Row("Choose…", "Choose the image in a file window instead of dropping it: PNG, JPG, TGA, PSD or TIFF.", UiTheme.RowWideButtonWidth))
                {
                    string path = UiDialogs.OpenFile("Source texture (PNG / JPG / TGA / PSD / TIFF)", "", "");
                    if (!string.IsNullOrEmpty(path)) Assign(output, slot, path);
                }
                if (UiActions.Row("×", "Empty the slot.", UiTheme.RowIconButtonWidth, UiRole.Neutral, has ? null : "The slot is empty."))
                    EmptySlot(output, slot);
            }
            // The guide points at all of the row, since all of it takes the image; what stands on it is this row's own.
            UiLandmarks.EndsRow(mark);
        }

        private void DrawChannel(Output output, Slot slot, bool has, bool named)
        {
            EditorGUI.BeginChangeCheck();
            using (new EditorGUILayout.HorizontalScope())
            {
                if (has)
                {
                    UiFields.Label("Reads", "The channel of the image this slot reads.", UiTheme.SmallLabelWidth);
                    int reads = EditorGUILayout.Popup(slot.channel, Channels, GUILayout.Width(UiTheme.SmallLabelWidth));
                    if (reads != slot.channel) ReadChannel(slot, reads);
                    GUILayout.FlexibleSpace();
                }
                else if (AlphaFromRgb(output, slot)) UiStatus.Note("From the RGB image");
                else
                {
                    UiFields.Label("Value", "Without an image the channel is this value everywhere: 0 is black, 255 white.", UiTheme.SmallLabelWidth);
                    slot.constant = EditorGUILayout.IntSlider(slot.constant, 0, 255);
                }
            }
            if (EditorGUI.EndChangeCheck()) ClearPreviews();
            string alpha = has && loaded.TryGetValue(slot.path, out var source) ? AlphaWords(slot, source.image) : null;
            if (alpha != null)
                UiStatus.Line(slot.channel == 3 ? UiState.Warning : UiState.Ok, alpha,
                    "Its alpha is white in every pixel. In a grey image R, G and B are the same: any of them is the map. Reads chooses the channel.");
            if (!named) return;
            using (new EditorGUILayout.HorizontalScope())
            {
                UiFields.Label("Holds", "What this channel means in your shader, such as Metallic or Roughness. A reminder for you, kept with the tab's settings: it changes no texture.",
                    UiTheme.SmallLabelWidth);
                slot.meaning = EditorGUILayout.TextField(slot.meaning);
            }
        }

        // The user's own choice: it stays for this image, and R, G or B for the next ones too.
        private static void ReadChannel(Slot slot, int channel)
        {
            slot.channel = channel;
            slot.justPut = slot.redForAlpha = false;
        }

        // What a slot says of an image without an alpha; null where there is nothing to say.
        private static string AlphaWords(Slot slot, TexturePackingImage image) => !image.Opaque ? null :
            slot.channel == 3 ? "This image has no alpha: the channel is white." :
            slot.redForAlpha ? "This image has no alpha: its R is read." : null;

        // A grey map mostly has no alpha, and read by it the channel is white all over: a smoothness map put into A then
        // makes everything glossy. So an image just put into an A slot is read by its R where it has no alpha. Only then:
        // what a slot was saved with, or the user chose, is left as it is.
        private static void ChooseAlphaSource(Slot slot, TexturePackingImage image)
        {
            if (!slot.justPut) return;
            slot.justPut = false;
            if (image.Opaque)
            {
                if (slot.channel != 3) return;
                slot.channel = 0;
                slot.redForAlpha = true;
            }
            else if (slot.redForAlpha)
            {
                slot.channel = 3;
                slot.redForAlpha = false;
            }
        }

        // The alpha slot is empty and the RGB image gives the alpha: a value set here would change nothing.
        private static bool AlphaFromRgb(Output output, Slot slot) =>
            slot == output.slots[3] && string.IsNullOrEmpty(slot.path) &&
            !output.split && output.sourceAlpha && !string.IsNullOrEmpty(output.rgb.path);

        private void EmptySlot(Output output, Slot slot)
        {
            slot.path = slot.model = "";
            if (!HasInput(output)) output.enabled = false;
            ClearPreviews();
            PruneSources();
        }

        private void HandleDrop(Rect rect, Output output, Slot slot)
        {
            if (!GUI.enabled) return;
            Event evt = Event.current;
            if (!rect.Contains(evt.mousePosition) ||
                (evt.type != EventType.DragUpdated && evt.type != EventType.DragPerform)) return;
            string path = DragAndDrop.paths.Length == 1 ? DragAndDrop.paths[0] : "";
            // Hover/drop must not probe the filesystem (network paths can block the editor).
            // Existence, permissions and decoding are checked by the background loader.
            bool valid = TexturePackingImage.Supports(path);
            DragAndDrop.visualMode = valid ? DragAndDropVisualMode.Copy : DragAndDropVisualMode.Rejected;
            if (valid && evt.type == EventType.DragPerform)
            {
                DragAndDrop.AcceptDrag();
                Assign(output, slot, path);
            }
            evt.Use();
        }

        private void Assign(Output output, Slot slot, string path)
        {
            RunAction(() =>
            {
                string fullPath = Path.GetFullPath(path);
                LoadSource(fullPath);
                slot.path = fullPath;
                slot.model = NameForImages;
                slot.justPut = slot == output.slots[3];
                if (loaded.TryGetValue(fullPath, out var source)) ChooseAlphaSource(slot, source.image);
                output.enabled = true;
                ClearPreviews();
                PruneSources();
                Repaint();
            });
        }

        private void LoadSource(string path)
        {
            if (!loaded.ContainsKey(path)) pendingSources.Add(path);
        }

        private bool SourcesLoading() => pendingSources.Count != 0;

        private void TickLoads()
        {
            // Back in Unity, most often from the program the images are painted in.
            bool active = UnityEditorInternal.InternalEditorUtility.isApplicationActive;
            if (active && !editorActive) LookAtDisk();
            editorActive = active;
            EndDiskLook();
            if (pendingSources.Count != 0) ReadPending();
            if (saveNext != null && pendingSources.Count == 0) SaveAfterReading();
        }

        private void ReadPending()
        {
            var completed = new List<string>();
            var failures = new System.Text.StringBuilder(error);
            // Bound concurrent decoders; assigning the same image to several slots schedules it once.
            foreach (string path in pendingSources)
            {
                if (activeLoads.Count >= 2) break;
                if (activeLoads.ContainsKey(path)) continue;
                try { activeLoads.Add(path, new TexturePackingLoad(path)); }
                catch (Exception exception)
                {
                    failures.AppendLine(CouldNotRead(path, exception, null));
                    completed.Add(path);
                }
            }
            foreach (var entry in activeLoads)
            {
                try
                {
                    if (!entry.Value.TryComplete(out var image)) continue;
                    AddSource(entry.Key, image);
                    loaded[entry.Key].stamp = entry.Value.Stamp;
                    completed.Add(entry.Key);
                }
                catch (Exception exception)
                {
                    failures.AppendLine(CouldNotRead(entry.Key, exception, entry.Value.Stamp));
                    completed.Add(entry.Key);
                }
            }
            foreach (string path in completed)
            {
                if (activeLoads.TryGetValue(path, out var load)) load.Dispose();
                activeLoads.Remove(path);
                pendingSources.Remove(path);
            }
            error = failures.ToString();
            if (completed.Count > 0) Repaint();
        }

        // A file that is not read holds no picture: one read before it changed would be saved for the new one.
        private string CouldNotRead(string path, Exception exception, (long length, DateTime written)? stamp)
        {
            unread[path] = new Unread { why = exception.Message, stamp = stamp };
            DropSource(path);
            changedNote = "";
            return path + ": " + exception.Message;
        }

        private void DropSource(string path)
        {
            if (!loaded.TryGetValue(path, out var source)) return;
            DestroyImmediate(source.thumbnail);
            loaded.Remove(path);
        }

        private void LookAtDisk()
        {
            if (!shown || Saving || diskLook != null) return;
            var files = FilesAsRead(true);
            if (files.Count == 0) return;
            var look = diskLook = new DiskLook();
            Task.Run(() =>
            {
                try { look.changed = ChangedOnDisk(files); }
                finally { look.done = true; }
            }, CancellationToken.None);
        }

        private void EndDiskLook()
        {
            if (diskLook == null || !diskLook.done) return;
            var changed = diskLook.changed;
            diskLook = null;
            if (changed == null || Saving) return;
            // A slot emptied or filled anew meanwhile wants its file no more, or reads it already.
            changed.RemoveAll(path => pendingSources.Contains(path) || (!loaded.ContainsKey(path) && !unread.ContainsKey(path)));
            if (changed.Count == 0) return;
            ReadAgain(changed);
            Repaint();
        }

        // Every image's file as it was when it was read, and with "failed" those that could not be read.
        private Dictionary<string, (long length, DateTime written)?> FilesAsRead(bool failed)
        {
            var files = new Dictionary<string, (long length, DateTime written)?>();
            foreach (var entry in loaded)
                if (entry.Value.stamp != null) files.Add(entry.Key, entry.Value.stamp);
            if (failed)
                foreach (var entry in unread) files[entry.Key] = entry.Value.stamp;
            return files;
        }

        // Touches no Unity object: a look at the files may run on a worker. A file that is gone keeps what was read of
        // it: a program that saves by a swap has none for a moment.
        private static List<string> ChangedOnDisk(Dictionary<string, (long length, DateTime written)?> files)
        {
            var changed = new List<string>();
            foreach (var file in files)
            {
                try
                {
                    var now = TexturePackingLoad.StampOf(file.Key);
                    if (now != null && now != file.Value) changed.Add(file.Key);
                }
                catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
                {
                    // A file that cannot be looked at now is not known to be another one.
                }
            }
            return changed;
        }

        private void ReadAgain(List<string> paths)
        {
            foreach (string path in paths)
            {
                unread.Remove(path);
                pendingSources.Add(path);
            }
            var left = new System.Text.StringBuilder();
            foreach (var entry in unread) left.AppendLine(entry.Key + ": " + entry.Value.why);
            error = left.ToString();
            status = "";
            ClearPreviews();
            changedNote = FileNames(paths) + " changed on disk: read again.";
        }

        private static string FileNames(List<string> paths)
        {
            var names = new List<string>();
            foreach (string path in paths) names.Add(Path.GetFileName(path));
            return string.Join(", ", names);
        }

        private void SaveAfterReading()
        {
            var outputs = saveNext;
            string note = changedNote;
            RunAction(() => SaveOutputs(outputs));
            saveNext = null;
            changedNote = note;
            // Refused: with no export under way nothing else would take up a selection that waited for it.
            if (saveTask == null) FollowPendingSelection();
            Repaint();
        }

        private void CancelLoads()
        {
            foreach (var load in activeLoads.Values) load.Dispose();
            activeLoads.Clear();
            pendingSources.Clear();
            saveNext = null;
        }

        private void AddSource(string path, TexturePackingImage image)
        {
            // Retain only a small GPU thumbnail; packing uses the original CPU pixels.
            int w = Math.Min(image.Width, 128), h = Math.Min(image.Height, 128);
            var pixels = new Color32[w * h];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++) pixels[y * w + x] = image.Sample(x, y, w, h);
            var thumbnail = MakeTexture(new TexturePackingImage(w, h, pixels));
            DropSource(path);
            unread.Remove(path);
            loaded.Add(path, new LoadedSource { image = image, thumbnail = thumbnail });
            foreach (var output in Outputs)
                foreach (var slot in output.slots)
                    if (slot.path == path) ChooseAlphaSource(slot, image);
        }

        private void ReloadSources()
        {
            error = "";
            status = "";
            changedNote = "";
            CancelLoads();
            ClearPreviews();
            foreach (var source in loaded.Values) DestroyImmediate(source.thumbnail);
            loaded.Clear();
            unread.Clear();
            foreach (var output in Outputs)
            {
                if (!string.IsNullOrEmpty(output.rgb.path)) LoadSource(output.rgb.path);
                foreach (var slot in output.slots)
                    if (!string.IsNullOrEmpty(slot.path)) LoadSource(slot.path);
            }
        }

        private void PruneSources()
        {
            var used = new HashSet<string>();
            foreach (var output in Outputs)
            {
                used.Add(output.rgb.path);
                foreach (var slot in output.slots) used.Add(slot.path);
            }
            var remove = new List<string>();
            foreach (var entry in loaded)
                if (!used.Contains(entry.Key)) { DestroyImmediate(entry.Value.thumbnail); remove.Add(entry.Key); }
            foreach (string path in remove) loaded.Remove(path);
            remove.Clear();
            foreach (string path in unread.Keys)
                if (!used.Contains(path)) remove.Add(path);
            foreach (string path in remove) unread.Remove(path);
            pendingSources.RemoveWhere(path => !used.Contains(path));
            remove.Clear();
            foreach (var entry in activeLoads)
                if (!used.Contains(entry.Key)) { entry.Value.Dispose(); remove.Add(entry.Key); }
            foreach (string path in remove) activeLoads.Remove(path);
        }

        private static bool HasInput(Output output)
        {
            if (!output.split && !string.IsNullOrEmpty(output.rgb.path)) return true;
            for (int i = output.split ? 0 : 3; i < 4; i++)
                if (!string.IsNullOrEmpty(output.slots[i].path)) return true;
            return false;
        }

        private TexturePackingImage Source(Slot slot)
        {
            if (string.IsNullOrEmpty(slot.path)) return null;
            if (!loaded.TryGetValue(slot.path, out var value))
                throw new InvalidOperationException(Path.GetFileName(slot.path) + (unread.TryGetValue(slot.path, out var failure)
                    ? " could not be read: put it back, or drop another image. " + failure.why
                    : " is not read yet: press Read Files Again."));
            return value.image;
        }

        private TexturePackingImage Build(Output output, int width, int height)
        {
            return PrepareBuild(output, width, height)(CancellationToken.None);
        }

        private Func<CancellationToken, TexturePackingImage> PrepareBuild(Output output, int width, int height)
        {
            var sources = new TexturePackingImage[4];
            var channels = new int[4];
            var defaults = new byte[4];
            for (int i = 0; i < 4; i++)
            {
                defaults[i] = (byte)output.slots[i].constant;
                channels[i] = output.slots[i].channel;
                if (output != normal && (output.split || i == 3)) sources[i] = Source(output.slots[i]);
            }
            TexturePackingImage rgb = output.split ? null : Source(output.rgb);
            bool sourceAlpha = !output.split && output.sourceAlpha;
            return cancellation => TexturePackingImage.Compose(width, height, rgb,
                sources, channels, defaults, sourceAlpha, cancellation);
        }

        private void BuildPreview(Output output)
        {
            int w = Sizes[widthIndex], h = Sizes[heightIndex];
            float scale = Math.Min(1f, 256f / Math.Max(w, h));
            var image = Build(output, Mathf.RoundToInt(w * scale), Mathf.RoundToInt(h * scale));
            var next = MakeTexture(image, output != albedo);
            if (previews.TryGetValue(output, out var previous)) DestroyImmediate(previous);
            previews[output] = next;
            previewMade = output;
        }

        private static Texture2D MakeTexture(TexturePackingImage image, bool linear = true)
        {
            var texture = new Texture2D(image.Width, image.Height, TextureFormat.RGBA32, false, linear)
            { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                texture.SetPixels32(image.Pixels);
                texture.Apply(false, true);
                return texture;
            }
            catch { DestroyImmediate(texture); throw; }
        }

        private void ClearPreviews()
        {
            foreach (var texture in previews.Values) DestroyImmediate(texture);
            previews.Clear();
            previewMade = null;
        }

        private string FileName(Output output)
        {
            string name = textureName.Trim();
            if (prefix && !name.StartsWith("T_", StringComparison.OrdinalIgnoreCase)) name = "T_" + name;
            return name + Suffixes[output.suffix] + ".tga";
        }

        private void SaveEnabled()
        {
            var outputs = new List<Output>();
            foreach (var output in Outputs)
                if (output.enabled) outputs.Add(output);
            RunAction(() => SaveOutputs(outputs));
        }

        private void SaveOutputs(IList<Output> outputs)
        {
            if (saveTask != null) throw new InvalidOperationException("An export is already running.");
            if (SourcesLoading()) throw new InvalidOperationException("The images are still being read: save once they are.");
            if (string.IsNullOrWhiteSpace(textureName) || textureName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                textureName.Trim() == "." || textureName.Trim() == "..")
                throw new InvalidOperationException("Enter a base name that can be a file's name, without a folder.");
            if (!Directory.Exists(outputFolder)) throw new DirectoryNotFoundException("The output folder is not there: choose another one. " + outputFolder);
            // An image painted over since it was read is read again first, and the save goes on from there.
            var changed = ChangedOnDisk(FilesAsRead(saveNext == null));
            if (changed.Count > 0)
            {
                if (saveNext != null)
                    throw new IOException(FileNames(changed) + " changed again while it was read: save once the program that writes it is done.");
                ReadAgain(changed);
                saveNext = new List<Output>(outputs);
                return;
            }
            string resolvedFolder = TexturePackingFiles.ResolveDirectory(outputFolder);
            var comparison = TexturePackingFiles.ComparisonForDirectory(resolvedFolder);
            var comparer = comparison == StringComparison.Ordinal ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
            var paths = new HashSet<string>(comparer);
            var sourcePaths = new HashSet<string>(comparer);
            foreach (string sourcePath in loaded.Keys) sourcePaths.Add(TexturePackingFiles.ResolveExistingFile(sourcePath));
            var requests = new List<SaveRequest>();
            foreach (var output in outputs)
            {
                if (!HasInput(output)) throw new InvalidOperationException(NoImage(output));
                string path = Path.Combine(resolvedFolder, FileName(output));
                if (!paths.Add(path))
                    throw new InvalidOperationException(Title(output) + " would be saved as " + FileName(output) + " like another texture: choose another suffix.");
                if (sourcePaths.Contains(TexturePackingFiles.ResolveExistingFile(path)))
                    throw new InvalidOperationException(Title(output) + " would replace one of its own images: choose another name or folder. " + path);
                // Validate every referenced source before writing any output.
                if (!output.split) Source(output.rgb);
                for (int i = output.split ? 0 : 3; i < 4; i++)
                    if (output != normal) Source(output.slots[i]);
                // Asked of the folder as the user has it: one linked into Assets from elsewhere is an asset by that name alone.
                string assetPath = AssetPathWithComparison(Path.Combine(outputFolder, FileName(output)), comparison);
                ValidateImportablePath(assetPath);
                var existing = new FileInfo(path);
                requests.Add(new SaveRequest { path = path, assetPath = assetPath, build = PrepareBuild(output, Sizes[widthIndex], Sizes[heightIndex]),
                    isNormal = output == normal, isAlbedo = output == albedo, existed = existing.Exists,
                    metaExisted = File.Exists(path + ".meta"),
                    length = existing.Exists ? existing.Length : 0, modified = existing.Exists ? existing.LastWriteTimeUtc : default });
            }
            saveCancellation = new CancellationTokenSource();
            var token = saveCancellation.Token;
            snapshotPending = true;
            saveTask = Task.Run(() => SnapshotOutputs(requests, token), token);
            SubscribeSave(TickSave);
        }

        private static List<SaveRequest> SnapshotOutputs(List<SaveRequest> requests, CancellationToken token)
        {
            foreach (var request in requests)
            {
                token.ThrowIfCancellationRequested();
                if (!request.existed) continue;
                request.contentHash = TexturePackingFiles.ContentHash(request.path, token);
                var current = new FileInfo(request.path);
                if (!current.Exists || current.Length != request.length || current.LastWriteTimeUtc != request.modified)
                    throw new IOException("Output changed while preparing overwrite confirmation: " + request.path);
            }
            return requests;
        }

        private static List<SaveRequest> StageOutputs(List<SaveRequest> requests, CancellationToken token)
        {
            try
            {
                foreach (var request in requests)
                {
                    token.ThrowIfCancellationRequested();
                    var image = request.build(token);
                    request.staged = TexturePackingFiles.Stage(request.path, stream => image.WriteTgaRle(stream, token));
                    request.build = null;
                }
                // Verify destination content on the worker, retaining read leases through the short installation phase.
                foreach (var request in requests)
                {
                    request.pending = new TexturePackingFiles.PendingFile(request.staged, request.path,
                        request.existed, request.length, request.modified, request.contentHash);
                    request.pending.VerifyContent(token);
                }
                token.ThrowIfCancellationRequested();
                return requests;
            }
            catch
            {
                DiscardRequests(requests);
                throw;
            }
        }

        private void TickSave()
        {
            if (saveTask == null) return;
            if (importTask != null && !importTask.IsCompleted) return;
            if (!saveTask.IsCompleted)
            {
                return;
            }
            var finished = saveTask;
            bool continuing = false;
            try
            {
                if (importTask == null)
                {
                    var requests = finished.GetAwaiter().GetResult();
                    if (snapshotPending)
                    {
                        saveCancellation.Token.ThrowIfCancellationRequested();
                        var overwrite = new List<string>();
                        foreach (var request in requests)
                            if (request.existed) overwrite.Add(Path.GetFileName(request.path));
                        if (overwrite.Count > 0 && !UiDialogs.Ask("Overwrite Textures",
                            "These files are already in " + Path.GetDirectoryName(requests[0].path) + " and are replaced. Undo does not bring them back.\n\n" +
                            string.Join("\n", overwrite), "Overwrite", "Cancel"))
                            throw new OperationCanceledException();
                        snapshotPending = false;
                        var token = saveCancellation.Token;
                        saveTask = Task.Run(() => StageOutputs(requests, token), token);
                        continuing = true;
                        Repaint();
                        return;
                    }
                    try
                    {
                        saveCancellation.Token.ThrowIfCancellationRequested();
                        importTask = CommitOutputs(requests);
                    }
                    catch { DiscardRequests(requests); throw; }
                    committedRequests = requests;
                    Repaint();
                    return;
                }
                importTask.GetAwaiter().GetResult();
                status = "Saved " + (committedRequests.Count == 1 ? "1 texture" : committedRequests.Count + " textures") +
                    " to " + Path.GetDirectoryName(committedRequests[0].path);
            }
            catch (OperationCanceledException)
            {
                status = "Cancelled: no file was changed.";
                cancelled = true;
                UvProgress.NoteCutShort();
            }
            catch (Exception exception)
            {
                error = exception.Message;
                UvProgress.NoteCutShort();
                UvtLog.Error("Texture packer: " + exception.Message);
            }
            finally
            {
                if (!continuing && (committedRequests == null || (importTask != null && importTask.IsCompleted)))
                {
                    saveTask = null;
                    snapshotPending = false;
                    importTask = null;
                    committedRequests = null;
                    UnsubscribeSave(TickSave);
                    saveCancellation.Dispose();
                    saveCancellation = null;
                    FollowPendingSelection();
                    Repaint();
                }
            }
        }

        private static Task CommitOutputs(List<SaveRequest> requests)
        {
            var files = new List<TexturePackingFiles.PendingFile>();
            foreach (var request in requests)
                files.Add(request.pending);
            var imports = new List<TexturePackingImports.Input>();
            foreach (var request in requests)
            {
                string assetPath = request.assetPath;
                if (assetPath != null) imports.Add(new TexturePackingImports.Input
                    { path = assetPath, normal = request.isNormal, albedo = request.isAlbedo });
            }
            return TexturePackingImports.Schedule(imports.ToArray(), new TexturePackingImports.Transaction
            {
                install = () => TexturePackingFiles.InstallBatchUnverified(files),
                verify = () => TexturePackingFiles.VerifyInstalledBatch(files),
                prepareRollback = () => TexturePackingFiles.PrepareRollbackBatch(files),
                rollback = () => TexturePackingFiles.RollbackBatch(files),
                restoreImports = () => RestoreImports(requests),
                complete = success =>
                {
                    try
                    {
                        if (success)
                        {
                            TexturePackingFiles.CompleteBatch(files);
                            foreach (var request in requests)
                            {
                                request.staged = null;
                                UvtLog.Info("Saved texture: " + request.path);
                            }
                        }
                    }
                    finally { DiscardRequests(requests); }
                }
            });
        }

        private static void RestoreImports(List<SaveRequest> requests)
        {
            var failures = new List<Exception>();
            using (new AssetDatabase.AssetEditingScope())
            {
                foreach (var request in requests)
                {
                    if (request.assetPath == null) continue;
                    try
                    {
                        if (File.Exists(request.path)) AssetDatabase.ImportAsset(request.assetPath);
                        else if (!request.existed && !request.metaExisted && File.Exists(request.path + ".meta"))
                        {
                            // DeleteAsset ignores orphan metadata when the data file is already absent.
                            // A same-scope placeholder makes Unity remove both without importing it.
                            using (var placeholder = new FileStream(request.path, FileMode.CreateNew,
                                FileAccess.Write, FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.DeleteOnClose))
                            {
                                placeholder.SetLength(0);
                                if (!AssetDatabase.DeleteAsset(request.assetPath))
                                    throw new IOException("Could not remove rolled-back asset metadata: " + request.assetPath);
                            }
                        }
                    }
                    catch (Exception exception) { failures.Add(exception); }
                }
            }
            if (failures.Count > 0) throw new AggregateException("Rollback asset reconciliation failed.", failures);
        }

        private static void DiscardRequests(List<SaveRequest> requests)
        {
            var failures = new List<Exception>();
            foreach (var request in requests)
            {
                try { request.pending?.Dispose(); TexturePackingFiles.Discard(request.staged); }
                catch (Exception exception) { failures.Add(exception); }
            }
            if (failures.Count > 0) throw new AggregateException("Some texture temporary files could not be removed.", failures);
        }

        private void CancelSaveOnClose()
        {
            if (saveTask == null) return;
            var cancellation = saveCancellation;
            if (importTask != null)
            {
                // Files have committed. The independent importer queue owns their finalization.
                _ = importTask.ContinueWith(task => { _ = task.Exception; }, TaskScheduler.Default);
                importTask = null;
                committedRequests = null;
                saveTask = null;
                saveCancellation = null;
                cancellation.Dispose();
                return;
            }
            cancellation.Cancel();
            _ = saveTask.ContinueWith(task =>
            {
                try
                {
                    if (task.Status == TaskStatus.RanToCompletion) DiscardRequests(task.Result);
                    else _ = task.Exception;
                }
                // Observe cleanup failures too; never leave a faulted, discarded continuation.
                catch (Exception exception) { UvtLog.Warn("Texture packer cleanup: " + exception); }
                finally { cancellation.Dispose(); }
            }, TaskScheduler.Default);
            saveTask = null;
            saveCancellation = null;
        }

        private static void ValidateAssetDestination(string path)
        {
            ValidateImportablePath(AssetPath(path));
        }

        private static void ValidateImportablePath(string assetPath)
        {
            if (assetPath == null) return;
            foreach (string segment in assetPath.Split('/'))
                if (segment.StartsWith(".", StringComparison.Ordinal) || segment.EndsWith("~", StringComparison.Ordinal))
                    throw new InvalidOperationException("Unity ignores this output folder; choose an importable folder: " + assetPath);
        }

        private static string AssetPath(string path)
        {
            return AssetPathWithComparison(path, TexturePackingFiles.ComparisonForDirectory(Path.GetDirectoryName(Path.GetFullPath(path))));
        }

        // A file's place in the project, by the name it is given or by the folder that name leads to; null outside the project.
        private static string AssetPathWithComparison(string path, StringComparison comparison)
        {
            path = Path.GetFullPath(path);
            return PathInAssets(path, Path.GetFullPath(Application.dataPath), comparison) ??
                PathInAssets(Path.Combine(TexturePackingFiles.ResolveDirectory(Path.GetDirectoryName(path)), Path.GetFileName(path)),
                    TexturePackingFiles.ResolveDirectory(Application.dataPath), comparison);
        }

        private static string PathInAssets(string path, string assets, StringComparison comparison)
        {
            assets = assets.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return path.StartsWith(assets, comparison) ?
                "Assets/" + path.Substring(assets.Length).Replace('\\', '/') : null;
        }

        private void RunAction(Action action)
        {
            error = "";
            status = "";
            changedNote = "";
            cancelled = false;
            try { action(); }
            catch (Exception exception)
            {
                error = exception.Message;
                UvtLog.Error("Texture packer: " + exception.Message);
            }
        }
    }
}
