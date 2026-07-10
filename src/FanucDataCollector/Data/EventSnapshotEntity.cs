using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.ComponentModel.DataAnnotations.Schema;
using FanucDataCollector.Data.Entities;

namespace FanucDataCollector.Data
{
    [Table("event_snapshots")]
    public class EventSnapshotEntity
    {
        public long Id { get; set; }

        [Column("session_id")]
        public string SessionId { get; set; } = string.Empty;

        [Column("device_type")]
        public string? DeviceType { get; set; }

        [Column("signal_config_id")]
        public long? SignalConfigId { get; set; }

        [Column("snapshot_type")]
        public string SnapshotType { get; set; } = "Instant";   // Instant / RecordingWindow

        [Column("event_type")]
        public string EventType { get; set; } = string.Empty;

        [Column("trigger_signal_name")]
        public string? TriggerSignalName { get; set; }

        [Column("start_timestamp")]
        public DateTime StartTimestamp { get; set; }

        [Column("end_timestamp")]
        public DateTime? EndTimestamp { get; set; }

        [Column("duration_seconds")]
        public int? DurationSeconds { get; set; }

        [Column("snapshot_data")]
        public string? SnapshotData { get; set; }   // JSON 字符串

        [Column("description")]
        public string? Description { get; set; }

        [Column("created_at")]
        public DateTime CreatedAt { get; set; }

        //新增产品关联
        [Column("product_id")]
        public long? ProductId { get; set; }

        // 导航属性
        public Product? Product { get; set; }
    }
}
