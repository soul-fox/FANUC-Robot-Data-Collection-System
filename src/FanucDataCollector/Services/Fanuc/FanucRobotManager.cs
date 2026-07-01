using FanucDataCollector.Options.Fanuc;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FanucDataCollector.Services.Fanuc
{
    /// <summary>
    /// 机器人通信管理器（支持多台机器人）
    /// </summary>
    public class FanucRobotManager
    {
        private readonly ILogger<FanucRobotManager> _logger;
        private readonly ConcurrentDictionary<string, FanucCommunication> _robots = new();

        public FanucRobotManager(ILogger<FanucRobotManager> logger)
        {
            _logger = logger;
        }

        /// <summary>
        /// 获取或创建指定机器人的通信对象
        /// </summary>
        public FanucCommunication GetOrCreate(FanucConfig config)
        {
            return _robots.GetOrAdd(config.DeviceName, name =>
            {
                var communication = new FanucCommunication(
                    Microsoft.Extensions.Logging.LoggerFactory.Create(builder =>
                        builder.AddConsole()).CreateLogger<FanucCommunication>());

                // 异步连接（这里简化处理，实际可在采集时再连接）
                _ = communication.ConnectAsync(config.Ip);

                _logger.LogInformation("已创建机器人通信对象 → {DeviceName} ({IP})", config.DeviceName, config.Ip);
                return communication;
            });
        }

        /// <summary>
        /// 获取指定机器人的通信对象
        /// </summary>
        public FanucCommunication? Get(string deviceName)
        {
            _robots.TryGetValue(deviceName, out var communication);
            return communication;
        }

        /// <summary>
        /// 断开所有机器人连接
        /// </summary>
        public void DisconnectAll()
        {
            foreach (var robot in _robots.Values)
            {
                robot.Disconnect();
            }
            _robots.Clear();
        }
    }
}
