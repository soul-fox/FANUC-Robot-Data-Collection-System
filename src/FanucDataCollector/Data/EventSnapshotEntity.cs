using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.ComponentModel.DataAnnotations.Schema;

namespace FanucDataCollector.Data
{
    [Table("event_snapshots")]
    public class EventSnapshotEntity
    {
        public long Id { get; set; }

        [Column("session_id")]
        public string SessionId { get; set; } = string.Empty;

        [Column("device_type")]
        public string? DeviceType { get; set; }              // 新增

        [Column("signal_config_id")]
        public long? SignalConfigId { get; set; }

        [Column("event_type")]
        public string EventType { get; set; } = string.Empty;

        [Column("trigger_signal_name")]
        public string? TriggerSignalName { get; set; }

        [Column("timestamp")]
        public DateTime Timestamp { get; set; }

        [Column("snapshot_data")]
        public string? SnapshotData { get; set; }   // JSON 字符串

        [Column("description")]
        public string? Description { get; set; }

        [Column("created_at")]
        public DateTime CreatedAt { get; set; }
    }
}
