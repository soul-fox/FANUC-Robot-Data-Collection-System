using FanucDataCollector.Services.Events;
using FanucDataCollector.Services.Monitoring;
using FanucDataCollector.Services.TimeSeries;
using Microsoft.AspNetCore.Mvc;

namespace FanucDataCollector.Controllers
{
    /// <summary>
    /// 系统健康监控 API
    /// </summary>
    [ApiController]
    [Route("api/health")]
    [Produces("application/json")]
    public class HealthController : ControllerBase
    {
        private readonly HealthMetricsService _healthMetrics;
        private readonly QueuedTimeSeriesWriter _timeSeriesWriter;
        private readonly InfluxWriteSpool _influxSpool;
        private readonly EventTriggerEngine _triggerEngine;
        private readonly ILogger<HealthController> _logger;

        public HealthController(
            HealthMetricsService healthMetrics,
            QueuedTimeSeriesWriter timeSeriesWriter,
            InfluxWriteSpool influxSpool,
            EventTriggerEngine triggerEngine,
            ILogger<HealthController> logger)
        {
            _healthMetrics = healthMetrics;
            _timeSeriesWriter = timeSeriesWriter;
            _influxSpool = influxSpool;
            _triggerEngine = triggerEngine;
            _logger = logger;
        }

        /// <summary>
        /// 获取系统健康指标（含 Influx writer / 触发引擎状态，便于判断是否丢数）
        /// </summary>
        [HttpGet("system")]
        public IActionResult GetSystemHealth()
        {
            try
            {
                var systemMetrics = _healthMetrics.GetCurrentSystemMetrics();

                // 保留原有 system 字段扁平结构，前端 Health 页仍可读 cpuUsagePercent 等；
                // 追加 writer / triggerEngine 供现场判断「刚才有没有丢数」。
                return Ok(new
                {
                    success = true,
                    data = new
                    {
                        workingSetMemoryMB = systemMetrics.WorkingSetMemoryMB,
                        privateMemoryMB = systemMetrics.PrivateMemoryMB,
                        cpuUsagePercent = systemMetrics.CpuUsagePercent,
                        threadCount = systemMetrics.ThreadCount,
                        handleCount = systemMetrics.HandleCount,
                        uptime = systemMetrics.Uptime,
                        startTime = systemMetrics.StartTime,
                        gen0Collections = systemMetrics.Gen0Collections,
                        gen1Collections = systemMetrics.Gen1Collections,
                        gen2Collections = systemMetrics.Gen2Collections,
                        totalMemoryMB = systemMetrics.TotalMemoryMB,
                        writer = new
                        {
                            pendingBatches = _timeSeriesWriter.PendingBatches,
                            pendingPoints = _timeSeriesWriter.PendingPoints,
                            queueCapacity = _timeSeriesWriter.QueueCapacity,
                            maxPendingPoints = _timeSeriesWriter.MaxPendingPoints,
                            spoolFiles = _influxSpool.PendingFileCount,
                            spoolEnabled = _influxSpool.Enabled,
                            dropped = _timeSeriesWriter.DroppedBatches,
                            spooled = _timeSeriesWriter.SpooledBatches,
                            downsampled = _timeSeriesWriter.DownsampledBatches,
                            circuitOpen = _timeSeriesWriter.IsCircuitOpen
                        },
                        triggerEngine = new
                        {
                            status = _triggerEngine.Status.ToString(),
                            lastError = _triggerEngine.LastError
                        }
                    },
                    message = "系统健康指标获取成功"
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "获取系统健康指标失败");
                return StatusCode(500, new
                {
                    success = false,
                    message = "获取系统健康指标失败：" + ex.Message
                });
            }
        }

        /// <summary>
        /// 获取所有设备健康指标
        /// </summary>
        [HttpGet("devices")]
        public IActionResult GetDeviceHealthList()
        {
            try
            {
                var deviceMetrics = _healthMetrics.GetAllDeviceMetrics();

                return Ok(new
                {
                    success = true,
                    data = deviceMetrics,
                    message = $"获取设备健康指标成功，共 {deviceMetrics.Count} 个设备"
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "获取设备健康指标失败");
                return StatusCode(500, new
                {
                    success = false,
                    message = "获取设备健康指标失败：" + ex.Message
                });
            }
        }

        /// <summary>
        /// 获取单个设备健康指标
        /// </summary>
        [HttpGet("devices/{deviceName}")]
        public IActionResult GetDeviceHealth(string deviceName)
        {
            try
            {
                var deviceMetrics = _healthMetrics.GetDeviceMetrics(deviceName);

                if (deviceMetrics == null)
                {
                    return NotFound(new
                    {
                        success = false,
                        message = "设备不存在"
                    });
                }

                return Ok(new
                {
                    success = true,
                    data = deviceMetrics,
                    message = "设备健康指标获取成功"
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "获取设备健康指标失败");
                return StatusCode(500, new
                {
                    success = false,
                    message = "获取设备健康指标失败：" + ex.Message
                });
            }
        }

        /// <summary>
        /// 获取系统健康简要信息（用于快速检查）
        /// </summary>
        [HttpGet("quick-check")]
        public IActionResult QuickHealthCheck()
        {
            try
            {
                var systemMetrics = _healthMetrics.GetCurrentSystemMetrics();
                var deviceMetrics = _healthMetrics.GetAllDeviceMetrics();

                var summary = new
                {
                    system = new
                    {
                        cpuUsagePercent = systemMetrics.CpuUsagePercent,
                        workingSetMemoryMB = systemMetrics.WorkingSetMemoryMB,
                        totalMemoryMB = systemMetrics.TotalMemoryMB,
                        uptime = systemMetrics.Uptime
                    },
                    devices = deviceMetrics.Select(d => new
                    {
                        deviceName = d.DeviceName,
                        isConnected = d.IsConnected,
                        writeSuccessRate = d.WriteSuccessRate,
                        totalExceptions = d.TotalExceptions
                    }).ToList(),
                    connectedDeviceCount = deviceMetrics.Count(d => d.IsConnected),
                    totalDeviceCount = deviceMetrics.Count,
                    timestamp = DateTime.UtcNow
                };

                return Ok(new
                {
                    success = true,
                    data = summary
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "快速健康检查失败");
                return StatusCode(500, new
                {
                    success = false,
                    message = "健康检查失败：" + ex.Message
                });
            }
        }
    }
}