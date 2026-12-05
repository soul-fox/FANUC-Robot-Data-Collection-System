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
        /// <summary>心跳专用连接（独立 STA 队列，不与采集读写抢同一队列）。</summary>
        private readonly ConcurrentDictionary<string, FanucCommunication> _heartbeatRobots = new();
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

        /// <summary>心跳专用第二连接（独立 STA 线程/队列）。</summary>
        public FanucCommunication GetOrCreateHeartbeat(FanucConfig config)
        {
            return _heartbeatRobots.GetOrAdd(config.DeviceName, _ =>
            {
                var communication = new FanucCommunication(
                    _communicationLogger,
                    _configuration);
                _logger.LogInformation("已创建机器人心跳通道 → {DeviceName} ({IP})", config.DeviceName, config.Ip);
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

        public FanucCommunication? GetHeartbeat(string deviceName)
        {
            _heartbeatRobots.TryGetValue(deviceName, out var communication);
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

        public async Task<bool> EnsureHeartbeatConnectedAsync(FanucConfig config)
        {
            var communication = GetOrCreateHeartbeat(config);
            if (communication.IsConnected)
                return true;

            _logger.LogInformation("正在连接机器人心跳通道 → {DeviceName} ({IP})", config.DeviceName, config.Ip);
            var connected = await communication.ConnectAsync(config.Ip);
            if (connected)
                _logger.LogInformation("机器人心跳通道连接成功 → {DeviceName}", config.DeviceName);
            else
                _logger.LogWarning("机器人心跳通道连接失败 → {DeviceName} ({IP})", config.DeviceName, config.Ip);
            return connected;
        }

        /// <summary>
        /// 断开指定机器人连接并移除缓存
        /// </summary>
        public void Disconnect(string deviceName)
        {
            if (string.IsNullOrWhiteSpace(deviceName))
                return;

            if (_robots.TryRemove(deviceName, out var communication))
            {
                try
                {
                    communication.Disconnect();
                    communication.Dispose();
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "断开机器人时异常 → {DeviceName}", deviceName);
                }

                _logger.LogInformation("已断开机器人连接 → {DeviceName}", deviceName);
            }
        }

        public void DisconnectHeartbeat(string deviceName)
        {
            if (string.IsNullOrWhiteSpace(deviceName))
                return;

            if (_heartbeatRobots.TryRemove(deviceName, out var communication))
            {
                try
                {
                    communication.Disconnect();
                    communication.Dispose();
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "断开机器人心跳通道时异常 → {DeviceName}", deviceName);
                }
            }
        }

        /// <summary>
        /// 断开所有机器人连接
        /// </summary>
        public void DisconnectAll()
        {
            foreach (var kv in _robots)
            {
                try
                {
                    kv.Value.Disconnect();
                    kv.Value.Dispose();
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "断开机器人时异常 → {DeviceName}", kv.Key);
                }
            }
            _robots.Clear();

            foreach (var kv in _heartbeatRobots)
            {
                try
                {
                    kv.Value.Disconnect();
                    kv.Value.Dispose();
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "断开机器人心跳通道时异常 → {DeviceName}", kv.Key);
                }
            }
            _heartbeatRobots.Clear();
            _logger.LogInformation("已断开所有机器人连接（含心跳通道）");
        }
    }
}
