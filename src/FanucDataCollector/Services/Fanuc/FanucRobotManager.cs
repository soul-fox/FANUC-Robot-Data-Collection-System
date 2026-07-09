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
        private readonly IConfiguration _configuration;   // 新增
        private readonly ILogger<FanucCommunication> _communicationLogger;

        public FanucRobotManager(ILogger<FanucRobotManager> logger, IConfiguration configuration, ILogger<FanucCommunication> communicationLogger)
        {
            _logger = logger;
            _configuration = configuration;
            _communicationLogger = communicationLogger;
        }

        /// <summary>
        /// 获取或创建指定机器人的通信对象
        /// </summary>
        public FanucCommunication GetOrCreate(FanucConfig config)
        {
            return _robots.GetOrAdd(config.DeviceName, name =>
            {
                // ✅ 使用 DI 注入的 Logger，走 Serilog 管道，无资源泄漏
                var communication = new FanucCommunication(
                    _communicationLogger,
                    _configuration);                    // 传入配置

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
        /// 确保机器人已连接（推荐在采集启动时调用一次）
        /// </summary>
        public async Task<bool> EnsureConnectedAsync(FanucConfig config)
        {
            var communication = GetOrCreate(config);

            if (communication.IsConnected)
                return true;

            _logger.LogInformation("正在连接机器人 → {DeviceName} ({IP})", config.DeviceName, config.Ip);
            bool connected = await communication.ConnectAsync(config.Ip);

            if (connected)
            {
                _logger.LogInformation("机器人连接成功 → {DeviceName}", config.DeviceName);
            }
            else
            {
                _logger.LogWarning("机器人连接失败 → {DeviceName} ({IP})", config.DeviceName, config.Ip);
            }

            return connected;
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
            _logger.LogInformation("已断开所有机器人连接");
        }
    }
}
