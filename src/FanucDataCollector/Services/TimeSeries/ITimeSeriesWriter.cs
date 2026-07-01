using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FanucDataCollector.Services.TimeSeries
{
    /// <summary>
    /// 时序数据写入服务接口（支持多设备扩展）
    /// </summary>
    public interface ITimeSeriesWriter
    {
        /// <summary>
        /// 写入单条数据点
        /// </summary>
        Task WritePointAsync(TimeSeriesPoint point, CancellationToken cancellationToken = default);

        /// <summary>
        /// 批量写入数据点
        /// </summary>
        Task WritePointsAsync(IEnumerable<TimeSeriesPoint> points, CancellationToken cancellationToken = default);
    }
}
