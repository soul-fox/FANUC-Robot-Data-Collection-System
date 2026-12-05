using FanucDataCollector.Controllers.Models;
using FanucDataCollector.Data;
using FanucDataCollector.Options;
using FanucDataCollector.Options.Fanuc;
using FanucDataCollector.Options.Siemens;
using FanucDataCollector.Services;
using FanucDataCollector.Services.Common;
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
        private readonly DeviceCollectionOrchestrator _collectionOrchestrator;
        private readonly IMySqlAutoIncrementReseedService _reseed;
        private readonly ILogger<ConfigController> _logger;

        public ConfigController(
            DeviceCollectionDbContext dbContext,
            EventTriggerEngine eventTriggerEngine,
            DeviceCollectionOrchestrator collectionOrchestrator,
            IMySqlAutoIncrementReseedService reseed,
            ILogger<ConfigController> logger)
        {
            _dbContext = dbContext;
            _eventTriggerEngine = eventTriggerEngine;
            _collectionOrchestrator = collectionOrchestrator;
            _reseed = reseed;
            _logger = logger;
        }

        // ==================== 设备配置 CRUD ====================

        /// <summary>
        /// 当前正在采集的设备名列表（热启停状态）
        /// </summary>
        [HttpGet("devices/runtime")]
        public IActionResult GetDevicesRuntime()
        {
            var running = _collectionOrchestrator.GetRunningDeviceNames();
            return Ok(new
            {
                success = true,
                data = running,
                message = $"当前采集中 {running.Count} 台设备"
            });
        }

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

                var running = new HashSet<string>(
                    _collectionOrchestrator.GetRunningDeviceNames(),
                    StringComparer.OrdinalIgnoreCase);

                var data = devices.Select(d => new
                {
                    d.Id,
                    d.DeviceType,
                    d.DeviceName,
                    d.Enable,
                    d.PollingIntervalMs,
                    d.Ip,
                    d.Port,
                    d.Rack,
                    d.Slot,
                    d.HeartbeatEnable,
                    d.HeartbeatIntervalMs,
                    d.HeartbeatSignalConfigId,
                    d.HeartbeatMode,
                    d.HeartbeatValue,
                    d.HeartbeatValueAlt,
                    isCollecting = running.Contains(d.DeviceName)
                }).ToList();

                return Ok(new
                {
                    success = true,
                    data,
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

                NormalizeHeartbeatFields(device);
                await _dbContext.DeviceConfigs.AddAsync(device);
                await _dbContext.SaveChangesAsync();

                // 热启动放到后台，避免 PLC 连接/采集初始化阻塞 HTTP（否则前端保存一直转圈）
                if (device.Enable)
                {
                    ScheduleApplyEnable(device.DeviceName, true);
                }

                _logger.LogInformation("创建设备成功: {DeviceName}, Enable={Enable}", device.DeviceName, device.Enable);

                return Ok(new
                {
                    success = true,
                    data = device,
                    message = device.Enable
                        ? "设备创建成功，正在后台启动采集"
                        : "设备创建成功（未启用，未启动采集）",
                    isCollecting = _collectionOrchestrator.IsRunning(device.DeviceName)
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

                var previousName = existing.DeviceName;
                var previousEnable = existing.Enable;

                existing.DeviceName = device.DeviceName;
                existing.DeviceType = device.DeviceType;
                existing.Enable = device.Enable;
                existing.PollingIntervalMs = device.PollingIntervalMs;
                existing.Ip = device.Ip;
                existing.Port = device.Port;
                existing.Rack = device.Rack;
                existing.Slot = device.Slot;
                existing.HeartbeatEnable = device.HeartbeatEnable;
                existing.HeartbeatIntervalMs = device.HeartbeatIntervalMs;
                existing.HeartbeatSignalConfigId = device.HeartbeatSignalConfigId;
                existing.HeartbeatMode = device.HeartbeatMode;
                existing.HeartbeatValue = device.HeartbeatValue;
                existing.HeartbeatValueAlt = device.HeartbeatValueAlt;
                NormalizeHeartbeatFields(existing);

                await _dbContext.SaveChangesAsync();

                var nameToStart = existing.DeviceName;
                var enableToApply = existing.Enable;
                var oldName = previousName;

                // 启停采集异步执行，避免连接 PLC/机器人时卡住保存接口
                _ = Task.Run(async () =>
                {
                    try
                    {
                        if (!string.Equals(oldName, nameToStart, StringComparison.OrdinalIgnoreCase))
                        {
                            try { await _collectionOrchestrator.StopDeviceAsync(oldName); }
                            catch (Exception ex) { _logger.LogWarning(ex, "停止旧设备名采集失败: {Device}", oldName); }
                        }

                        await _collectionOrchestrator.ApplyDeviceEnableStateAsync(nameToStart, enableToApply);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "设备配置已保存但热启停采集失败: {Device}", nameToStart);
                    }
                });

                var msg = existing.Enable
                    ? "设备已更新，采集状态正在后台应用"
                    : "设备已更新并禁用，采集停止指令已提交";

                _logger.LogInformation(
                    "更新设备成功: {DeviceName}, Enable={Enable}->{NewEnable}",
                    existing.DeviceName, previousEnable, existing.Enable);

                return Ok(new
                {
                    success = true,
                    data = existing,
                    message = msg,
                    isCollecting = _collectionOrchestrator.IsRunning(existing.DeviceName)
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

                var deviceName = device.DeviceName;

                try
                {
                    await _collectionOrchestrator.StopDeviceAsync(deviceName);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "删除前停止采集失败: {Device}", deviceName);
                }

                _dbContext.DeviceConfigs.Remove(device);
                await _dbContext.SaveChangesAsync();

                _logger.LogInformation("删除设备成功: {DeviceName}", deviceName);

                return Ok(new
                {
                    success = true,
                    message = "设备删除成功，相关采集已停止"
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
        /// 获取指定设备的所有信号配置（按 DeviceType 分表）
        /// </summary>
        [HttpGet("devices/{deviceId}/signals")]
        public async Task<IActionResult> GetDeviceSignals(long deviceId)
        {
            try
            {
                var device = await _dbContext.DeviceConfigs.FindAsync(deviceId);
                if (device == null)
                {
                    return NotFound(new { success = false, message = $"设备 ID {deviceId} 不存在" });
                }

                var deviceType = NormalizeDeviceType(device.DeviceType);

                if (deviceType == "FANUC")
                {
                    var signals = await _dbContext.SignalFanucConfigs
                        .Where(s => s.DeviceConfigId == deviceId)
                        .OrderBy(s => s.Id)
                        .ToListAsync();
                    var data = signals.Select(s => DeviceSignalMapper.FromFanuc(s, "FANUC")).ToList();
                    return Ok(new
                    {
                        success = true,
                        data,
                        message = $"获取成功，共 {data.Count} 个信号",
                        deviceType = "FANUC",
                        supported = true
                    });
                }

                if (deviceType == "SIEMENS_S7")
                {
                    var signals = await _dbContext.SignalSiemensConfigs
                        .Where(s => s.DeviceConfigId == deviceId)
                        .OrderBy(s => s.Id)
                        .ToListAsync();
                    var data = signals.Select(DeviceSignalMapper.FromSiemens).ToList();
                    return Ok(new
                    {
                        success = true,
                        data,
                        message = $"获取成功，共 {data.Count} 个信号",
                        deviceType = "SIEMENS_S7",
                        supported = true
                    });
                }

                return Ok(new
                {
                    success = true,
                    data = Array.Empty<object>(),
                    message = $"设备类型 {device.DeviceType} 的信号配置尚未接入",
                    deviceType = device.DeviceType,
                    supported = false
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "获取信号列表失败, DeviceId={DeviceId}", deviceId);
                return StatusCode(500, new { success = false, message = $"获取信号列表失败: {ex.Message}" });
            }
        }

        /// <summary>创建信号配置（按设备类型写入对应表）</summary>
        [HttpPost("devices/{deviceId}/signals")]
        public async Task<IActionResult> CreateSignal(long deviceId, [FromBody] DeviceSignalDto signal)
        {
            try
            {
                var device = await _dbContext.DeviceConfigs.FindAsync(deviceId);
                if (device == null)
                    return NotFound(new { success = false, message = $"设备 ID {deviceId} 不存在" });

                if (signal == null || string.IsNullOrWhiteSpace(signal.SignalName))
                    return BadRequest(new { success = false, message = "信号名称不能为空" });

                var deviceType = NormalizeDeviceType(device.DeviceType);
                signal.DeviceConfigId = deviceId;
                signal.DeviceType = deviceType;

                if (deviceType == "FANUC")
                {
                    var entity = new FanucSignalConfig { DeviceConfigId = deviceId };
                    DeviceSignalMapper.ApplyToFanuc(entity, signal);
                    await _dbContext.SignalFanucConfigs.AddAsync(entity);
                    await _dbContext.SaveChangesAsync();
                    return Ok(new
                    {
                        success = true,
                        data = DeviceSignalMapper.FromFanuc(entity),
                        message = "信号创建成功"
                    });
                }

                if (deviceType == "SIEMENS_S7")
                {
                    var entity = new SiemensSignalConfig { DeviceConfigId = deviceId };
                    DeviceSignalMapper.ApplyToSiemens(entity, signal);
                    await _dbContext.SignalSiemensConfigs.AddAsync(entity);
                    await _dbContext.SaveChangesAsync();
                    return Ok(new
                    {
                        success = true,
                        data = DeviceSignalMapper.FromSiemens(entity),
                        message = "信号创建成功"
                    });
                }

                return BadRequest(new
                {
                    success = false,
                    message = $"设备类型 {device.DeviceType} 暂不支持信号配置"
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "创建信号失败");
                return StatusCode(500, new { success = false, message = $"创建信号失败: {ex.Message}" });
            }
        }

        /// <summary>
        /// 更新信号。Fanuc / Siemens 分表自增 ID 可能重叠，必须按 deviceType（或 deviceConfigId）路由，禁止先 Fanuc 后 Siemens 盲查。
        /// </summary>
        [HttpPut("signals/{id}")]
        public async Task<IActionResult> UpdateSignal(long id, [FromBody] DeviceSignalDto signal)
        {
            try
            {
                if (signal == null || string.IsNullOrWhiteSpace(signal.SignalName))
                    return BadRequest(new { success = false, message = "信号名称不能为空" });

                var tableType = await ResolveSignalTableTypeAsync(id, signal.DeviceType, signal.DeviceConfigId);
                if (tableType == null)
                    return NotFound(new { success = false, message = $"信号 ID {id} 不存在" });
                if (tableType == AmbiguousSignalTable)
                    return BadRequest(new
                    {
                        success = false,
                        message = $"信号 ID {id} 在 FANUC 与 SIEMENS 信号表中均存在，请传 deviceType 或 deviceConfigId"
                    });

                if (tableType == "SIEMENS_S7")
                {
                    var s7 = await _dbContext.SignalSiemensConfigs.FindAsync(id);
                    if (s7 == null)
                        return NotFound(new { success = false, message = $"西门子信号 ID {id} 不存在" });

                    DeviceSignalMapper.ApplyToSiemens(s7, signal);
                    await _dbContext.SaveChangesAsync();
                    return Ok(new
                    {
                        success = true,
                        data = DeviceSignalMapper.FromSiemens(s7),
                        message = "信号更新成功"
                    });
                }

                if (tableType == "FANUC")
                {
                    var fanuc = await _dbContext.SignalFanucConfigs.FindAsync(id);
                    if (fanuc == null)
                        return NotFound(new { success = false, message = $"FANUC 信号 ID {id} 不存在" });

                    DeviceSignalMapper.ApplyToFanuc(fanuc, signal);
                    await _dbContext.SaveChangesAsync();
                    return Ok(new
                    {
                        success = true,
                        data = DeviceSignalMapper.FromFanuc(fanuc),
                        message = "信号更新成功"
                    });
                }

                return BadRequest(new { success = false, message = $"设备类型 {tableType} 暂不支持信号更新" });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "更新信号失败, ID={Id}", id);
                return StatusCode(500, new { success = false, message = $"更新信号失败: {ex.Message}" });
            }
        }

        /// <summary>删除信号（同上，按 deviceType 路由，避免跨表误删）</summary>
        [HttpDelete("signals/{id}")]
        public async Task<IActionResult> DeleteSignal(long id, [FromQuery] string? deviceType = null, [FromQuery] long? deviceConfigId = null)
        {
            try
            {
                var tableType = await ResolveSignalTableTypeAsync(id, deviceType, deviceConfigId ?? 0);
                if (tableType == null)
                    return NotFound(new { success = false, message = $"信号 ID {id} 不存在" });
                if (tableType == AmbiguousSignalTable)
                    return BadRequest(new
                    {
                        success = false,
                        message = $"信号 ID {id} 在 FANUC 与 SIEMENS 信号表中均存在，请传 deviceType 或 deviceConfigId"
                    });

                if (tableType == "SIEMENS_S7")
                {
                    var s7 = await _dbContext.SignalSiemensConfigs.FindAsync(id);
                    if (s7 == null)
                        return NotFound(new { success = false, message = $"西门子信号 ID {id} 不存在" });
                    _dbContext.SignalSiemensConfigs.Remove(s7);
                    await _dbContext.SaveChangesAsync();
                    return Ok(new { success = true, message = "信号删除成功", deviceType = "SIEMENS_S7" });
                }

                if (tableType == "FANUC")
                {
                    var fanuc = await _dbContext.SignalFanucConfigs.FindAsync(id);
                    if (fanuc == null)
                        return NotFound(new { success = false, message = $"FANUC 信号 ID {id} 不存在" });
                    _dbContext.SignalFanucConfigs.Remove(fanuc);
                    await _dbContext.SaveChangesAsync();
                    return Ok(new { success = true, message = "信号删除成功", deviceType = "FANUC" });
                }

                return BadRequest(new { success = false, message = $"设备类型 {tableType} 暂不支持信号删除" });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "删除信号失败, ID={Id}", id);
                return StatusCode(500, new { success = false, message = $"删除信号失败: {ex.Message}" });
            }
        }

        /// <summary>
        /// 删除指定设备的全部信号（不重置自增；需归零请另调 reset-auto-increment）。
        /// 触发规则/工艺/动作流等若仍引用这些信号 ID，需人工检查。
        /// </summary>
        [HttpDelete("devices/{deviceId}/signals")]
        public async Task<IActionResult> DeleteAllDeviceSignals(long deviceId)
        {
            try
            {
                var device = await _dbContext.DeviceConfigs.FindAsync(deviceId);
                if (device == null)
                    return NotFound(new { success = false, message = $"设备 ID {deviceId} 不存在" });

                var deviceType = NormalizeDeviceType(device.DeviceType);
                int deleted;

                if (deviceType == "FANUC")
                {
                    var old = await _dbContext.SignalFanucConfigs
                        .Where(s => s.DeviceConfigId == deviceId)
                        .ToListAsync();
                    deleted = old.Count;
                    if (deleted > 0)
                    {
                        _dbContext.SignalFanucConfigs.RemoveRange(old);
                        await _dbContext.SaveChangesAsync();
                    }
                }
                else if (deviceType == "SIEMENS_S7")
                {
                    var old = await _dbContext.SignalSiemensConfigs
                        .Where(s => s.DeviceConfigId == deviceId)
                        .ToListAsync();
                    deleted = old.Count;
                    if (deleted > 0)
                    {
                        _dbContext.SignalSiemensConfigs.RemoveRange(old);
                        await _dbContext.SaveChangesAsync();
                    }
                }
                else
                {
                    return BadRequest(new
                    {
                        success = false,
                        message = $"设备类型 {device.DeviceType} 暂不支持信号配置"
                    });
                }

                _logger.LogInformation(
                    "设备 {DeviceId}({DeviceName}) 已全部删除信号 Count={Count} Type={Type}",
                    deviceId, device.DeviceName, deleted, deviceType);

                return Ok(new
                {
                    success = true,
                    data = new { deleted, deviceType },
                    message = deleted == 0
                        ? "该设备当前无信号"
                        : $"已删除本设备全部 {deleted} 条信号（自增序号未回退，需要时请点「信号ID归零」）"
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "全部删除设备信号失败, DeviceId={DeviceId}", deviceId);
                return StatusCode(500, new { success = false, message = $"全部删除失败: {ex.Message}" });
            }
        }

        /// <summary>
        /// 按当前设备类型对应信号表重置 AUTO_INCREMENT（空表从 1；有数据则为 MAX(id)+1）。
        /// 注意：FANUC / 西门子各自一张共享表，归零影响同类型全部设备的后续新建 ID。
        /// </summary>
        [HttpPost("devices/{deviceId}/signals/reset-auto-increment")]
        public async Task<IActionResult> ResetDeviceSignalAutoIncrement(long deviceId, CancellationToken ct)
        {
            try
            {
                var device = await _dbContext.DeviceConfigs.FindAsync(deviceId);
                if (device == null)
                    return NotFound(new { success = false, message = $"设备 ID {deviceId} 不存在" });

                var deviceType = NormalizeDeviceType(device.DeviceType);
                string[] tables;
                if (deviceType == "FANUC")
                    tables = ConfigTableIdentityGroups.SignalFanuc;
                else if (deviceType == "SIEMENS_S7")
                    tables = ConfigTableIdentityGroups.SignalSiemens;
                else
                    return BadRequest(new
                    {
                        success = false,
                        message = $"设备类型 {device.DeviceType} 暂不支持信号配置"
                    });

                var data = await _reseed.ReseedAsync(tables, ct);
                var item = data.FirstOrDefault();
                return Ok(new
                {
                    success = true,
                    data,
                    deviceType,
                    message = item == null
                        ? "已重置自增序号"
                        : $"已重置「{item.TableName}」自增：下一 ID = {item.NextAutoIncrement}（当前 MAX={item.MaxId}）"
                });
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "重置信号表自增序号失败 DeviceId={DeviceId}", deviceId);
                return BadRequest(new { success = false, message = ex.Message });
            }
        }

        /// <summary>
        /// 用导入清单整表替换本设备信号：先删原有，再按列表重建（事务）。
        /// 注意：信号 ID 会变化，触发规则/工艺条件等引用需重新绑定。
        /// </summary>
        [HttpPut("devices/{deviceId}/signals/replace")]
        public async Task<IActionResult> ReplaceDeviceSignals(long deviceId, [FromBody] List<DeviceSignalDto>? signals)
        {
            try
            {
                var device = await _dbContext.DeviceConfigs.FindAsync(deviceId);
                if (device == null)
                    return NotFound(new { success = false, message = $"设备 ID {deviceId} 不存在" });

                var list = signals ?? new List<DeviceSignalDto>();
                if (list.Count == 0)
                    return BadRequest(new { success = false, message = "导入列表为空，拒绝清空全部信号。若确需清空请逐条删除。" });

                foreach (var s in list)
                {
                    if (string.IsNullOrWhiteSpace(s.SignalName))
                        return BadRequest(new { success = false, message = "存在信号名称为空的行" });
                    if (string.IsNullOrWhiteSpace(s.AddressType))
                        return BadRequest(new { success = false, message = $"信号「{s.SignalName}」地址类型为空" });
                }

                // 信号名区分大小写：端1T 与 端1t 视为两个不同信号
                var names = list.Select(s => s.SignalName.Trim()).ToList();
                var dup = names.GroupBy(n => n, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1);
                if (dup != null)
                    return BadRequest(new { success = false, message = $"信号名称重复：{dup.Key}" });

                var deviceType = NormalizeDeviceType(device.DeviceType);
                if (deviceType is not ("FANUC" or "SIEMENS_S7"))
                    return BadRequest(new { success = false, message = $"设备类型 {device.DeviceType} 暂不支持信号导入" });

                // MySqlRetryingExecutionStrategy 不支持直接 BeginTransaction，需包在执行策略内
                var strategy = _dbContext.Database.CreateExecutionStrategy();
                var created = await strategy.ExecuteAsync(async () =>
                {
                    await using var tx = await _dbContext.Database.BeginTransactionAsync();
                    try
                    {
                        List<DeviceSignalDto> result;
                        if (deviceType == "FANUC")
                        {
                            var old = await _dbContext.SignalFanucConfigs
                                .Where(s => s.DeviceConfigId == deviceId).ToListAsync();
                            _dbContext.SignalFanucConfigs.RemoveRange(old);
                            await _dbContext.SaveChangesAsync();

                            result = new List<DeviceSignalDto>(list.Count);
                            foreach (var dto in list)
                            {
                                dto.DeviceConfigId = deviceId;
                                dto.DeviceType = "FANUC";
                                var entity = new FanucSignalConfig { DeviceConfigId = deviceId };
                                DeviceSignalMapper.ApplyToFanuc(entity, dto);
                                await _dbContext.SignalFanucConfigs.AddAsync(entity);
                                await _dbContext.SaveChangesAsync();
                                result.Add(DeviceSignalMapper.FromFanuc(entity));
                            }
                        }
                        else
                        {
                            var old = await _dbContext.SignalSiemensConfigs
                                .Where(s => s.DeviceConfigId == deviceId).ToListAsync();
                            _dbContext.SignalSiemensConfigs.RemoveRange(old);
                            await _dbContext.SaveChangesAsync();

                            result = new List<DeviceSignalDto>(list.Count);
                            foreach (var dto in list)
                            {
                                dto.DeviceConfigId = deviceId;
                                dto.DeviceType = "SIEMENS_S7";
                                var entity = new SiemensSignalConfig { DeviceConfigId = deviceId };
                                DeviceSignalMapper.ApplyToSiemens(entity, dto);
                                await _dbContext.SignalSiemensConfigs.AddAsync(entity);
                                await _dbContext.SaveChangesAsync();
                                result.Add(DeviceSignalMapper.FromSiemens(entity));
                            }
                        }

                        await tx.CommitAsync();
                        return result;
                    }
                    catch
                    {
                        await tx.RollbackAsync();
                        throw;
                    }
                });

                _logger.LogInformation("设备 {DeviceId} 信号整表替换完成，共 {Count} 条", deviceId, created.Count);
                return Ok(new
                {
                    success = true,
                    data = created,
                    message = $"已删除原信号并用模板重建，共 {created.Count} 条（ID 已变更，请检查触发规则等引用）"
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "整表替换信号失败, DeviceId={DeviceId}", deviceId);
                return StatusCode(500, new { success = false, message = $"导入失败: {ex.Message}" });
            }
        }

        /// <summary>
        /// 应用本设备最新信号配置：重启该设备采集器，使其按数据库重新加载信号表。
        /// 新增/修改/删除信号后，其他页面读库已是新数据；采集运行时需点此按钮才会生效。
        /// </summary>
        [HttpPost("devices/{deviceId}/signals/apply")]
        public async Task<IActionResult> ApplyDeviceSignals(long deviceId)
        {
            try
            {
                var device = await _dbContext.DeviceConfigs.FindAsync(deviceId);
                if (device == null)
                    return NotFound(new { success = false, message = $"设备 ID {deviceId} 不存在" });

                var deviceType = NormalizeDeviceType(device.DeviceType);
                if (deviceType is not ("FANUC" or "SIEMENS_S7"))
                    return BadRequest(new { success = false, message = $"设备类型 {device.DeviceType} 暂不支持信号采集热应用" });

                if (!device.Enable)
                {
                    return Ok(new
                    {
                        success = true,
                        data = new { applied = false, running = false },
                        message = $"设备「{device.DeviceName}」未启用，信号已保存在库中；启用设备后会自动按最新信号启动采集"
                    });
                }

                var wasRunning = _collectionOrchestrator.GetRunningDeviceNames()
                    .Any(n => string.Equals(n, device.DeviceName, StringComparison.OrdinalIgnoreCase));

                // 同步重启，确保调用方知道已按新信号生效（连接可能需数秒）
                await _collectionOrchestrator.ApplyDeviceEnableStateAsync(device.DeviceName, true);

                var running = _collectionOrchestrator.GetRunningDeviceNames()
                    .Any(n => string.Equals(n, device.DeviceName, StringComparison.OrdinalIgnoreCase));

                _logger.LogInformation(
                    "已应用设备信号配置 Device={Device} WasRunning={Was} NowRunning={Now}",
                    device.DeviceName, wasRunning, running);

                return Ok(new
                {
                    success = true,
                    data = new { applied = true, wasRunning, running },
                    message = running
                        ? $"已按最新信号配置重启「{device.DeviceName}」采集"
                        : $"已尝试应用「{device.DeviceName}」信号配置，但采集未处于运行中（请检查设备连接/日志）"
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "应用信号配置失败, DeviceId={DeviceId}", deviceId);
                return StatusCode(500, new { success = false, message = $"应用失败: {ex.Message}" });
            }
        }

        /// <summary>
        /// 后台应用设备启停，不阻塞配置 API 响应。
        /// </summary>
        private void ScheduleApplyEnable(string deviceName, bool enable)
        {
            var name = deviceName;
            _ = Task.Run(async () =>
            {
                try
                {
                    await _collectionOrchestrator.ApplyDeviceEnableStateAsync(name, enable);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "后台热启停采集失败: {Device}, Enable={Enable}", name, enable);
                }
            });
        }

        private static void NormalizeHeartbeatFields(DeviceConfigDto device)
        {
            device.HeartbeatIntervalMs = device.HeartbeatIntervalMs > 0
                ? Math.Max(200, device.HeartbeatIntervalMs)
                : 1000;
            if (!(device.HeartbeatSignalConfigId is > 0))
                device.HeartbeatSignalConfigId = null;

            var mode = (device.HeartbeatMode ?? "").Trim().ToLowerInvariant();
            device.HeartbeatMode = mode is "fixed" or "toggle" ? mode : "toggle";

            device.HeartbeatValue = string.IsNullOrWhiteSpace(device.HeartbeatValue)
                ? "1"
                : device.HeartbeatValue.Trim();
            if (device.HeartbeatValue.Length > 64)
                device.HeartbeatValue = device.HeartbeatValue[..64];

            device.HeartbeatValueAlt = string.IsNullOrWhiteSpace(device.HeartbeatValueAlt)
                ? "0"
                : device.HeartbeatValueAlt.Trim();
            if (device.HeartbeatValueAlt.Length > 64)
                device.HeartbeatValueAlt = device.HeartbeatValueAlt[..64];
        }

        private const string AmbiguousSignalTable = "AMBIGUOUS";

        private static string NormalizeDeviceType(string? deviceType)
        {
            var t = (deviceType ?? string.Empty).Trim().ToUpperInvariant();
            if (t is "SIEMENS" or "S7") return "SIEMENS_S7";
            return string.IsNullOrEmpty(t) ? "FANUC" : t;
        }

        /// <summary>
        /// 解析信号所在分表。优先 body/query 的 deviceType，其次 deviceConfigId 对应设备类型；
        /// 都没有时再按 ID 查表，两表都有则返回 AMBIGUOUS。
        /// </summary>
        private async Task<string?> ResolveSignalTableTypeAsync(long signalId, string? deviceTypeHint, long deviceConfigId)
        {
            var hint = (deviceTypeHint ?? string.Empty).Trim().ToUpperInvariant();
            if (hint is "SIEMENS" or "S7") hint = "SIEMENS_S7";
            if (hint is "FANUC" or "SIEMENS_S7")
                return hint;

            if (deviceConfigId > 0)
            {
                var device = await _dbContext.DeviceConfigs.AsNoTracking()
                    .FirstOrDefaultAsync(d => d.Id == deviceConfigId);
                if (device != null)
                {
                    var fromDevice = NormalizeDeviceType(device.DeviceType);
                    if (fromDevice is "FANUC" or "SIEMENS_S7")
                        return fromDevice;
                }
            }

            var fanucExists = await _dbContext.SignalFanucConfigs.AsNoTracking().AnyAsync(s => s.Id == signalId);
            var s7Exists = await _dbContext.SignalSiemensConfigs.AsNoTracking().AnyAsync(s => s.Id == signalId);
            if (fanucExists && s7Exists) return AmbiguousSignalTable;
            if (s7Exists) return "SIEMENS_S7";
            if (fanucExists) return "FANUC";
            return null;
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

                var deviceType = NormalizeDeviceType(rule.DeviceType);
                if (deviceType == "FANUC")
                {
                    var signalExists = await _dbContext.SignalFanucConfigs
                        .AnyAsync(s => s.Id == rule.SignalConfigId);
                    if (!signalExists)
                    {
                        return BadRequest(new
                        {
                            success = false,
                            message = $"FANUC 信号配置 ID {rule.SignalConfigId} 不存在"
                        });
                    }
                }
                else if (deviceType == "SIEMENS_S7")
                {
                    var signalExists = await _dbContext.SignalSiemensConfigs
                        .AnyAsync(s => s.Id == rule.SignalConfigId);
                    if (!signalExists)
                    {
                        return BadRequest(new
                        {
                            success = false,
                            message = $"西门子信号配置 ID {rule.SignalConfigId} 不存在"
                        });
                    }
                }
                else
                {
                    return BadRequest(new
                    {
                        success = false,
                        message = $"不支持的设备类型: {rule.DeviceType}（触发规则需 FANUC / SIEMENS_S7）"
                    });
                }

                var now = DateTime.UtcNow;
                rule.Id = 0;
                rule.DeviceType = deviceType;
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
                rule.Actions = NormalizeJsonColumn(rule.Actions);
                if (rule.ActionFlowId.HasValue && rule.ActionFlowId.Value <= 0)
                    rule.ActionFlowId = null;
                rule.CreatedAt = now;
                rule.UpdatedAt = now;

                await _dbContext.TriggerRules.AddAsync(rule);
                await _dbContext.SaveChangesAsync();

                // 不阻塞 HTTP：后台合并热加载
                _eventTriggerEngine.NotifyRulesChanged();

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
                // MySQL JSON 列不能写空字符串；仅当请求显式带了非 null 值时才更新，避免报警页/部分更新误清空
                if (rule.RecordSignals != null)
                    existing.RecordSignals = NormalizeJsonColumn(rule.RecordSignals);
                existing.SessionTimeoutSeconds = rule.SessionTimeoutSeconds > 0
                    ? rule.SessionTimeoutSeconds
                    : existing.SessionTimeoutSeconds;
                existing.Description = rule.Description;
                if (rule.ProductAcquisitionStrategy != null)
                    existing.ProductAcquisitionStrategy = NormalizeJsonColumn(rule.ProductAcquisitionStrategy);
                if (rule.ParameterMapping != null)
                    existing.ParameterMapping = NormalizeJsonColumn(rule.ParameterMapping);
                // 仅在请求显式携带 AlarmConfig 时更新，避免触发规则页保存时清空报警阈值页配置
                if (rule.AlarmConfig != null)
                {
                    existing.AlarmConfig = NormalizeJsonColumn(rule.AlarmConfig);
                }
                if (rule.Actions != null)
                {
                    existing.Actions = NormalizeJsonColumn(rule.Actions);
                }
                // null=不改；0=清空绑定；>0=绑定动作流
                if (rule.ActionFlowId.HasValue)
                {
                    existing.ActionFlowId = rule.ActionFlowId.Value > 0 ? rule.ActionFlowId : null;
                }
                existing.UpdatedAt = DateTime.UtcNow;

                await _dbContext.SaveChangesAsync();

                // 不阻塞 HTTP：后台合并热加载（避免报警页连续保存时每次同步 Reload 卡死请求）
                _eventTriggerEngine.NotifyRulesChanged();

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

                _eventTriggerEngine.NotifyRulesChanged();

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
        /// 报警阈值专用保存：一次事务写完监控项 + 捕获绑定，只改 alarm_config，不阻塞采集。
        /// </summary>
        [HttpPut("devices/{deviceId:long}/alarm-thresholds")]
        public async Task<IActionResult> SaveAlarmThresholds(
            long deviceId,
            [FromBody] Models.AlarmThresholdSaveRequest request)
        {
            try
            {
                request ??= new Models.AlarmThresholdSaveRequest();
                if (request.DeviceConfigId <= 0)
                    request.DeviceConfigId = deviceId;

                if (request.DeviceConfigId != deviceId)
                {
                    return BadRequest(new { success = false, message = "路径设备 ID 与请求体不一致" });
                }

                var device = await _dbContext.DeviceConfigs.FindAsync(deviceId);
                if (device == null)
                {
                    return NotFound(new { success = false, message = $"设备 ID {deviceId} 不存在" });
                }

                var deviceType = (device.DeviceType ?? string.Empty).Trim().ToUpperInvariant();
                List<long> signalIds;
                if (deviceType is "FANUC" or "")
                {
                    signalIds = await _dbContext.SignalFanucConfigs
                        .Where(s => s.DeviceConfigId == deviceId)
                        .Select(s => s.Id)
                        .ToListAsync();
                }
                else if (deviceType is "SIEMENS_S7" or "SIEMENS" or "S7")
                {
                    signalIds = await _dbContext.SignalSiemensConfigs
                        .Where(s => s.DeviceConfigId == deviceId)
                        .Select(s => s.Id)
                        .ToListAsync();
                }
                else
                {
                    return BadRequest(new
                    {
                        success = false,
                        message = $"设备类型 {device.DeviceType} 暂不支持报警阈值配置"
                    });
                }

                if (signalIds.Count == 0)
                {
                    return BadRequest(new { success = false, message = "该设备尚无信号配置，请先配置信号" });
                }

                var jsonOptions = new System.Text.Json.JsonSerializerOptions
                {
                    PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase,
                    DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
                };

                var ruleDeviceType = string.IsNullOrWhiteSpace(device.DeviceType)
                    ? "FANUC"
                    : device.DeviceType.Trim();

                // ---------- 1) Upsert RecordingWindowAlarm ----------
                var monitorRule = await _dbContext.TriggerRules
                    .FirstOrDefaultAsync(r =>
                        r.RulePurpose == "RecordingWindowAlarm" &&
                        r.DeviceType == ruleDeviceType &&
                        signalIds.Contains(r.SignalConfigId));

                var monitorJson = System.Text.Json.JsonSerializer.Serialize(
                    request.MonitorItems ?? new List<Models.AlarmThresholdItemDto>(),
                    jsonOptions);

                var now = DateTime.UtcNow;
                if (monitorRule == null)
                {
                    monitorRule = new TriggerRuleEntity
                    {
                        DeviceType = ruleDeviceType,
                        SignalConfigId = signalIds[0],
                        EnableTrigger = true,
                        RulePurpose = "RecordingWindowAlarm",
                        TriggerCondition = "RisingEdge",
                        SessionTimeoutSeconds = 300,
                        RecordSignals = "[]",
                        Description = $"{device.DeviceName} 过程监控阈值",
                        AlarmConfig = monitorJson,
                        CreatedAt = now,
                        UpdatedAt = now
                    };
                    await _dbContext.TriggerRules.AddAsync(monitorRule);
                }
                else
                {
                    monitorRule.EnableTrigger = true;
                    monitorRule.DeviceType = ruleDeviceType;
                    monitorRule.AlarmConfig = monitorJson;
                    monitorRule.UpdatedAt = now;
                    if (string.IsNullOrWhiteSpace(monitorRule.RecordSignals))
                        monitorRule.RecordSignals = "[]";
                }

                // ---------- 2) 同步 CaptureOnly 到候选触发规则 ----------
                var capturesMap = new Dictionary<long, List<Models.AlarmThresholdItemDto>>();
                if (request.CapturesByTriggerRuleId != null)
                {
                    foreach (var kv in request.CapturesByTriggerRuleId)
                    {
                        if (long.TryParse(kv.Key, out var ruleId))
                            capturesMap[ruleId] = kv.Value ?? new List<Models.AlarmThresholdItemDto>();
                    }
                }

                var candidateRules = await _dbContext.TriggerRules
                    .Where(r =>
                        r.DeviceType == ruleDeviceType &&
                        signalIds.Contains(r.SignalConfigId) &&
                        (r.RulePurpose == "InstantEvent" || r.RulePurpose == "RecordingWindow"))
                    .ToListAsync();

                int captureUpdated = 0;
                foreach (var rule in candidateRules)
                {
                    var existingItems = ParseAlarmConfigItems(rule.AlarmConfig);
                    var keepNonCapture = existingItems
                        .Where(c => !string.Equals(c.AlarmRole, "CaptureOnly", StringComparison.OrdinalIgnoreCase))
                        .ToList();

                    capturesMap.TryGetValue(rule.Id, out var newCaptures);
                    newCaptures ??= new List<Models.AlarmThresholdItemDto>();

                    var merged = keepNonCapture.Concat(newCaptures).ToList();
                    var nextJson = System.Text.Json.JsonSerializer.Serialize(merged, jsonOptions);
                    var prev = rule.AlarmConfig?.Trim();
                    if (string.Equals(prev, nextJson, StringComparison.Ordinal))
                        continue;

                    rule.AlarmConfig = nextJson;
                    rule.UpdatedAt = now;
                    captureUpdated++;
                }

                await _dbContext.SaveChangesAsync();
                _eventTriggerEngine.NotifyRulesChanged();

                _logger.LogInformation(
                    "报警阈值保存成功 DeviceId={DeviceId}, MonitorRuleId={RuleId}, CaptureUpdated={N}",
                    deviceId, monitorRule.Id, captureUpdated);

                return Ok(new
                {
                    success = true,
                    data = new Models.AlarmThresholdSaveResult
                    {
                        MonitorRuleId = monitorRule.Id,
                        CaptureRulesUpdated = captureUpdated
                    },
                    message = "报警阈值已保存"
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "保存报警阈值失败 DeviceId={DeviceId}", deviceId);
                return StatusCode(500, new
                {
                    success = false,
                    message = $"保存报警阈值失败: {ex.Message}"
                });
            }
        }

        private static List<Models.AlarmThresholdItemDto> ParseAlarmConfigItems(string? json)
        {
            if (string.IsNullOrWhiteSpace(json))
                return new List<Models.AlarmThresholdItemDto>();

            try
            {
                var options = new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true };
                using var doc = System.Text.Json.JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Array)
                {
                    return System.Text.Json.JsonSerializer.Deserialize<List<Models.AlarmThresholdItemDto>>(json, options)
                           ?? new List<Models.AlarmThresholdItemDto>();
                }

                var single = System.Text.Json.JsonSerializer.Deserialize<Models.AlarmThresholdItemDto>(json, options);
                return single != null
                    ? new List<Models.AlarmThresholdItemDto> { single }
                    : new List<Models.AlarmThresholdItemDto>();
            }
            catch
            {
                return new List<Models.AlarmThresholdItemDto>();
            }
        }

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