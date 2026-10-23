using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace FanucDataCollector.Services.Events
{
    /// <summary>
    /// 基于Channel的内存事件发布器，用于在应用程序内部发布和订阅事件。
    /// </summary>
    public class InMemoryEventPublisher : IEventPublisher
    {
        private readonly Channel<object> _channel = Channel.CreateUnbounded<object>(new UnboundedChannelOptions
        {
            SingleReader = false,
            SingleWriter = false
        });

        private readonly object _extraLock = new();
        private readonly List<ChannelWriter<object>> _extraWriters = new();

        public ValueTask PublishAsync<T>(T @event, CancellationToken cancellationToken = default) where T : class
        {
            if (@event == null) return ValueTask.CompletedTask;

            FanOut(@event);
            return _channel.Writer.WriteAsync(@event, cancellationToken);
        }

        /// <summary>
        /// 额外订阅（不占用主 Channel 读者），供大屏过程记录等旁路消费。
        /// </summary>
        public ChannelReader<object> SubscribeExtra()
        {
            var ch = Channel.CreateUnbounded<object>(new UnboundedChannelOptions
            {
                SingleReader = true,
                SingleWriter = false
            });
            lock (_extraLock)
            {
                _extraWriters.Add(ch.Writer);
            }
            return ch.Reader;
        }

        private void FanOut(object @event)
        {
            ChannelWriter<object>[] writers;
            lock (_extraLock)
            {
                if (_extraWriters.Count == 0) return;
                writers = _extraWriters.ToArray();
            }
            foreach (var w in writers)
            {
                w.TryWrite(@event);
            }
        }

        /// <summary>
        /// 获取事件读取器（供 EventTriggerEngine 等消费者使用）
        /// </summary>
        public ChannelReader<object> Reader => _channel.Reader;
    }
}
