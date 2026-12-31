namespace SashaRX.MeshLab
{
    /// <summary>
    /// A JSON string for the report writers that put their JSON together by hand
    /// (BenchmarkRecorder, BenchmarkSweep, the visibility benchmarks).
    /// </summary>
    internal static class ReportJson
    {
        /// <summary><paramref name="text"/> as a JSON string with its quotes; null as an empty one.</summary>
        internal static string Quote(string text) => JsonText.Write(text ?? "", indented: false);
    }
}
