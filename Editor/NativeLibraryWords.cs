// NativeLibraryWords.cs — what the user is told when a native library of Mesh Lab (Plugins/) is
// not there for this system or is of another version: one sentence for every tab that needs one.
namespace SashaRX.UnityMeshLab
{
    internal static class NativeLibraryWords
    {
        /// <summary>What to do about it.</summary>
        internal const string Update = "Update the Mesh Lab package, then restart Unity.";

        /// <summary>What is wrong and what to do about it.</summary>
        internal const string Missing = "Mesh Lab's library for this system is missing or does not fit this version of the package. " + Update;

        /// <summary>The same, with the versions a report of it needs.</summary>
        internal static string OtherVersion(string library, int loaded, int needed) => $"{Missing} ({library}: version {loaded} is loaded, {needed} is needed.)";
    }
}
