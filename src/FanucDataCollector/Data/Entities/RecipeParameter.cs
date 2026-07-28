namespace FanucDataCollector.Data.Entities
{
    /// <summary>
    /// 工艺配方参数项。
    /// 可绑定采集信号（SignalConfigId），也可直接指定设备+地址。
    /// 特定配方可通过 SourceParameterId 覆盖通用配方参数。
    /// </summary>
    public class RecipeParameter
    {
        public long Id { get; set; }
        public long RecipeId { get; set; }
        /// <summary>指向通用配方参数 ID（仅特定配方覆盖时使用）</summary>
        public long? SourceParameterId { get; set; }
        /// <summary>可选：signal_fanucconfigs.id；为空表示自定义地址</summary>
        public long? SignalConfigId { get; set; }
        public string? DeviceName { get; set; }
        public string? AddressType { get; set; }
        public int? Address { get; set; }
        public string? SignalLabel { get; set; }
        public string ValueText { get; set; } = string.Empty;
        public int SortOrder { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public ProcessRecipe Recipe { get; set; } = null!;
    }
}
