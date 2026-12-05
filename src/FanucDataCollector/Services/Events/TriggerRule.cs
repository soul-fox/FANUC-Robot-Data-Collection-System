using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FanucDataCollector.Services.Events
{
    /// <summary>
    /// 触发规则（从 trigger_rules + signal_fanucconfigs 关联后加载）
    /// </summary>
    public class TriggerRule
    {
        public long Id { get; set; }
        public string DeviceType { get; set; } = string.Empty;
        public string DeviceName { get; set; } = string.Empty;
        public long SignalConfigId { get; set; }
        public string SignalName { get; set; } = string.Empty;
        public string AddressType { get; set; } = string.Empty;
        public int Address { get; set; }
        /// <summary>
        /// 规则用途：MainSession（启动主会话） / RecordingWindow（过程记录窗口） / InstantEvent（瞬时事件）
        /// </summary>
        public string RulePurpose { get; set; } = "MainSession";
        public string TriggerCondition { get; set; } = "RisingEdge";
        /// <summary>
        /// 触发操作符：RisingEdge、FallingEdge、GreaterThan、LessThan、Equals 等
        /// </summary>
        public string? TriggerOperator { get; set; }

        /// <summary>
        /// 触发阈值（配合 TriggerOperator 使用）
        /// </summary>
        public string? TriggerThreshold { get; set; }
        public string? TriggerValue { get; set; }
        public int SessionTimeoutSeconds { get; set; } = 300;

        // ==================== 新增：需要记录的信号列表 ====================
        /// <summary>
        /// 需要记录的信号列表（逗号分隔的信号名称，如 "R1,R2,PR_Joint_10"）
        /// 用于 RecordingWindow 指定记录哪些信号
        /// </summary>
        public string? RecordSignals { get; set; }
        // ===============================================================


        // ==================== 新增：产品注入相关配置 ====================

        /// <summary>
        /// 产品获取策略（JSON配置）
        /// 示例：{"type": "ReadFromRobot", "productTypeId": 1, "codeTemplate": "{batch_no}-{model}-{weld_seam_no}"}
        /// </summary>
        public string? ProductAcquisitionStrategy { get; set; }

        /// <summary>
        /// 参数映射配置（需要从机器人读取哪些寄存器）
        /// 格式：JSON 数组 [{"attributeKey": "batch_no", "signalConfigId": 10}, ...]
        /// </summary>
        public string? ParameterMapping { get; set; }

        // =================== 动态阈值报警配置 ================================
        /// <summary>
        /// 报警配置（Json格式）
        /// </summary>
        public string? AlarmConfig { get; set; }

        /// <summary>
        /// 联动动作 JSON 数组。例：
        /// [{"type":"DownloadRecipe","failureStrategy":"AlarmOnly","useRuleProduct":true},
        ///  {"type":"StartWorkOrder","workOrderId":1,"downloadRecipe":true,"failureStrategy":"AlarmOnly"}]
        /// </summary>
        public string? Actions { get; set; }

        /// <summary>绑定动作流；非空时优先走动作库执行器</summary>
        public long? ActionFlowId { get; set; }

        // =================== 报警配置类（用于Json反序列化） ================================
        /// <summary>
        /// 报警配置详情（设备无关：优先用信号配置 ID，地址字段仅作 FANUC 兼容回退）
        /// </summary>
        public class AlarmConfiguration
        {
            /// <summary>
            /// 报警类型（DynamicThreshold / StaticThreshold）
            /// </summary>
            public string AlarmType { get; set; } = "DynamicThreshold";

            /// <summary>
            /// 角色：Monitor=在「监控开启规则」对应的记录窗口内比对；CaptureOnly=触发时只更新设备暂存设定值（不报警）
            /// </summary>
            public string AlarmRole { get; set; } = "Monitor";

            /// <summary>
            /// 监控开启触发规则 ID（RulePurpose=RecordingWindow）。
            /// 仅当该规则启动的记录窗口处于活跃时才锁存阈值并报警。
            /// 可与捕获触发规则相同（同一信号既更新设定值又开启监控）。
            /// </summary>
            public long? AlarmEnableTriggerRuleId { get; set; }

            /// <summary>
            /// 被监控的信号配置 ID（Monitor 时必填；CaptureOnly 时表示该设定值将用于哪个监控信号）
            /// </summary>
            public long MonitoredSignalConfigId { get; set; }

            /// <summary>
            /// 报警条件（GreaterThan / LessThan / OutsideRange / Equals /
            /// BoolTrue=布尔为真报警 / BoolFalse=布尔为假报警）
            /// </summary>
            public string Condition { get; set; } = "GreaterThan";

            /// <summary>
            /// 阈值来源类型（Static / FromSignal）
            /// </summary>
            public string ThresholdSourceType { get; set; } = "Static";

            /// <summary>
            /// 静态阈值（当 ThresholdSourceType = Static 时使用）
            /// </summary>
            public double? ThresholdStaticValue { get; set; }

            /// <summary>
            /// 区间下限（OutsideRange 静态双阈值时使用；未配置时回退 ThresholdStaticValue）
            /// </summary>
            public double? ThresholdLowValue { get; set; }

            /// <summary>
            /// 区间上限（OutsideRange 时使用）
            /// </summary>
            public double? ThresholdHighValue { get; set; }

            /// <summary>
            /// 动态阈值来源信号配置 ID（多设备推荐；优先于地址字段）
            /// </summary>
            public long? ThresholdSourceSignalConfigId { get; set; }

            /// <summary>
            /// 动态阈值来源的地址类型（FANUC 兼容回退：当未配置 ThresholdSourceSignalConfigId 时使用）
            /// </summary>
            public string? ThresholdSourceAddressType { get; set; }

            /// <summary>
            /// 动态阈值来源的地址（FANUC 兼容回退）
            /// </summary>
            public int? ThresholdSourceAddress { get; set; }

            /// <summary>
            /// 偏移模式：Absolute=绝对值；Percent=相对中心值的百分比
            /// </summary>
            public string ThresholdOffsetMode { get; set; } = "Absolute";

            /// <summary>
            /// 阈值偏移量。
            /// Absolute + OutsideRange：上下限 = 中心值 ± |offset|；
            /// Percent + OutsideRange：上下限 = 中心值 ± |中心值 * offset / 100|；
            /// Absolute 单侧：阈值 = 中心值 + offset；
            /// Percent 单侧：阈值 = 中心值 * (1 + offset / 100)。
            /// </summary>
            public double ThresholdOffset { get; set; } = 0.0;

            /// <summary>
            /// 报警描述
            /// </summary>
            public string? Description { get; set; }

            /// <summary>
            /// 手动报警等级：Critical / High / Medium / Low。
            /// 空则按偏离比例自动定级（与子前端报警列表等级过滤对齐）。
            /// </summary>
            public string? Severity { get; set; }
        }
    }
}
