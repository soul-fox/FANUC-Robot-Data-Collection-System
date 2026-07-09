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
        public ConcurrentDictionary<string, EventTriggerEngine.ProcessSession> ActiveSessions { get; }
        = new();

        public EventTriggerEngine.ProcessSession? GetActiveSession(string deviceName)
        {
            if (string.IsNullOrEmpty(deviceName))
                return null;

            return ActiveSessions.Values
                .FirstOrDefault(s => s.DeviceName.Equals(deviceName, StringComparison.OrdinalIgnoreCase));
        }
    }
}
