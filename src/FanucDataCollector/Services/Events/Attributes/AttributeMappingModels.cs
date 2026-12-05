using System.Text.Json.Serialization;

namespace FanucDataCollector.Services.Events.Attributes
{
    /// <summary>
    /// 通用属性映射：任意来源 → 目标袋键（可带枚举转码）。
    /// 各产线差异落在配置，不落在 Handler 硬编码。
    /// </summary>
    public class AttributeMappingItem
    {
        /// <summary>
        /// WorkOrder | Product | Match | Var | Const | Signal | Bag | LookupOutput
        /// </summary>
        [JsonPropertyName("fromSource")]
        public string FromSource { get; set; } = "Match";

        /// <summary>Bag 来源时的袋名：match / signals / lookup:{id} / sheet:{id} / library:{id}</summary>
        [JsonPropertyName("fromBag")]
        public string? FromBag { get; set; }

        [JsonPropertyName("fromKey")]
        public string? FromKey { get; set; }

        /// <summary>目标袋，默认 match</summary>
        [JsonPropertyName("toBag")]
        public string? ToBag { get; set; }

        [JsonPropertyName("toKey")]
        public string ToKey { get; set; } = string.Empty;

        /// <summary>fromSource=Const 时的常量</summary>
        [JsonPropertyName("constValue")]
        public string? ConstValue { get; set; }

        /// <summary>值转码表（原文 → 规范化码）；用于工艺枚举对齐</summary>
        [JsonPropertyName("enumMap")]
        public Dictionary<string, string>? EnumMap { get; set; }

        [JsonPropertyName("required")]
        public bool Required { get; set; }
    }

    /// <summary>
    /// 中间表补全「通俗」输出绑定：中间表哪一列 → 干什么用（工艺筛选 / 分段筛选 / 子前端 / 设备信号 / 匹配键）。
    /// 优先于 outputMappings；运行时仍写入 match / sheet:{id} / library:{id} 袋；DeviceSignal 会真下发到设备。
    /// </summary>
    public class LookupOutputBinding
    {
        /// <summary>中间表输出列 columnKey</summary>
        [JsonPropertyName("fromColumn")]
        public string FromColumn { get; set; } = string.Empty;

        /// <summary>
        /// SheetCondition=工艺表筛选条件列 |
        /// SheetParam=工艺表参数列(Lookup取值) |
        /// LibraryCondition=分段库筛选条件 |
        /// SubFrontend=子前端显示 |
        /// DeviceSignal=写入下位设备信号地址 |
        /// Match=仅写入匹配上下文
        /// </summary>
        [JsonPropertyName("purpose")]
        public string Purpose { get; set; } = "SheetCondition";

        [JsonPropertyName("sheetId")]
        public long? SheetId { get; set; }

        [JsonPropertyName("libraryId")]
        public long? LibraryId { get; set; }

        /// <summary>目标键：条件列 AttributeKey / 参数列 LookupColumnKey / 分段 SourceKey</summary>
        [JsonPropertyName("targetKey")]
        public string? TargetKey { get; set; }

        [JsonPropertyName("conditionColumnId")]
        public long? ConditionColumnId { get; set; }

        [JsonPropertyName("sheetColumnId")]
        public long? SheetColumnId { get; set; }

        /// <summary>purpose=DeviceSignal 时的信号配置 Id（Fanuc/Siemens 信号表）</summary>
        [JsonPropertyName("signalConfigId")]
        public long? SignalConfigId { get; set; }

        /// <summary>purpose=DeviceSignal 时的写入设备名；空则用动作关联设备 / 上下文设备</summary>
        [JsonPropertyName("deviceName")]
        public string? DeviceName { get; set; }

        /// <summary>暂存显示名（可编辑）；下发时可按名引用；空则用 targetKey</summary>
        [JsonPropertyName("stageName")]
        public string? StageName { get; set; }

        /// <summary>purpose=SubFrontend 时的绑定键</summary>
        [JsonPropertyName("bindKey")]
        public string? BindKey { get; set; }

        [JsonPropertyName("enumMap")]
        public Dictionary<string, string>? EnumMap { get; set; }
    }

    /// <summary>查表后登记的命名暂存筛选，供工艺/分段下发合并。</summary>
    public class StagedFilterEntry
    {
        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;

        [JsonPropertyName("purpose")]
        public string Purpose { get; set; } = string.Empty;

        [JsonPropertyName("sheetId")]
        public long? SheetId { get; set; }

        [JsonPropertyName("libraryId")]
        public long? LibraryId { get; set; }

        [JsonPropertyName("attributeKey")]
        public string AttributeKey { get; set; } = string.Empty;

        [JsonPropertyName("value")]
        public string Value { get; set; } = string.Empty;

        [JsonPropertyName("fromColumn")]
        public string? FromColumn { get; set; }
    }

    /// <summary>Enrich 输出路由：写入袋 / 工艺表袋 / 分段库袋 / 设备信号</summary>
    public class AttributeOutputRoute
    {
        /// <summary>Match | Sheet | Library | Signal</summary>
        [JsonPropertyName("target")]
        public string Target { get; set; } = "Match";

        [JsonPropertyName("sheetId")]
        public long? SheetId { get; set; }

        [JsonPropertyName("libraryId")]
        public long? LibraryId { get; set; }

        [JsonPropertyName("signalConfigId")]
        public long? SignalConfigId { get; set; }

        [JsonPropertyName("deviceName")]
        public string? DeviceName { get; set; }

        /// <summary>取 Enrich 输出的哪一键；空=全部输出键各写一条（仅袋目标）</summary>
        [JsonPropertyName("fromKey")]
        public string? FromKey { get; set; }

        /// <summary>写入目标时的键名；空=与 fromKey / 原输出键相同</summary>
        [JsonPropertyName("toKey")]
        public string? ToKey { get; set; }

        [JsonPropertyName("enumMap")]
        public Dictionary<string, string>? EnumMap { get; set; }
    }

    public static class ActionBagNames
    {
        public const string Match = "match";
        public const string Signals = "signals";
        public const string WorkOrder = "workOrder";
        public const string Product = "product";

        public static string Lookup(long id) => $"lookup:{id}";
        public static string Sheet(long id) => $"sheet:{id}";
        public static string Library(long id) => $"library:{id}";

        public static bool TryParseSheet(string? bag, out long id)
        {
            id = 0;
            if (string.IsNullOrWhiteSpace(bag)) return false;
            var s = bag.Trim();
            if (!s.StartsWith("sheet:", StringComparison.OrdinalIgnoreCase)) return false;
            return long.TryParse(s.AsSpan(6), out id) && id > 0;
        }

        public static bool TryParseLibrary(string? bag, out long id)
        {
            id = 0;
            if (string.IsNullOrWhiteSpace(bag)) return false;
            var s = bag.Trim();
            if (!s.StartsWith("library:", StringComparison.OrdinalIgnoreCase)) return false;
            return long.TryParse(s.AsSpan(8), out id) && id > 0;
        }

        public static bool TryParseLookup(string? bag, out long id)
        {
            id = 0;
            if (string.IsNullOrWhiteSpace(bag)) return false;
            var s = bag.Trim();
            if (!s.StartsWith("lookup:", StringComparison.OrdinalIgnoreCase)) return false;
            return long.TryParse(s.AsSpan(7), out id) && id > 0;
        }
    }
}
