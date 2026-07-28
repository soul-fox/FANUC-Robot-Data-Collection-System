using System.Text.Json;
using System.Text.Json.Serialization;

namespace FanucDataCollector.Services.Events
{
    /// <summary>
    /// 触发规则联动动作（持久化为 trigger_rules.actions JSON 数组）。
    /// 字段按动作类型选用；未知字段可放在 extension 中由 Handler 自行读取。
    /// </summary>
    public class TriggerRuleAction
    {
        /// <summary>
        /// UpdateEntity | NotifyUi | WriteSignal | RaiseAlarm |
        /// DownloadRecipe | StartWorkOrder | ReportWork
        /// </summary>
        [JsonPropertyName("type")]
        public string Type { get; set; } = string.Empty;

        /// <summary>AlarmOnly | Interlock（失败不回滚 Purpose）</summary>
        [JsonPropertyName("failureStrategy")]
        public string FailureStrategy { get; set; } = "AlarmOnly";

        [JsonPropertyName("operator")]
        public string? Operator { get; set; }

        // ---- UpdateEntity ----
        [JsonPropertyName("entity")]
        public string? Entity { get; set; }

        /// <summary>实体主键；支持模板如 {{context.workOrderId}}</summary>
        [JsonPropertyName("id")]
        public string? Id { get; set; }

        /// <summary>要更新的字段字典（值支持模板）</summary>
        [JsonPropertyName("set")]
        public Dictionary<string, string>? Set { get; set; }

        // ---- NotifyUi ----
        [JsonPropertyName("topic")]
        public string? Topic { get; set; }

        [JsonPropertyName("payload")]
        public JsonElement? Payload { get; set; }

        // ---- WriteSignal ----
        [JsonPropertyName("deviceName")]
        public string? DeviceName { get; set; }

        [JsonPropertyName("signalConfigId")]
        public long? SignalConfigId { get; set; }

        [JsonPropertyName("addressType")]
        public string? AddressType { get; set; }

        [JsonPropertyName("address")]
        public int? Address { get; set; }

        [JsonPropertyName("value")]
        public string? Value { get; set; }

        [JsonPropertyName("boolValue")]
        public bool? BoolValue { get; set; }

        // ---- RaiseAlarm ----
        [JsonPropertyName("message")]
        public string? Message { get; set; }

        [JsonPropertyName("severity")]
        public string? Severity { get; set; }

        // ---- DownloadRecipe / StartWorkOrder / ReportWork ----
        [JsonPropertyName("recipeId")]
        public long? RecipeId { get; set; }

        [JsonPropertyName("productTypeId")]
        public long? ProductTypeId { get; set; }

        [JsonPropertyName("useRuleProduct")]
        public bool UseRuleProduct { get; set; } = true;

        [JsonPropertyName("workOrderId")]
        public long? WorkOrderId { get; set; }

        /// <summary>也可写字符串模板，优先于 workOrderId</summary>
        [JsonPropertyName("workOrderIdExpr")]
        public string? WorkOrderIdExpr { get; set; }

        [JsonPropertyName("downloadRecipe")]
        public bool DownloadRecipe { get; set; } = true;

        [JsonPropertyName("qty")]
        public string? Qty { get; set; }

        [JsonPropertyName("complete")]
        public bool Complete { get; set; }

        [JsonPropertyName("remark")]
        public string? Remark { get; set; }

        [JsonExtensionData]
        public Dictionary<string, JsonElement>? ExtensionData { get; set; }
    }

    public class TriggerActionContext
    {
        public TriggerRule Rule { get; set; } = null!;
        public string DeviceName { get; set; } = string.Empty;
        public string SignalName { get; set; } = string.Empty;
        public long? ProductId { get; set; }
        public string? SessionId { get; set; }
        public long? WorkOrderId { get; set; }
        /// <summary>动作链可读写的临时变量</summary>
        public Dictionary<string, string> Vars { get; } = new(StringComparer.OrdinalIgnoreCase);
    }
}
