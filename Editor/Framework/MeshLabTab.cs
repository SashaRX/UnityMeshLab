// MeshLabTab.cs — the base of a Mesh Lab tab.
//
// IUvTool asks every tab for thirteen members; most tabs leave half of them empty
// and each kept its own copy of the rest (the context, Repaint, Later, the window
// preferences, the busy gate). A tab that derives from MeshLabTab names itself
// (and declares its libraries with [MeshLabTool], as every tab does),
// draws, and overrides only what it uses. IUvTool is unchanged: the hub does not
// tell an old tab from a new one, so tabs move here one at a time.
using System;
using System.Collections.Generic;
using UnityEditor;

namespace SashaRX.UnityMeshLab
{
    internal abstract class MeshLabTab : IUvTool, IUvToolBusy, IUvToolBackground, IUvToolOwnWork
    {
        readonly List<Action> whenIdle = new List<Action>();
        UiJob job;

        // ── Identity ──
        public abstract string ToolName { get; }
        public abstract string ToolId { get; }
        public abstract int ToolOrder { get; }

        /// <summary>The hub's shared state; set while the tab is active.</summary>
        protected UvToolContext Context { get; private set; }
        protected UvCanvasView Canvas { get; private set; }
        /// <summary>Between <see cref="OnActivated"/> and <see cref="OnDeactivating"/>.</summary>
        protected bool IsActive { get; private set; }

        public Action RequestRepaint { protected get; set; }

        // ── Lifecycle ──
        public void OnActivate(UvToolContext ctx, UvCanvasView canvas)
        {
            Context = ctx;
            Canvas = canvas;
            IsActive = true;
            OnActivated();
        }

        public void OnDeactivate()
        {
            if (IsActive) OnDeactivating();
            IsActive = false;
        }

        /// <summary>The tab became the active one: <see cref="Context"/> and <see cref="Canvas"/> are set.</summary>
        protected virtual void OnActivated() { }

        /// <summary>
        /// The tab is being left or the window closes: give back what was changed in the scene and the canvas, and what
        /// only showing the tab needs. Work in flight is not stopped here: it goes on behind the next tab, with what it
        /// needs to end well (its data, its watch over what makes its result stale).
        /// </summary>
        protected virtual void OnDeactivating() { }

        /// <summary>
        /// The window closes: stop the tab's own work (its job is cancelled before this) and let go of what was kept
        /// while the tab was away. Called for every tab, shown or not, after <see cref="OnDeactivating"/> of the shown one.
        /// </summary>
        protected virtual void OnClosing() { }

        public virtual void OnRefresh() { }

        // ── Drawing: override what the tab has ──
        public virtual void OnDrawSidebar() { }
        public virtual void OnDrawToolbarExtra() { }
        public virtual void OnDrawStatusBar() { }
        public virtual void OnDrawCanvasOverlay(UvCanvasView canvas, float cx, float cy, float sz) { }
        public virtual IEnumerable<UvCanvasView.FillModeEntry> GetFillModes() => Array.Empty<UvCanvasView.FillModeEntry>();
        public virtual void OnSceneGUI(SceneView sv) { }

        /// <summary>Asks the window to redraw. Safe before the hub set <see cref="RequestRepaint"/> and after the window closed.</summary>
        protected void Repaint() => RequestRepaint?.Invoke();

        /// <summary>
        /// Runs <paramref name="call"/> after the current GUI event: what a button starts
        /// when it must not run inside the layout pass (a dialog, a scene change, a job). It runs with the editor
        /// in the background too (<see cref="UiLater"/>).
        /// </summary>
        protected void Later(EditorApplication.CallbackFunction call)
        {
            // Named by the method the action is (a lambda by the method it stands in): a hold in the log says which action held.
            string where = ToolName + ": an action (" + ActionName(call) + ")";
            UiLater.Run(() =>
            {
                using (UiHoldMeter.Measure(where)) call();
            });
        }

        /// <summary>"Type.Method" of an action; a lambda's compiler name "&lt;Method&gt;b__0" as the method it stands in.</summary>
        internal static string ActionName(Delegate call)
        {
            var method = call?.Method;
            if (method == null)
                return "?";
            string name = method.Name;
            int from = name.IndexOf('<'), to = name.IndexOf('>');
            if (from >= 0 && to > from + 1)
                name = name.Substring(from + 1, to - from - 1);
            // A lambda that captures stands in a class the compiler made inside the tab's.
            var type = method.DeclaringType;
            while (type != null && type.DeclaringType != null && type.Name.StartsWith("<", StringComparison.Ordinal))
                type = type.DeclaringType;
            return type == null ? name : type.Name + "." + name;
        }

        // ── Window preferences ──

        /// <summary>
        /// The section the tab's interface state is kept under (per project, in
        /// EditorPrefs). A tab that kept preferences before it moved here returns the
        /// name it used, so nothing the user set is lost.
        /// </summary>
        protected virtual string PreferencesSection => ToolId;

        protected T LoadPreferences<T>() where T : class, new() => MeshLabWindowPreferences.Load<T>(PreferencesSection);

        protected void SavePreferences(object value) => MeshLabWindowPreferences.Save(PreferencesSection, value);

        // ── Long work ──

        /// <summary>The tab's job is in flight: the hub keeps the context still meanwhile.</summary>
        public bool Busy => job != null && job.IsRunning;

        /// <summary>
        /// Why the tab cannot start a job now, as a button's <c>blockedBy</c>; null when it can.
        /// </summary>
        protected static string JobBlockedBy => UiJob.BusyReason;

        /// <summary>
        /// Starts the tab's job (see <see cref="UiJob"/>): the window stays live, progress
        /// and Cancel are in the strip at its bottom. False when another job is running.
        /// </summary>
        protected bool Run(UiJob next)
        {
            if (Busy) return false;
            next.Then((outcome, error) => JobEnded(next));
            job = next;
            if (!next.Start())
            {
                job = null;
                return false;
            }
            Repaint();
            return true;
        }

        /// <summary>Asks the tab's job to stop.</summary>
        protected void CancelJob() => job?.Cancel();

        // ── Work behind another tab ──

        /// <summary>
        /// Work of the tab that is no <see cref="UiJob"/> is in flight: a run the tab advances itself from the editor
        /// update. Like a job it goes on when the tab is left, and the hub shows it on the tab. One that ends cancelled or
        /// in an error is told by <see cref="OwnWorkCutShort"/>.
        /// </summary>
        protected virtual bool OwnWork => false;

        /// <summary>The progress of <see cref="OwnWork"/>, 0..1; below 0 while it is not known.</summary>
        protected virtual float OwnWorkProgress => -1f;

        /// <summary>Where <see cref="OwnWork"/> is, in a few words: the hub's strip shows them after the tab's name.</summary>
        protected virtual string OwnWorkWords => null;

        /// <summary>Cancel was asked of <see cref="OwnWork"/> and it has not ended yet.</summary>
        protected virtual bool OwnWorkCancelling => false;

        /// <summary>The strip's Cancel for <see cref="OwnWork"/>: asks the run to stop.</summary>
        protected virtual void CancelOwnWork() { }

        /// <summary>
        /// <see cref="OwnWork"/> ended without its result, cancelled or stopped by an error: a lesson's step that waits for
        /// it is not done. A job says this of itself.
        /// </summary>
        protected static void OwnWorkCutShort() => UvProgress.NoteCutShort();

        bool IUvToolOwnWork.OwnWorkInFlight => OwnWork;
        float IUvToolOwnWork.OwnWorkFraction => OwnWorkProgress;
        string IUvToolOwnWork.OwnWorkPhase => OwnWorkWords;
        bool IUvToolOwnWork.OwnWorkStopping => OwnWorkCancelling;
        void IUvToolOwnWork.StopOwnWork() => CancelOwnWork();

        public bool Working => Busy || OwnWork;

        // A job's progress is the strip's: one job runs at a time.
        public float WorkProgress => Busy ? UvProgress.Current.fraction : OwnWorkProgress;

        public void OnWindowClosing()
        {
            CancelJob();
            OnClosing();
        }

        public void WhenIdle(Action action)
        {
            if (Busy) whenIdle.Add(action);
            else action();
        }

        // A job of this tab is over. The tab's own Then ran before this and may have started
        // the next job: that one is the tab's job now, and who waits for idle keeps waiting.
        void JobEnded(UiJob ended)
        {
            if (job == ended) job = null;
            if (Busy)
            {
                Repaint();
                return;
            }
            var waiting = whenIdle.ToArray();
            whenIdle.Clear();
            foreach (var action in waiting)
            {
                try { action(); }
                catch (Exception actionError) { UvtLog.Error("[" + ToolName + "] After the job: " + actionError); }
            }
            Repaint();
        }
    }
}
