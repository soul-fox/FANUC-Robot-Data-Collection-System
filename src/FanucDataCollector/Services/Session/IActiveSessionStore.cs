using FanucDataCollector.Services.Events;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FanucDataCollector.Services.Session
{
    public interface IActiveSessionStore
    {
        // ✅ 重要：这是唯一的数据源，EventTriggerEngine 和 ProductBindingService 共享
        ConcurrentDictionary<string, EventTriggerEngine.ProcessSession> ActiveSessions { get; }

        /// <summary>
        /// 根据设备名获取当前活跃会话
        /// </summary>
        EventTriggerEngine.ProcessSession? GetActiveSession(string deviceName);

        /// <summary>
        /// 新增：更新会话的产品绑定（供外部调用）
        /// </summary>
        /// <param name="sessionId"></param>
        /// <param name="productId"></param>
        void UpdateSessionProduct(string sessionId, long? productId);
    }
}
