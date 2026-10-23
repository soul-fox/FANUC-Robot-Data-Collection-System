namespace FanucDataCollector
{
    /// <summary>工艺/分段列用途：Write 下发，Display 仅界面展示</summary>
    public static class ProcessColumnKinds
    {
        public const string Write = "Write";
        public const string Display = "Display";

        public static bool IsDisplay(string? kind) =>
            string.Equals(kind, Display, StringComparison.OrdinalIgnoreCase);

        public static string Normalize(string? kind) =>
            IsDisplay(kind) ? Display : Write;
    }
}
