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
    }
}
