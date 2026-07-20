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
        /// 获取指定设备的所有信号配置（当前：FANUC 读 signal_fanucconfigs；其它类型明确提示）
        /// </summary>
        [HttpGet("devices/{deviceId}/signals")]
        public async Task<IActionResult> GetDeviceSignals(long deviceId)
        {
            try
            {
                var device = await _dbContext.DeviceConfigs.FindAsync(deviceId);
                if (device == null)
                {
                    return NotFound(new
                    {
                        success = false,
                        message = $"设备 ID {deviceId} 不存在"
                    });
                }

                var deviceType = (device.DeviceType ?? string.Empty).Trim().ToUpperInvariant();

                // 多设备扩展点：按 DeviceType 分发表；目前仅 FANUC 有信号表
                if (deviceType is "FANUC" or "")
                {
                    var signals = await _dbContext.SignalFanucConfigs
                        .Where(s => s.DeviceConfigId == deviceId)
                        .OrderBy(s => s.Id)
                        .ToListAsync();

                    return Ok(new
                    {
                        success = true,
                        data = signals,
                        message = $"获取成功，共 {signals.Count} 个信号",
                        deviceType = string.IsNullOrEmpty(deviceType) ? "FANUC" : device.DeviceType
                    });
                }

                return Ok(new
                {
                    success = true,
                    data = Array.Empty<object>(),
                    message = $"设备类型 {device.DeviceType} 的信号配置尚未接入（仅 FANUC 已支持），请勿当作“查询失败”",
                    deviceType = device.DeviceType,
                    supported = false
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
                var device = await _dbContext.DeviceConfigs.FindAsync(deviceId);
                if (device == null)
                {
                    return NotFound(new
                    {
                        success = false,
                        message = $"设备 ID {deviceId} 不存在"
                    });
                }

                var deviceType = (device.DeviceType ?? string.Empty).Trim().ToUpperInvariant();
                if (deviceType is not ("FANUC" or ""))
                {
                    return BadRequest(new
                    {
                        success = false,
                        message = $"设备类型 {device.DeviceType} 暂不支持在信号表中写入，请等待对应类型信号模型接入"
                    });
                }

                if (signal == null || string.IsNullOrWhiteSpace(signal.SignalName))
                {
                    return BadRequest(new
                    {
                        success = false,
                        message = "信号名称不能为空"
                    });
                }

                signal.Id = 0;
                signal.DeviceConfigId = deviceId;

                await _dbContext.SignalFanucConfigs.AddAsync(signal);
                await _dbContext.SaveChangesAsync();

                _logger.LogInformation("创建信号成功: {SignalName}, DeviceId={DeviceId}, Type={Type}",
                    signal.SignalName, deviceId, device.DeviceType);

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

        // ==================== 触发规则 CRUD ====================

        /// <summary>
        /// 获取全部触发规则
        /// </summary>
        [HttpGet("trigger-rules")]
        public async Task<IActionResult> GetTriggerRules()
        {
            try
            {
                var rules = await _dbContext.TriggerRules
                    .OrderBy(r => r.Id)
                    .ToListAsync();

                return Ok(new
                {
                    success = true,
                    data = rules,
                    message = $"获取成功，共 {rules.Count} 条规则"
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "获取触发规则列表失败");
                return StatusCode(500, new
                {
                    success = false,
                    message = $"获取触发规则失败: {ex.Message}"
                });
            }
        }

        /// <summary>
        /// 获取单条触发规则
        /// </summary>
        [HttpGet("trigger-rules/{id:long}")]
        public async Task<IActionResult> GetTriggerRule(long id)
        {
            try
            {
                var rule = await _dbContext.TriggerRules.FindAsync(id);
                if (rule == null)
                {
                    return NotFound(new
                    {
                        success = false,
                        message = $"触发规则 ID {id} 不存在"
                    });
                }

                return Ok(new
                {
                    success = true,
                    data = rule
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "获取触发规则失败, ID={Id}", id);
                return StatusCode(500, new
                {
                    success = false,
                    message = $"获取触发规则失败: {ex.Message}"
                });
            }
        }

        /// <summary>
        /// 创建触发规则
        /// </summary>
        [HttpPost("trigger-rules")]
        public async Task<IActionResult> CreateTriggerRule([FromBody] TriggerRuleEntity rule)
        {
            try
            {
                if (rule == null)
                {
                    return BadRequest(new { success = false, message = "请求体不能为空" });
                }

                if (string.IsNullOrWhiteSpace(rule.DeviceType))
                {
                    return BadRequest(new { success = false, message = "设备类型不能为空" });
                }

                if (rule.SignalConfigId <= 0)
                {
                    return BadRequest(new { success = false, message = "信号配置 ID 无效" });
                }

                // 当前 FANUC 信号表校验；后续按多设备类型扩展
                var deviceType = rule.DeviceType.Trim().ToUpperInvariant();
                if (deviceType is "FANUC" or "")
                {
                    var signalExists = await _dbContext.SignalFanucConfigs
                        .AnyAsync(s => s.Id == rule.SignalConfigId);
                    if (!signalExists)
                    {
                        return BadRequest(new
                        {
                            success = false,
                            message = $"信号配置 ID {rule.SignalConfigId} 不存在"
                        });
                    }
                }

                var now = DateTime.UtcNow;
                rule.Id = 0;
                rule.DeviceType = rule.DeviceType.Trim();
                rule.RulePurpose = string.IsNullOrWhiteSpace(rule.RulePurpose)
                    ? "MainSession"
                    : rule.RulePurpose;
                rule.TriggerCondition = string.IsNullOrWhiteSpace(rule.TriggerCondition)
                    ? "RisingEdge"
                    : rule.TriggerCondition;
                if (rule.SessionTimeoutSeconds <= 0)
                {
                    rule.SessionTimeoutSeconds = 300;
                }
                rule.ProductAcquisitionStrategy = NormalizeJsonColumn(rule.ProductAcquisitionStrategy);
                rule.ParameterMapping = NormalizeJsonColumn(rule.ParameterMapping);
                rule.RecordSignals = NormalizeJsonColumn(rule.RecordSignals);
                rule.CreatedAt = now;
                rule.UpdatedAt = now;

                await _dbContext.TriggerRules.AddAsync(rule);
                await _dbContext.SaveChangesAsync();

                await _eventTriggerEngine.ReloadRulesAsync();

                _logger.LogInformation(
                    "创建触发规则成功: Id={Id}, Purpose={Purpose}, SignalId={SignalId}",
                    rule.Id, rule.RulePurpose, rule.SignalConfigId);

                return Ok(new
                {
                    success = true,
                    data = rule,
                    message = "触发规则创建成功"
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "创建触发规则失败");
                return StatusCode(500, new
                {
                    success = false,
                    message = $"创建触发规则失败: {ex.Message}"
                });
            }
        }

        /// <summary>
        /// 更新触发规则
        /// </summary>
        [HttpPut("trigger-rules/{id:long}")]
        public async Task<IActionResult> UpdateTriggerRule(long id, [FromBody] TriggerRuleEntity rule)
        {
            try
            {
                var existing = await _dbContext.TriggerRules.FindAsync(id);
                if (existing == null)
                {
                    return NotFound(new
                    {
                        success = false,
                        message = $"触发规则 ID {id} 不存在"
                    });
                }

                if (rule == null)
                {
                    return BadRequest(new { success = false, message = "请求体不能为空" });
                }

                if (rule.SignalConfigId <= 0)
                {
                    return BadRequest(new { success = false, message = "信号配置 ID 无效" });
                }

                existing.DeviceType = string.IsNullOrWhiteSpace(rule.DeviceType)
                    ? existing.DeviceType
                    : rule.DeviceType.Trim();
                existing.SignalConfigId = rule.SignalConfigId;
                existing.EnableTrigger = rule.EnableTrigger;
                existing.RulePurpose = string.IsNullOrWhiteSpace(rule.RulePurpose)
                    ? existing.RulePurpose
                    : rule.RulePurpose;
                existing.TriggerCondition = string.IsNullOrWhiteSpace(rule.TriggerCondition)
                    ? existing.TriggerCondition
                    : rule.TriggerCondition;
                existing.TriggerOperator = rule.TriggerOperator;
                existing.TriggerThreshold = rule.TriggerThreshold;
                existing.TriggerValue = rule.TriggerValue;
                // MySQL JSON 列不能写空字符串
                existing.RecordSignals = NormalizeJsonColumn(rule.RecordSignals);
                existing.SessionTimeoutSeconds = rule.SessionTimeoutSeconds > 0
                    ? rule.SessionTimeoutSeconds
                    : existing.SessionTimeoutSeconds;
                existing.Description = rule.Description;
                existing.ProductAcquisitionStrategy = NormalizeJsonColumn(rule.ProductAcquisitionStrategy);
                existing.ParameterMapping = NormalizeJsonColumn(rule.ParameterMapping);
                // 仅在请求显式携带 AlarmConfig 时更新，避免触发规则页保存时清空报警阈值页配置
                if (rule.AlarmConfig != null)
                {
                    existing.AlarmConfig = NormalizeJsonColumn(rule.AlarmConfig);
                }
                existing.UpdatedAt = DateTime.UtcNow;

                await _dbContext.SaveChangesAsync();

                await _eventTriggerEngine.ReloadRulesAsync();

                _logger.LogInformation("更新触发规则成功: Id={Id}", id);

                return Ok(new
                {
                    success = true,
                    data = existing,
                    message = "触发规则更新成功"
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "更新触发规则失败, ID={Id}", id);
                return StatusCode(500, new
                {
                    success = false,
                    message = $"更新触发规则失败: {ex.Message}"
                });
            }
        }

        /// <summary>
        /// 删除触发规则
        /// </summary>
        [HttpDelete("trigger-rules/{id:long}")]
        public async Task<IActionResult> DeleteTriggerRule(long id)
        {
            try
            {
                var rule = await _dbContext.TriggerRules.FindAsync(id);
                if (rule == null)
                {
                    return NotFound(new
                    {
                        success = false,
                        message = $"触发规则 ID {id} 不存在"
                    });
                }

                _dbContext.TriggerRules.Remove(rule);
                await _dbContext.SaveChangesAsync();

                await _eventTriggerEngine.ReloadRulesAsync();

                _logger.LogInformation("删除触发规则成功: Id={Id}", id);

                return Ok(new
                {
                    success = true,
                    message = "触发规则删除成功"
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "删除触发规则失败, ID={Id}", id);
                return StatusCode(500, new
                {
                    success = false,
                    message = $"删除触发规则失败: {ex.Message}"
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
                await _eventTriggerEngine.ReloadRulesAsync();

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

        /// <summary>
        /// MySQL JSON 列不能写入空字符串；无效/空白统一为 null。
        /// </summary>
        private static string? NormalizeJsonColumn(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return null;

            try
            {
                using var _ = System.Text.Json.JsonDocument.Parse(value);
                return value;
            }
            catch (System.Text.Json.JsonException)
            {
                return null;
            }
        }
    }
}