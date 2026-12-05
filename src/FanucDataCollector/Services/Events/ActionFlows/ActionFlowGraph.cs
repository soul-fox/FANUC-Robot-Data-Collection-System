using System.Text.Json;
using System.Text.Json.Serialization;

namespace FanucDataCollector.Services.Events.ActionFlows
{
    /// <summary>动作流画布图（与前端 Vue Flow 对齐）</summary>
    public class ActionFlowGraph
    {
        [JsonPropertyName("nodes")]
        public List<ActionFlowNode> Nodes { get; set; } = new();

        [JsonPropertyName("edges")]
        public List<ActionFlowEdge> Edges { get; set; } = new();
    }

    public class ActionFlowNode
    {
        [JsonPropertyName("id")]
        public string Id { get; set; } = string.Empty;

        /// <summary>Start | Execute | BranchByRange | CallFlow | End</summary>
        [JsonPropertyName("kind")]
        public string Kind { get; set; } = "Execute";

        /// <summary>兼容 Vue Flow 的 type 字段（与 kind 同义时可二选一）</summary>
        [JsonPropertyName("type")]
        public string? Type { get; set; }

        [JsonPropertyName("position")]
        public ActionFlowPosition? Position { get; set; }

        [JsonPropertyName("data")]
        public ActionFlowNodeData? Data { get; set; }

        [JsonPropertyName("label")]
        public string? Label { get; set; }

        public string ResolvedKind()
        {
            var k = (Kind ?? string.Empty).Trim();
            if (!string.IsNullOrEmpty(k)) return k;
            return (Type ?? "Execute").Trim();
        }
    }

    public class ActionFlowPosition
    {
        [JsonPropertyName("x")]
        public double X { get; set; }

        [JsonPropertyName("y")]
        public double Y { get; set; }
    }

    public class ActionFlowNodeData
    {
        /// <summary>Execute：原子动作参数（与 TriggerRuleAction 同形）</summary>
        [JsonPropertyName("action")]
        public TriggerRuleAction? Action { get; set; }

        /// <summary>
        /// BranchByRange：取值来源
        /// MatchAttribute | Var | SignalValue(触发信号) | DeviceSignal(指定设备信号)
        /// </summary>
        [JsonPropertyName("valueSource")]
        public string? ValueSource { get; set; }

        [JsonPropertyName("valueKey")]
        public string? ValueKey { get; set; }

        /// <summary>BranchByRange + DeviceSignal：设备名</summary>
        [JsonPropertyName("deviceName")]
        public string? DeviceName { get; set; }

        /// <summary>BranchByRange + DeviceSignal：信号配置 ID</summary>
        [JsonPropertyName("signalConfigId")]
        public long? SignalConfigId { get; set; }

        [JsonPropertyName("ranges")]
        public List<ActionFlowRangeBranch>? Ranges { get; set; }

        [JsonPropertyName("defaultHandleId")]
        public string? DefaultHandleId { get; set; }

        /// <summary>走 else/默认出口时的写信号</summary>
        [JsonPropertyName("elseSignalWrites")]
        public List<ActionFlowSignalWrite>? ElseSignalWrites { get; set; }

        /// <summary>走 else/默认出口时写入子前端上下文</summary>
        [JsonPropertyName("elseContextSets")]
        public List<ActionFlowContextSet>? ElseContextSets { get; set; }

        /// <summary>CallFlow：目标动作流</summary>
        [JsonPropertyName("targetFlowId")]
        public long? TargetFlowId { get; set; }

        /// <summary>CallFlow：把当前上下文键映射到子流 Vars（可选）</summary>
        [JsonPropertyName("inputMapping")]
        public Dictionary<string, string>? InputMapping { get; set; }

        [JsonExtensionData]
        public Dictionary<string, JsonElement>? ExtensionData { get; set; }
    }

    public class ActionFlowRangeBranch
    {
        [JsonPropertyName("handleId")]
        public string HandleId { get; set; } = string.Empty;

        [JsonPropertyName("label")]
        public string? Label { get; set; }

        /// <summary>条件组组合：And | Or（默认 And）</summary>
        [JsonPropertyName("logic")]
        public string Logic { get; set; } = "And";

        /// <summary>条件组（优先）；空则回退节点级取值 + 下方单条件字段</summary>
        [JsonPropertyName("conditions")]
        public List<ActionFlowBranchCondition>? Conditions { get; set; }

        /// <summary>Range=数值区间；Equals=等值（兼容单条件）</summary>
        [JsonPropertyName("matchMode")]
        public string MatchMode { get; set; } = "Range";

        [JsonPropertyName("equalsValue")]
        public string? EqualsValue { get; set; }

        [JsonPropertyName("equalsIgnoreCase")]
        public bool EqualsIgnoreCase { get; set; } = true;

        [JsonPropertyName("min")]
        public double? Min { get; set; }

        [JsonPropertyName("max")]
        public double? Max { get; set; }

        [JsonPropertyName("minInclusive")]
        public bool MinInclusive { get; set; } = true;

        [JsonPropertyName("maxInclusive")]
        public bool MaxInclusive { get; set; } = false;

        [JsonPropertyName("signalWrites")]
        public List<ActionFlowSignalWrite>? SignalWrites { get; set; }

        [JsonPropertyName("contextSets")]
        public List<ActionFlowContextSet>? ContextSets { get; set; }
    }

    /// <summary>分支出口内一条判断条件（可独立指定信号/属性）</summary>
    public class ActionFlowBranchCondition
    {
        /// <summary>MatchAttribute | Var | SignalValue | DeviceSignal；空=继承节点级</summary>
        [JsonPropertyName("valueSource")]
        public string? ValueSource { get; set; }

        [JsonPropertyName("valueKey")]
        public string? ValueKey { get; set; }

        [JsonPropertyName("deviceName")]
        public string? DeviceName { get; set; }

        [JsonPropertyName("signalConfigId")]
        public long? SignalConfigId { get; set; }

        /// <summary>Range | Equals | NotEquals</summary>
        [JsonPropertyName("matchMode")]
        public string MatchMode { get; set; } = "Equals";

        [JsonPropertyName("equalsValue")]
        public string? EqualsValue { get; set; }

        [JsonPropertyName("equalsIgnoreCase")]
        public bool EqualsIgnoreCase { get; set; } = true;

        [JsonPropertyName("min")]
        public double? Min { get; set; }

        [JsonPropertyName("max")]
        public double? Max { get; set; }

        [JsonPropertyName("minInclusive")]
        public bool MinInclusive { get; set; } = true;

        [JsonPropertyName("maxInclusive")]
        public bool MaxInclusive { get; set; } = false;

        /// <summary>对单条结果取反（非）</summary>
        [JsonPropertyName("negate")]
        public bool Negate { get; set; }
    }

    /// <summary>分支出口：写设备信号</summary>
    public class ActionFlowSignalWrite
    {
        [JsonPropertyName("deviceName")]
        public string? DeviceName { get; set; }

        [JsonPropertyName("signalConfigId")]
        public long? SignalConfigId { get; set; }

        /// <summary>写入值；支持 {{context.x}} / {{var.x}} 模板</summary>
        [JsonPropertyName("value")]
        public string? Value { get; set; }

        [JsonPropertyName("boolValue")]
        public bool? BoolValue { get; set; }
    }

    /// <summary>分支出口：写子前端上下文键</summary>
    public class ActionFlowContextSet
    {
        [JsonPropertyName("key")]
        public string Key { get; set; } = string.Empty;

        [JsonPropertyName("value")]
        public string? Value { get; set; }

        /// <summary>context | processAttrs | workOrderFilter | both（context+processAttrs）</summary>
        [JsonPropertyName("target")]
        public string? Target { get; set; }
    }

    public class ActionFlowEdge
    {
        [JsonPropertyName("id")]
        public string Id { get; set; } = string.Empty;

        [JsonPropertyName("source")]
        public string Source { get; set; } = string.Empty;

        [JsonPropertyName("target")]
        public string Target { get; set; } = string.Empty;

        /// <summary>出桩：默认 out；分支为 range handleId / else</summary>
        [JsonPropertyName("sourceHandle")]
        public string? SourceHandle { get; set; }

        [JsonPropertyName("targetHandle")]
        public string? TargetHandle { get; set; }

        [JsonPropertyName("label")]
        public string? Label { get; set; }
    }

    public class ActionFlowExecuteRequest
    {
        public string? DeviceName { get; set; }
        public string? SignalName { get; set; }
        public string? SignalValue { get; set; }
        public long? WorkOrderId { get; set; }
        public long? ProductId { get; set; }
        public string? SessionId { get; set; }
        public string? Operator { get; set; }
        /// <summary>子前端绑定键 → 值，写入 MatchAttributes</summary>
        public Dictionary<string, string>? MatchAttributes { get; set; }
        /// <summary>额外 Vars</summary>
        public Dictionary<string, string>? Vars { get; set; }
        /// <summary>触发来源标记：TriggerRule | SubFrontend | Manual</summary>
        public string? Source { get; set; }
    }

    public class ActionFlowExecuteResult
    {
        public bool Success { get; set; }
        public string Message { get; set; } = string.Empty;
        public long FlowId { get; set; }
        public string FlowName { get; set; } = string.Empty;
        public List<string> Path { get; set; } = new();
        public long? WorkOrderId { get; set; }
        public long? ProductId { get; set; }
        public Dictionary<string, string>? MatchAttributes { get; set; }
        public Dictionary<string, string>? Vars { get; set; }
    }
}
