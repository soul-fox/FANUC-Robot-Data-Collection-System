using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FanucDataCollector.Services.Product
{
    /// <summary>
    /// 产品绑定服务接口，定义了产品绑定相关的操作和方法
    /// 支持主会话和RecordingWindow的产品绑定（包括延迟绑定和继承）
    /// </summary>
    public interface IProductBindingService
    {
        /// <summary>
        /// 将产品绑定到主会话
        /// </summary>
        Task<bool> BindProductToSessionAsync(string sessionId, long productId, string source = "Manual");

        /// <summary>
        /// 将产品绑定到 RecordingWindow（EventSnapshot）
        /// </summary>
        Task<bool> BindProductToRecordingWindowAsync(long snapshotId, long productId, string source = "Manual");

        /// <summary>
        /// 根据设备名称获取当前活跃主会话的产品ID（用于 RecordingWindow 继承）
        /// </summary>
        Task<long?> GetCurrentProductIdByDeviceAsync(string deviceName);
    }
}
