using System.Text.Json;
using System.Text.Json.Serialization;

namespace FanucDataCollector.Services.WorkIntake
{
    /// <summary>
    /// DeviceSignal 通道：从设备信号读出工单字段/属性并收单；
    /// 可对「生成信号」收单成功后反写。无需工单导入映射。
    /// </summary>
    public class WorkIntakeSignalMappingConfig
    {
        /// <summary>收单用工单类型（必填）</summary>
        [JsonPropertyName("workOrderTypeId")]
        public long WorkOrderTypeId { get; set; }

        /// <summary>计划数量默认值（映射未提供 plannedQty 时使用）</summary>
        [JsonPropertyName("defaultPlannedQty")]
        public decimal? DefaultPlannedQty { get; set; }

        /// <summary>
        /// 自动生成工单号前缀（未映射到有效 orderNo 时使用）。
        /// 例：WX- → WX-20261114143000123
        /// </summary>
        [JsonPropertyName("orderNoPrefix")]
        public string? OrderNoPrefix { get; set; }

        /// <summary>自动生成工单号时是否附加时间戳（默认 true）</summary>
        [JsonPropertyName("orderNoUseTimestamp")]
        public bool OrderNoUseTimestamp { get; set; } = true;

        /// <summary>
        /// 最终单号是否附加 @设备名，保证同产线多设备不撞全局唯一 order_no（默认 true）。
        /// </summary>
        [JsonPropertyName("orderNoAppendDevice")]
        public bool OrderNoAppendDevice { get; set; } = true;

        /// <summary>工单字段/属性 ← 设备信号（读）</summary>
        [JsonPropertyName("mappings")]
        public List<WorkIntakeSignalMappingItem> Mappings { get; set; } = new();

        /// <summary>收单成功后是否反写「生成信号」(profile.SignalConfigId)</summary>
        [JsonPropertyName("triggerWriteBackEnable")]
        public bool TriggerWriteBackEnable { get; set; } = true;

        /// <summary>反写值，默认 "0"</summary>
        [JsonPropertyName("triggerWriteBackValue")]
        public string? TriggerWriteBackValue { get; set; } = "0";
    }

    public class WorkIntakeSignalMappingItem
    {
        /// <summary>Field | Attribute</summary>
        [JsonPropertyName("sourceType")]
        public string SourceType { get; set; } = "Attribute";

        /// <summary>Field: orderNo/externalId/plannedQty…；Attribute: 属性键</summary>
        [JsonPropertyName("sourceKey")]
        public string SourceKey { get; set; } = string.Empty;

        [JsonPropertyName("signalConfigId")]
        public long SignalConfigId { get; set; }
    }

    public static class WorkIntakeSignalMappingParser
    {
        private static readonly JsonSerializerOptions Options = new()
        {
            PropertyNameCaseInsensitive = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        };

        public static WorkIntakeSignalMappingConfig? Parse(string? json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            try
            {
                return JsonSerializer.Deserialize<WorkIntakeSignalMappingConfig>(json, Options);
            }
            catch
            {
                return null;
            }
        }

        public static string? Serialize(WorkIntakeSignalMappingConfig? cfg)
        {
            if (cfg == null) return null;
            return JsonSerializer.Serialize(cfg, Options);
        }

        public static bool HasUsableMappings(WorkIntakeSignalMappingConfig? cfg) =>
            cfg != null
            && cfg.WorkOrderTypeId > 0
            && cfg.Mappings != null
            && cfg.Mappings.Any(m =>
                !string.IsNullOrWhiteSpace(m.SourceKey) && m.SignalConfigId > 0);
    }
}
