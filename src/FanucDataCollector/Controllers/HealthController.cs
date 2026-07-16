using FanucDataCollector.Services.Monitoring;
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
        private readonly ILogger<HealthController> _logger;

        public HealthController(
            HealthMetricsService healthMetrics,
            ILogger<HealthController> logger)
        {
            _healthMetrics = healthMetrics;
            _logger = logger;
        }

        /// <summary>
        /// 获取系统健康指标
        /// </summary>
        [HttpGet("system")]
        public IActionResult GetSystemHealth()
        {
            try
            {
                var systemMetrics = _healthMetrics.GetCurrentSystemMetrics();

                return Ok(new
                {
                    success = true,
                    data = systemMetrics,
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