using System.ComponentModel.DataAnnotations;

namespace FanucDataCollector.Controllers.Models
{
    /// <summary>
    /// 报警阈值页一次性保存（只改 AlarmConfig，不碰其它 JSON 列）
    /// </summary>
    public class AlarmThresholdSaveRequest
    {
        [Required]
        public long DeviceConfigId { get; set; }

        /// <summary>过程监控项（写入 RecordingWindowAlarm.alarm_config）</summary>
        public List<AlarmThresholdItemDto> MonitorItems { get; set; } = new();

        /// <summary>
        /// 捕获绑定：key=触发规则 Id，value=CaptureOnly 列表。
        /// 未出现在本字典中的本设备 InstantEvent/RecordingWindow 会清掉旧 CaptureOnly。
        /// </summary>
        public Dictionary<string, List<AlarmThresholdItemDto>>? CapturesByTriggerRuleId { get; set; }
    }

    /// <summary>与前端 AlarmConfigurationItem / 后端 AlarmConfiguration 对齐</summary>
    public class AlarmThresholdItemDto
    {
        public string? AlarmType { get; set; }
        public string? AlarmRole { get; set; }
        public long? AlarmEnableTriggerRuleId { get; set; }
        public long? MonitoredSignalConfigId { get; set; }
        public string? Condition { get; set; }
        public string? ThresholdSourceType { get; set; }
        public double? ThresholdStaticValue { get; set; }
        public double? ThresholdLowValue { get; set; }
        public double? ThresholdHighValue { get; set; }
        public long? ThresholdSourceSignalConfigId { get; set; }
        public string? ThresholdSourceAddressType { get; set; }
        public int? ThresholdSourceAddress { get; set; }
        public string? ThresholdOffsetMode { get; set; }
        public double? ThresholdOffset { get; set; }
        public string? Description { get; set; }
        /// <summary>Critical / High / Medium / Low；空=自动定级</summary>
        public string? Severity { get; set; }
    }

    public class AlarmThresholdSaveResult
    {
        public long MonitorRuleId { get; set; }
        public int CaptureRulesUpdated { get; set; }
    }
}
