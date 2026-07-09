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
        ConcurrentDictionary<string, EventTriggerEngine.ProcessSession> ActiveSessions { get; }

        /// <summary>
        /// 根据设备名获取当前活跃会话
        /// </summary>
        EventTriggerEngine.ProcessSession? GetActiveSession(string deviceName);
    }
}
