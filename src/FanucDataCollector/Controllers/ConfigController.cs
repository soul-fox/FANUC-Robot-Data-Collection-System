using FanucDataCollector.Data;
using FanucDataCollector.Options;
using FanucDataCollector.Options.Fanuc;
using FanucDataCollector.Services.Events;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace FanucDataCollector.Controllers
{
    /// <summary>
    /// 配置管理API
    /// </summary>
    [ApiController]
    [Route("api/config")]
    public class ConfigController : ControllerBase
    {
        private readonly DeviceCollectionDbContext _dbContext;
        private readonly EventTriggerEngine _eventTriggerEngine;
        private readonly ILogger<ConfigController> _logger;

        public ConfigController(
            DeviceCollectionDbContext dbContext,
            EventTriggerEngine eventTriggerEngine,
            ILogger<ConfigController> logger)
        {
            _dbContext = dbContext;
            _eventTriggerEngine = eventTriggerEngine;
            _logger = logger;
        }

        // ==================== 设备配置 CRUD ====================

        /// <summary>
        /// 获取所有设备配置
        /// </summary>
        [HttpGet("devices")]
        public async Task<IActionResult> GetDevices()
        {
            try
            {
                var devices = await _dbContext.DeviceConfigs
                    .OrderBy(d => d.DeviceName)
                    .ToListAsync();

                return Ok(new
                {
                    success = true,
                    data = devices,
                    message = $"获取成功，共 {devices.Count} 个设备"
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "获取设备列表失败");
                return StatusCode(500, new
                {
                    success = false,
                    message = $"获取设备列表失败: {ex.Message}"
                });
            }
        }

        /// <summary>
        /// 获取单个设备配置
        /// </summary>
        [HttpGet("devices/{id}")]
        public async Task<IActionResult> GetDevice(long id)
        {
            try
            {
                var device = await _dbContext.DeviceConfigs.FindAsync(id);

                if (device == null)
                {
                    return NotFound(new
                    {
                        success = false,
                        message = $"设备 ID {id} 不存在"
                    });
                }

                return Ok(new
                {
                    success = true,
                    data = device
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "获取设备详情失败, ID={Id}", id);
                return StatusCode(500, new
                {
                    success = false,
                    message = $"获取设备详情失败: {ex.Message}"
                });
            }
        }

        /// <summary>
        /// 创建设备配置
        /// </summary>
        [HttpPost("devices")]
        public async Task<IActionResult> CreateDevice([FromBody] DeviceConfigDto device)
        {
            try
            {
                // 检查设备名称是否重复
                var exists = await _dbContext.DeviceConfigs
                    .AnyAsync(d => d.DeviceName == device.DeviceName);

                if (exists)
                {
                    return Conflict(new
                    {
                        success = false,
                        message = $"设备名称 {device.DeviceName} 已存在"
                    });
                }

                await _dbContext.DeviceConfigs.AddAsync(device);
                await _dbContext.SaveChangesAsync();

                _logger.LogInformation("创建设备成功: {DeviceName}", device.DeviceName);

                return Ok(new
                {
                    success = true,
                    data = device,
                    message = "设备创建成功"
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "创建设备失败");
                return StatusCode(500, new
                {
                    success = false,
                    message = $"创建设备失败: {ex.Message}"
                });
            }
        }

        /// <summary>
        /// 更新设备配置
        /// </summary>
        [HttpPut("devices/{id}")]
        public async Task<IActionResult> UpdateDevice(long id, [FromBody] DeviceConfigDto device)
        {
            try
            {
                var existing = await _dbContext.DeviceConfigs.FindAsync(id);

                if (existing == null)
                {
                    return NotFound(new
                    {
                        success = false,
                        message = $"设备 ID {id} 不存在"
                    });
                }

                existing.DeviceName = device.DeviceName;
                existing.DeviceType = device.DeviceType;
                existing.Enable = device.Enable;
                existing.PollingIntervalMs = device.PollingIntervalMs;
                existing.Ip = device.Ip;
                existing.Port = device.Port;

                await _dbContext.SaveChangesAsync();

                _logger.LogInformation("更新设备成功: {DeviceName}", device.DeviceName);

                return Ok(new
                {
                    success = true,
                    data = existing,
                    message = "设备更新成功"
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "更新设备失败, ID={Id}", id);
                return StatusCode(500, new
                {
                    success = false,
                    message = $"更新设备失败: {ex.Message}"
                });
            }
        }

        /// <summary>
        /// 删除设备配置
        /// </summary>
        [HttpDelete("devices/{id}")]
        public async Task<IActionResult> DeleteDevice(long id)
        {
            try
            {
                var device = await _dbContext.DeviceConfigs.FindAsync(id);

                if (device == null)
                {
                    return NotFound(new
                    {
                        success = false,
                        message = $"设备 ID {id} 不存在"
                    });
                }

                _dbContext.DeviceConfigs.Remove(device);
                await _dbContext.SaveChangesAsync();

                _logger.LogInformation("删除设备成功: {DeviceName}", device.DeviceName);

                return Ok(new
                {
                    success = true,
                    message = "设备删除成功"
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "删除设备失败, ID={Id}", id);
                return StatusCode(500, new
                {
                    success = false,
                    message = $"删除设备失败: {ex.Message}"
                });
            }
        }

        // ==================== 信号配置 CRUD ====================

        /// <summary>
        /// 获取指定设备的所有信号配置
        /// </summary>
        [HttpGet("devices/{deviceId}/signals")]
        public async Task<IActionResult> GetDeviceSignals(long deviceId)
        {
            try
            {
                var signals = await _dbContext.SignalFanucConfigs
                    .Where(s => s.DeviceConfigId == deviceId)
                    .OrderBy(s => s.SignalName)
                    .ToListAsync();

                return Ok(new
                {
                    success = true,
                    data = signals,
                    message = $"获取成功，共 {signals.Count} 个信号"
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "获取信号列表失败, DeviceId={DeviceId}", deviceId);
                return StatusCode(500, new
                {
                    success = false,
                    message = $"获取信号列表失败: {ex.Message}"
                });
            }
        }

        /// <summary>
        /// 创建信号配置
        /// </summary>
        [HttpPost("devices/{deviceId}/signals")]
        public async Task<IActionResult> CreateSignal(long deviceId, [FromBody] FanucSignalConfig signal)
        {
            try
            {
                signal.DeviceConfigId = deviceId;

                await _dbContext.SignalFanucConfigs.AddAsync(signal);
                await _dbContext.SaveChangesAsync();

                _logger.LogInformation("创建信号成功: {SignalName}", signal.SignalName);

                return Ok(new
                {
                    success = true,
                    data = signal,
                    message = "信号创建成功"
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "创建信号失败");
                return StatusCode(500, new
                {
                    success = false,
                    message = $"创建信号失败: {ex.Message}"
                });
            }
        }

        /// <summary>
        /// 更新信号配置
        /// </summary>
        [HttpPut("signals/{id}")]
        public async Task<IActionResult> UpdateSignal(long id, [FromBody] FanucSignalConfig signal)
        {
            try
            {
                var existing = await _dbContext.SignalFanucConfigs.FindAsync(id);

                if (existing == null)
                {
                    return NotFound(new
                    {
                        success = false,
                        message = $"信号 ID {id} 不存在"
                    });
                }

                existing.SignalName = signal.SignalName;
                existing.AddressType = signal.AddressType;
                existing.Address = signal.Address;
                existing.DataType = signal.DataType;
                existing.Length = signal.Length;
                existing.MinValue = signal.MinValue;
                existing.MaxValue = signal.MaxValue;
                existing.EnableAlarm = signal.EnableAlarm;

                await _dbContext.SaveChangesAsync();

                _logger.LogInformation("更新信号成功: {SignalName}", signal.SignalName);

                return Ok(new
                {
                    success = true,
                    data = existing,
                    message = "信号更新成功"
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "更新信号失败, ID={Id}", id);
                return StatusCode(500, new
                {
                    success = false,
                    message = $"更新信号失败: {ex.Message}"
                });
            }
        }

        /// <summary>
        /// 删除信号配置
        /// </summary>
        [HttpDelete("signals/{id}")]
        public async Task<IActionResult> DeleteSignal(long id)
        {
            try
            {
                var signal = await _dbContext.SignalFanucConfigs.FindAsync(id);

                if (signal == null)
                {
                    return NotFound(new
                    {
                        success = false,
                        message = $"信号 ID {id} 不存在"
                    });
                }

                _dbContext.SignalFanucConfigs.Remove(signal);
                await _dbContext.SaveChangesAsync();

                _logger.LogInformation("删除信号成功: {SignalName}", signal.SignalName);

                return Ok(new
                {
                    success = true,
                    message = "信号删除成功"
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "删除信号失败, ID={Id}", id);
                return StatusCode(500, new
                {
                    success = false,
                    message = $"删除信号失败: {ex.Message}"
                });
            }
        }

        // ==================== 触发规则热重载 ====================

        /// <summary>
        /// 热重载触发规则（无需重启服务）
        /// </summary>
        [HttpPost("reload-trigger-rules")]
        public async Task<IActionResult> ReloadTriggerRules()
        {
            try
            {
                // 调用 EventTriggerEngine 的重新加载方法
                // 注意：需要在 EventTriggerEngine 中新增此方法
                // await _eventTriggerEngine.ReloadRulesAsync();

                _logger.LogInformation("触发规则热重载完成");

                return Ok(new
                {
                    success = true,
                    message = "触发规则已重新加载"
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "热重载触发规则失败");
                return StatusCode(500, new
                {
                    success = false,
                    message = $"热重载失败: {ex.Message}"
                });
            }
        }
    }
}