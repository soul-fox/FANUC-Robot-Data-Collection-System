using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FanucDataCollector.Services.Events
{
    public class SignalChangedEvent
    {
        public string DeviceName { get; init; } = string.Empty;
        public string SignalName { get; init; } = string.Empty;
        public string AddressType { get; init; } = string.Empty; // R, PR_JOINT, PR_WORLD, DO 等
        public int Address { get; init; }
        public object? Value { get; init; }
        public DateTime Timestamp { get; init; } = DateTime.UtcNow;
    }
}
