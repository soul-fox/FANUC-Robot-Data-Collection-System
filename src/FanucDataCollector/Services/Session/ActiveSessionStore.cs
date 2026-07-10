using FanucDataCollector.Services.Events;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FanucDataCollector.Services.Session
{
    public class ActiveSessionStore : IActiveSessionStore
    {
        // ✅ 这是系统中唯一的活跃会话存储
        public ConcurrentDictionary<string, EventTriggerEngine.ProcessSession> ActiveSessions { get; }
            = new ConcurrentDictionary<string, EventTriggerEngine.ProcessSession>();

        public EventTriggerEngine.ProcessSession? GetActiveSession(string deviceName)
        {
            if (string.IsNullOrEmpty(deviceName))
                return null;

            return ActiveSessions.Values
                .FirstOrDefault(s => s.DeviceName.Equals(deviceName, StringComparison.OrdinalIgnoreCase));
        }

        // ✅ 新增：更新会话的产品绑定
        public void UpdateSessionProduct(string sessionId, long? productId)
        {
            if (ActiveSessions.TryGetValue(sessionId, out var session))
            {
                session.ProductId = productId;
            }
        }
    }
}
