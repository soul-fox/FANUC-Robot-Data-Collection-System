using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FanucDataCollector.Services.TimeSeries
{
    /// <summary>
    /// 时序数据点模型（支持多设备扩展）
    /// </summary>
    public class TimeSeriesPoint
    {
        public string Measurement { get; set; } = "robot_signal";

        /// <summary>
        /// 标签（用于分类和查询）
        /// </summary>
        public Dictionary<string, string> Tags { get; set; } = new();

        /// <summary>
        /// 字段（实际数值）
        /// </summary>
        public Dictionary<string, object> Fields { get; set; } = new();

        public DateTime Timestamp { get; set; } = DateTime.UtcNow;
    }
}
