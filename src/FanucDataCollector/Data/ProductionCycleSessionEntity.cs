using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.ComponentModel.DataAnnotations.Schema;


namespace FanucDataCollector.Data
{
    [Table("production_cycle_sessions")]
    public class ProductionCycleSessionEntity
    {
        public long Id { get; set; }

        [Column("session_id")]
        public string SessionId { get; set; } = string.Empty;

        [Column("device_config_id")]
        public long DeviceConfigId { get; set; }                    // ← 新增

        [Column("device_name")]
        public string DeviceName { get; set; } = string.Empty;

        [Column("line_name")]
        public string? LineName { get; set; }

        [Column("start_trigger_type")]
        public string StartTriggerType { get; set; } = string.Empty; // Signal / BusinessEvent

        [Column("start_trigger_signal")]
        public string? StartTriggerSignal { get; set; }

        [Column("start_trigger_event")]
        public string? StartTriggerEvent { get; set; }

        [Column("start_time")]
        public DateTime StartTime { get; set; }

        [Column("end_time")]
        public DateTime? EndTime { get; set; }

        [Column("status")]
        public string Status { get; set; } = "Running";

        [Column("timeout_seconds")]
        public int TimeoutSeconds { get; set; } = 86400;

        [Column("recovery_count")]
        public int RecoveryCount { get; set; } = 0;

        [Column("last_recovered_time")]
        public DateTime? LastRecoveredTime { get; set; }

        [Column("description")]
        public string? Description { get; set; }

        [Column("created_at")]
        public DateTime CreatedAt { get; set; }

        [Column("updated_at")]
        public DateTime UpdatedAt { get; set; }
    }
}
