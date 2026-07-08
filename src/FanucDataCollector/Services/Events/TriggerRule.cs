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
    }
}
