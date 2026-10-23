namespace FanucDataCollector.Services
{
    /// <summary>追溯主体：与工艺匹配编排正交。</summary>
    public static class TraceModes
    {
        public const string Product = "Product";
        public const string WorkOrder = "WorkOrder";

        public static string Normalize(string? raw)
        {
            var s = (raw ?? "").Trim();
            if (string.Equals(s, WorkOrder, StringComparison.OrdinalIgnoreCase))
                return WorkOrder;
            return Product;
        }

        public static bool IsWorkOrder(string? raw) =>
            string.Equals(Normalize(raw), WorkOrder, StringComparison.OrdinalIgnoreCase);

        /// <summary>工单模式下禁止创建/占位产品。</summary>
        public static bool AllowsProductCreation(string? raw) => !IsWorkOrder(raw);
    }
}
