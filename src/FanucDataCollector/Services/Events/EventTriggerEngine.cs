using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace FanucDataCollector.Services.Events
{
    public class EventTriggerEngine
    {
        private readonly ChannelReader<object> _reader;
        private readonly ILogger<EventTriggerEngine> _logger;
        private CancellationTokenSource? _cts;

        public EventTriggerEngine(
            IEventPublisher publisher,
            ILogger<EventTriggerEngine> logger)
        {
            _logger = logger;
            // 从接口获取 InMemoryEventPublisher 的 Reader
            if (publisher is InMemoryEventPublisher inMemoryPublisher)
            {
                _reader = inMemoryPublisher.Reader;
            }
            else
            {
                throw new InvalidOperationException("当前只支持 InMemoryEventPublisher 作为事件发布器");
            }
        }

        /// <summary>
        /// 启动事件监听（在 Program.cs 中调用）
        /// </summary>
        public Task StartAsync(CancellationToken stoppingToken)
        {
            _cts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);

            _ = Task.Run(async () =>
            {
                _logger.LogInformation("EventTriggerEngine 已启动，开始监听信号变化事件...");

                await foreach (var @event in _reader.ReadAllAsync(_cts.Token))
                {
                    try
                    {
                        if (@event is SignalChangedEvent signalEvent)
                        {
                            // TODO: 后续在这里加入触发判断逻辑
                            _logger.LogInformation("收到信号变化事件: {Device} - {Signal} = {Value}",
                                signalEvent.DeviceName,
                                signalEvent.SignalName,
                                signalEvent.Value);
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "处理信号变化事件时发生异常");
                    }
                }
            }, _cts.Token);

            return Task.CompletedTask;
        }

        public void Stop()
        {
            _cts?.Cancel();
            _logger.LogInformation("EventTriggerEngine 已停止");
        }
    }
}
