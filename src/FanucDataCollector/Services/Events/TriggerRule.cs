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
        public string DeviceName { get; set; } = string.Empty;
        public long SignalConfigId { get; set; }
        public string SignalName { get; set; } = string.Empty;
        public string AddressType { get; set; } = string.Empty;
        public int Address { get; set; }
        public string TriggerCondition { get; set; } = "RisingEdge";
        public string? TriggerValue { get; set; }
        public int SessionTimeoutSeconds { get; set; } = 300;
    }
}
