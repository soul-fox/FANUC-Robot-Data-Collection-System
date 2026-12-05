using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations.Schema;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FanucDataCollector.Data
{
    /// <summary>
    /// trigger_rule 表的实体类，表示触发规则
    /// </summary>
    [Table("trigger_rules")]
    public class TriggerRuleEntity
    {
        public long Id { get; set; }

        [Column("device_type")]
        public string DeviceType { get; set; } = string.Empty;

        [Column("signal_config_id")]
        public long SignalConfigId { get; set; }

        [Column("enable_trigger")]
        public bool EnableTrigger { get; set; } = true;

        [Column("trigger_condition")]
        public string TriggerCondition { get; set; } = "RisingEdge";

        [Column("trigger_value")]
        public string? TriggerValue { get; set; }

        [Column("record_signals")]
        public string? RecordSignals { get; set; }

        [Column("session_timeout_seconds")]
        public int SessionTimeoutSeconds { get; set; } = 300;

        [Column("description")]
        public string? Description { get; set; }

        [Column("created_at")]
        public DateTime CreatedAt { get; set; }

        [Column("updated_at")]
        public DateTime UpdatedAt { get; set; }

        [Column("rule_purpose")]
        public string RulePurpose { get; set; } = "MainSession";   // MainSession / RecordingWindow / InstantEvent

        [Column("trigger_operator")]
        public string? TriggerOperator { get; set; }   // GreaterThan, LessThan, Equals, Between, RisingEdge, FallingEdge 等

        [Column("trigger_threshold")]
        public string? TriggerThreshold { get; set; }  // 触发阈值（配合 TriggerOperator 使用）


        // ==================== 新增字段 ====================

        [Column("product_acquisition_strategy")]
        public string? ProductAcquisitionStrategy { get; set; }

        [Column("parameter_mapping")]
        public string? ParameterMapping { get; set; }

        // ==================== 新增：动态阈值报警配置 ====================
        [Column("alarm_config")]
        public string? AlarmConfig { get; set; }

        /// <summary>联动动作 JSON 数组（DownloadRecipe / StartWorkOrder 等）</summary>
        [Column("actions")]
        public string? Actions { get; set; }

        /// <summary>绑定动作流 ID；非空时优先执行动作库画布（兼容旧 actions）</summary>
        [Column("action_flow_id")]
        public long? ActionFlowId { get; set; }
    }
}
