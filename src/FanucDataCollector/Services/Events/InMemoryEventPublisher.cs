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

        public ValueTask PublishAsync<T>(T @event, CancellationToken cancellationToken = default) where T : class
        {
            if (@event == null) return ValueTask.CompletedTask;

            return _channel.Writer.WriteAsync(@event, cancellationToken);
        }

        /// <summary>
        /// 获取事件读取器（供 EventTriggerEngine 等消费者使用）
        /// </summary>
        public ChannelReader<object> Reader => _channel.Reader;
    }
}
