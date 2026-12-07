using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    // Owned by the active Mesh Lab texture packing tab.
    internal sealed class TextureChannelPackerPanel : ScriptableObject
    {
        internal Action RequestRepaint { private get; set; }
        private void Repaint() => RequestRepaint?.Invoke();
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
        }

        [SerializeField] private Output albedo = new Output { suffix = 0 };
        [SerializeField] private Output mrca = new Output { suffix = 2, split = true };
        [SerializeField] private Output normal = new Output { suffix = 1 };
        [SerializeField] private string textureName = "Texture";
        [SerializeField] private string outputFolder = "";
        [SerializeField] private bool prefix = true;
        [SerializeField] private bool followFbx = true;
        [SerializeField] private int widthIndex = 4;
        [SerializeField] private int heightIndex = 4;
        [SerializeField] private bool square = true;
        private readonly Dictionary<string, LoadedSource> loaded = new Dictionary<string, LoadedSource>();
        private readonly Dictionary<Output, Texture2D> previews = new Dictionary<Output, Texture2D>();
        private readonly HashSet<string> pendingSources = new HashSet<string>();
        private readonly Dictionary<string, TexturePackingLoad> activeLoads = new Dictionary<string, TexturePackingLoad>();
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
                if (back) OnSelectionChanged();
            }
        }

        private void OnSelectionChanged()
        {
            if (!followFbx || !shown) return;
            if (saveTask != null) { selectionPending = true; return; }
            string path = AssetDatabase.GetAssetPath(Selection.activeObject);
            if (string.IsNullOrEmpty(path) && Selection.activeGameObject != null)
            {
                var source = PrefabUtility.GetCorrespondingObjectFromSource(Selection.activeGameObject);
                path = AssetDatabase.GetAssetPath(source);
            }
            if (!string.Equals(Path.GetExtension(path), ".fbx", StringComparison.OrdinalIgnoreCase)) return;
            textureName = ModelBaseName(path);
            outputFolder = Path.GetDirectoryName(Path.GetFullPath(path));
            Repaint();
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
        internal bool Working => saveTask != null || SourcesLoading();

        /// <summary>Where the work is, in a few words.</summary>
        internal string WorkWords
        {
            get
            {
                if (saveTask == null) return SourcesLoading() ? $"Loading sources: {pendingSources.Count} left" : null;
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
            else CancelLoads();
            Repaint();
        }

        internal void DrawContent() => UiColumns.Draw(ColumnsKey, ref scroll, DrawSettingsColumn, DrawTextures);

        // The left column: where the textures go and how large, then the one action of the tab.
        private void DrawSettingsColumn()
        {
            UiStatus.Note("Drop PNG, JPG, TGA, PSD or TIFF files into a slot, from the Project window or from Explorer / Finder. " +
                "Sources stay on disk and are never copied into the project; an image is resized whole, never cropped.");
            using (new EditorGUI.DisabledScope(saveTask != null))
                UiSection.Draw("Output", DrawSettings);
            UiSection.Gap();
            if (!string.IsNullOrEmpty(error)) UiStatus.Message(UiState.Error, error.TrimEnd());
            if (!string.IsNullOrEmpty(status)) UiStatus.Message(cancelled ? UiState.Skipped : UiState.Ok, status);
            if (UiActions.Primary("Save Enabled Textures", "Writes every enabled texture as a TGA (RLE) file in the output folder.", SaveBlockedBy()))
                SaveEnabled();
        }

        // What the user has to do before Save, as the button says under itself; null when it can run.
        private string SaveBlockedBy()
        {
            if (saveTask != null) return "An export is running: its progress and Cancel are at the bottom of the window.";
            if (SourcesLoading()) return "The sources are still loading.";
            return albedo.enabled || mrca.enabled || normal.enabled ? null : "Enable a texture: drop a source into one of its slots.";
        }

        private void DrawSettings()
        {
            EditorGUI.BeginChangeCheck();
            followFbx = UiFields.Check("Follow Selected FBX", "The base name and the folder are taken from the FBX selected in the Project window or the scene.", followFbx);
            if (EditorGUI.EndChangeCheck() && followFbx) OnSelectionChanged();
            textureName = UiFields.Text("Base Name", "The files are named after it: the prefix, this name, the texture's suffix.", textureName);
            prefix = UiFields.Check("T_ Prefix", "Puts T_ in front of the base name unless it is there already.", prefix);
            outputFolder = UiFields.Text("Folder", "Where the TGA files are written. Inside Assets they are imported with their settings.", outputFolder);
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.FlexibleSpace();
                if (UiActions.Row("Browse…", "Choose the output folder.", UiTheme.RowWideButtonWidth))
                {
                    string folder = EditorUtility.OpenFolderPanel("Output folder", outputFolder, "");
                    if (!string.IsNullOrEmpty(folder)) outputFolder = folder;
                }
            }
            EditorGUI.BeginChangeCheck();
            widthIndex = UiFields.Popup("Width", "The saved textures' width in pixels.", widthIndex, SizeLabels);
            square = UiFields.Check("Square", "The height follows the width.", square);
            if (square) heightIndex = widthIndex;
            else heightIndex = UiFields.Popup("Height", "The saved textures' height in pixels.", heightIndex, SizeLabels);
            if (EditorGUI.EndChangeCheck()) ClearPreviews();
            if (UiActions.Button("Reload Source Files", "Reads every source again from disk: after a file was repainted outside Unity."))
                ReloadSources();
        }

        // The right pane: the three textures, side by side in as many columns as the pane holds.
        // Stacked under the settings the whole tab scrolls; beside them the pane scrolls on its own, up and down
        // only, for a pane too narrow for the three side by side.
        private void DrawTextures()
        {
            bool own = !UiColumns.ResultStacked;
            if (own)
                texturesScroll = EditorGUILayout.BeginScrollView(texturesScroll, false, false, GUIStyle.none, GUI.skin.verticalScrollbar, GUIStyle.none);
            using (new EditorGUI.DisabledScope(saveTask != null))
                UiFlow.Fields(UiColumns.ResultWidth,
                    () => DrawOutput(albedo, "Albedo", false),
                    () => DrawOutput(mrca, "MRCA", false),
                    () => DrawOutput(normal, "Normal", true));
            if (own) EditorGUILayout.EndScrollView();
        }

        private void DrawOutput(Output output, string title, bool isNormal)
        {
            UiSection.Draw(title, () =>
            {
                output.enabled = UiFields.Check("Save", "Save Enabled Textures writes this texture.", output.enabled);
                output.suffix = UiFields.Popup("Suffix", "What ends the file's name.", output.suffix, Suffixes);
                UiStatus.Note(FileName(output));
                EditorGUI.BeginChangeCheck();
                if (!isNormal)
                    output.split = UiFields.Popup("RGB Input", "One image for the three colour channels, or a channel of an image for each.",
                        output.split ? 1 : 0, RgbInputs) == 1;
                if (EditorGUI.EndChangeCheck()) ClearPreviews();
                if (isNormal || !output.split)
                {
                    DrawSlot(output, output.rgb, "RGB", "The image whose red, green and blue are the texture's.", false);
                    EditorGUI.BeginChangeCheck();
                    output.sourceAlpha = UiFields.Check("Alpha From RGB Image", "The RGB image's own alpha is the texture's, unless the A slot overrides it.", output.sourceAlpha);
                    if (EditorGUI.EndChangeCheck()) ClearPreviews();
                }
                else
                {
                    DrawSlot(output, output.slots[0], "R", "What the red channel is taken from.", true);
                    DrawSlot(output, output.slots[1], "G", "What the green channel is taken from.", true);
                    DrawSlot(output, output.slots[2], "B", "What the blue channel is taken from.", true);
                }
                if (!isNormal) DrawSlot(output, output.slots[3], "A", "What the alpha channel is taken from: it overrides the RGB image's alpha.", true);
                string loading = SourcesLoading() ? "The sources are still loading." : null;
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (UiActions.Button("Preview", "Builds this texture small and shows it here.", UiRole.Neutral, loading))
                        RunAction(() => BuildPreview(output));
                    if (UiActions.Button("Save", "Writes this texture alone as a TGA (RLE) file.", UiRole.Neutral,
                        loading ?? (HasInput(output) ? null : "Drop a source into one of its slots first.")))
                        RunAction(() => SaveOutputs(new[] { output }));
                }
                if (previews.TryGetValue(output, out var preview))
                {
                    Rect rect = GUILayoutUtility.GetRect(UiTheme.PreviewSize, UiTheme.PreviewSize, GUILayout.ExpandWidth(true));
                    EditorGUI.DrawTextureTransparent(rect, preview, ScaleMode.ScaleToFit);
                }
            });
            UiSection.Gap();
        }

        // A slot: what it feeds, the source's thumbnail (the drop target), its name and size, and for a single channel
        // which channel of the source it reads, or the constant it holds without one.
        private void DrawSlot(Output output, Slot slot, string label, string tooltip, bool scalar)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                UiFields.Label(label, tooltip, UiTheme.SmallLabelWidth);
                Rect rect = GUILayoutUtility.GetRect(UiTheme.ThumbnailSize, UiTheme.ThumbnailSize,
                    GUILayout.Width(UiTheme.ThumbnailSize), GUILayout.Height(UiTheme.ThumbnailSize));
                bool has = !string.IsNullOrEmpty(slot.path);
                bool dragged = GUI.enabled && DragAndDrop.paths.Length > 0 && rect.Contains(Event.current.mousePosition);
                EditorGUI.DrawRect(rect, dragged ? UiTheme.DropZoneHover : UiTheme.DropZone);
                if (loaded.TryGetValue(slot.path, out var source))
                    EditorGUI.DrawTextureTransparent(rect, source.thumbnail, ScaleMode.ScaleToFit);
                else if (!has) GUI.Label(rect, new GUIContent("Drop", "Drop a texture file here."), DropStyle);
                HandleDrop(rect, output, slot);
                using (new EditorGUILayout.VerticalScope())
                {
                    EditorGUILayout.LabelField(new GUIContent(has ? Path.GetFileName(slot.path) : "Drop a texture here", slot.path));
                    if (source != null) UiStatus.Note(source.image.Width + " × " + source.image.Height);
                    else if (pendingSources.Contains(slot.path)) UiStatus.Note("Loading…");
                    if (scalar)
                    {
                        EditorGUI.BeginChangeCheck();
                        using (new EditorGUILayout.HorizontalScope())
                        {
                            if (has)
                            {
                                UiFields.Label("Reads", "The channel of the source this slot reads.", UiTheme.SmallLabelWidth);
                                slot.channel = EditorGUILayout.Popup(slot.channel, Channels, GUILayout.Width(UiTheme.SmallLabelWidth));
                                GUILayout.FlexibleSpace();
                            }
                            else
                            {
                                UiFields.Label("Value", "Without a source the channel is this value everywhere, 0 to 255.", UiTheme.SmallLabelWidth);
                                slot.constant = EditorGUILayout.IntSlider(slot.constant, 0, 255);
                            }
                        }
                        if (EditorGUI.EndChangeCheck()) ClearPreviews();
                    }
                }
                if (UiActions.Row("…", "Choose a source file (PNG / JPG / TGA / PSD / TIFF).", UiTheme.RowIconButtonWidth))
                {
                    string path = EditorUtility.OpenFilePanel("Source texture (PNG / JPG / TGA / PSD / TIFF)", "", "");
                    if (!string.IsNullOrEmpty(path)) Assign(output, slot, path);
                }
                if (UiActions.Row("×", "Empty the slot.", UiTheme.RowIconButtonWidth, UiRole.Neutral, has ? null : "The slot is empty."))
                {
                    slot.path = "";
                    ClearPreviews();
                    PruneSources();
                }
            }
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
            if (pendingSources.Count == 0) return;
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
                    failures.Append(path).Append(": ").AppendLine(exception.Message);
                    completed.Add(path);
                }
            }
            foreach (var entry in activeLoads)
            {
                try
                {
                    if (!entry.Value.TryComplete(out var image)) continue;
                    AddSource(entry.Key, image);
                    completed.Add(entry.Key);
                }
                catch (Exception exception)
                {
                    failures.Append(entry.Key).Append(": ").AppendLine(exception.Message);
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

        private void CancelLoads()
        {
            foreach (var load in activeLoads.Values) load.Dispose();
            activeLoads.Clear();
            pendingSources.Clear();
        }

        private void AddSource(string path, TexturePackingImage image)
        {
            // Retain only a small GPU thumbnail; packing uses the original CPU pixels.
            int w = Math.Min(image.Width, 128), h = Math.Min(image.Height, 128);
            var pixels = new Color32[w * h];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++) pixels[y * w + x] = image.Sample(x, y, w, h);
            var thumbnail = MakeTexture(new TexturePackingImage(w, h, pixels));
            loaded.Add(path, new LoadedSource { image = image, thumbnail = thumbnail });
        }

        private void ReloadSources()
        {
            error = "";
            status = "";
            CancelLoads();
            ClearPreviews();
            foreach (var source in loaded.Values) DestroyImmediate(source.thumbnail);
            loaded.Clear();
            foreach (var output in new[] { albedo, mrca, normal })
            {
                if (!string.IsNullOrEmpty(output.rgb.path)) LoadSource(output.rgb.path);
                foreach (var slot in output.slots)
                    if (!string.IsNullOrEmpty(slot.path)) LoadSource(slot.path);
            }
        }

        private void PruneSources()
        {
            var used = new HashSet<string>();
            foreach (var output in new[] { albedo, mrca, normal })
            {
                used.Add(output.rgb.path);
                foreach (var slot in output.slots) used.Add(slot.path);
            }
            var remove = new List<string>();
            foreach (var entry in loaded)
                if (!used.Contains(entry.Key)) { DestroyImmediate(entry.Value.thumbnail); remove.Add(entry.Key); }
            foreach (string path in remove) loaded.Remove(path);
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
                throw new InvalidOperationException("Source unavailable; reload or replace it: " + slot.path);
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
            foreach (var output in new[] { albedo, mrca, normal })
                if (output.enabled) outputs.Add(output);
            RunAction(() => SaveOutputs(outputs));
        }

        private void SaveOutputs(IList<Output> outputs)
        {
            if (saveTask != null) throw new InvalidOperationException("An export is already running.");
            if (SourcesLoading()) throw new InvalidOperationException("Wait for source loading to finish.");
            if (string.IsNullOrWhiteSpace(textureName) || textureName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                textureName.Trim() == "." || textureName.Trim() == "..")
                throw new InvalidOperationException("Enter a valid texture base name without a path.");
            if (!Directory.Exists(outputFolder)) throw new DirectoryNotFoundException("Choose an existing output folder.");
            string resolvedFolder = TexturePackingFiles.ResolveDirectory(outputFolder);
            var comparison = TexturePackingFiles.ComparisonForDirectory(resolvedFolder);
            var comparer = comparison == StringComparison.Ordinal ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
            var paths = new HashSet<string>(comparer);
            var sourcePaths = new HashSet<string>(comparer);
            foreach (string sourcePath in loaded.Keys) sourcePaths.Add(TexturePackingFiles.ResolveExistingFile(sourcePath));
            var requests = new List<SaveRequest>();
            foreach (var output in outputs)
            {
                if (!HasInput(output)) throw new InvalidOperationException("An enabled texture has no source images.");
                string path = Path.Combine(resolvedFolder, FileName(output));
                if (!paths.Add(path)) throw new InvalidOperationException("Choose distinct suffixes for each output.");
                if (sourcePaths.Contains(TexturePackingFiles.ResolveExistingFile(path)))
                    throw new InvalidOperationException("An output would overwrite a source texture: " + path);
                // Validate every referenced source before writing any output.
                if (!output.split) Source(output.rgb);
                for (int i = output.split ? 0 : 3; i < 4; i++)
                    if (output != normal) Source(output.slots[i]);
                string assetPath = AssetPathWithComparison(path, comparison);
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
                        if (overwrite.Count > 0 && !EditorUtility.DisplayDialog("Overwrite textures?",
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
                status = "Saved " + committedRequests.Count + " texture(s) to " + Path.GetDirectoryName(committedRequests[0].path);
            }
            catch (OperationCanceledException) { status = "Export cancelled; outputs were not changed."; cancelled = true; }
            catch (Exception exception)
            {
                error = exception.Message;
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
                    if (selectionPending) { selectionPending = false; OnSelectionChanged(); }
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

        private static string AssetPathWithComparison(string path, StringComparison comparison)
        {
            path = Path.Combine(TexturePackingFiles.ResolveDirectory(Path.GetDirectoryName(Path.GetFullPath(path))), Path.GetFileName(path));
            string assets = TexturePackingFiles.ResolveDirectory(Application.dataPath).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return path.StartsWith(assets, comparison) ?
                "Assets/" + path.Substring(assets.Length).Replace('\\', '/') : null;
        }

        private void RunAction(Action action)
        {
            error = "";
            status = "";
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
