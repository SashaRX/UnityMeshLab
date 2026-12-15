// Host-only boundary shims. None of these implement Unity native allocation,
// rendering, editor frames, engine GC integration, or native object lifetime.
using System;
using System.Collections.Concurrent;

namespace UnityEditor
{
    [AttributeUsage(AttributeTargets.Method)]
    public sealed class InitializeOnLoadMethodAttribute : Attribute { }

    public static class EditorApplication
    {
        public delegate void CallbackFunction();
        public static event CallbackFunction update;
        public static event Action quitting;
        public static int CallbackCount => update?.GetInvocationList().Length ?? 0;
        public static void PumpUpdate() => update?.Invoke();
        public static void Quit() => quitting?.Invoke();
    }

    public static class AssemblyReloadEvents
    {
        public static event Action beforeAssemblyReload;
        public static void Reload() => beforeAssemblyReload?.Invoke();
    }
}

namespace Unity.Profiling
{
    public readonly struct ProfilerMarker
    {
        public ProfilerMarker(string name) { }
        public Scope Auto() => default;
        public readonly struct Scope : IDisposable { public void Dispose() { } }
    }
}

namespace UnityEngine
{
    public class Object
    {
        public bool Destroyed { get; private set; }
        public static void DestroyImmediate(Object value) { if (!ReferenceEquals(value, null)) value.Destroyed = true; }
        static bool Missing(Object value) => ReferenceEquals(value, null) || value.Destroyed;
        public static implicit operator bool(Object value) => !Missing(value);
        public static bool operator ==(Object a, Object b) =>
            Missing(a) || Missing(b) ? Missing(a) && Missing(b) : ReferenceEquals(a, b);
        public static bool operator !=(Object a, Object b) => !(a == b);
        public override bool Equals(object value) => ReferenceEquals(this, value);
        public override int GetHashCode() => base.GetHashCode();
    }
}

namespace SashaRX.UnityMeshLab
{
    internal static class UvtLog
    {
        internal static readonly ConcurrentQueue<string> Errors = new ConcurrentQueue<string>();
        internal static void Error(string message) => Errors.Enqueue(message);
        internal static void Warn(string message) => Errors.Enqueue(message);
    }
}
