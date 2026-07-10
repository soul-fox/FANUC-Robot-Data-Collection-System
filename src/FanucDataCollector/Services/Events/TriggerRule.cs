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
    }
}
