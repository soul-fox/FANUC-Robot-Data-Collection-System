using System.Collections.Concurrent;
using System.Diagnostics;
using FanucDataCollector.Controllers.Models;
using FanucDataCollector.Data;
using FanucDataCollector.Options;
using FanucDataCollector.Options.Fanuc;
using FanucDataCollector.Services.Fanuc;
using FanucDataCollector.Services.Monitoring;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace FanucDataCollector.Services.Write
{
    /// <summary>
    /// FANUC 写入编排：白名单校验、按设备限流、超时、审计。
    /// 队列满时返回 WRITE_QUEUE_FULL（不静默丢包）；写入走通信层 STA 批处理，缩短对采集的占用。
    /// </summary>
    public sealed class RobotWriteService : IRobotWriteService
    {
        public static readonly string[] SupportedFanucAddressTypes =
        {
            "R", "DI", "DO", "UO", "GI", "GO", "PR_JOINT", "PR_WORLD"
        };

        private readonly IServiceScopeFactory _scopeFactory;
        private readonly FanucRobotManager _robotManager;
        private readonly HealthMetricsService _healthMetrics;
        private readonly RobotWriteOptions _options;
        private readonly ILogger<RobotWriteService> _logger;
        private readonly ConcurrentDictionary<string, DeviceWriteGate> _gates = new(StringComparer.OrdinalIgnoreCase);

        public RobotWriteService(
            IServiceScopeFactory scopeFactory,
            FanucRobotManager robotManager,
            HealthMetricsService healthMetrics,
            IOptions<RobotWriteOptions> options,
            ILogger<RobotWriteService> logger)
        {
            _scopeFactory = scopeFactory;
            _robotManager = robotManager;
            _healthMetrics = healthMetrics;
            _options = options.Value;
            _logger = logger;
        }

        public async Task<RobotWriteCapabilitiesDto> GetCapabilitiesAsync(string deviceName, CancellationToken ct = default)
        {
            var device = await LoadDeviceAsync(deviceName, ct).ConfigureAwait(false);
            var gate = GetGate(deviceName);
            var comm = _robotManager.Get(deviceName);

            return new RobotWriteCapabilitiesDto
            {
                DeviceName = deviceName,
                DeviceType = device?.DeviceType ?? string.Empty,
                Connected = comm?.IsConnected == true,
                SupportedAddressTypes = device != null && IsFanuc(device.DeviceType)
                    ? SupportedFanucAddressTypes
                    : Array.Empty<string>(),
                RequireConfiguredSignal = _options.RequireConfiguredSignal,
                MaxPendingPerDevice = _options.MaxPendingPerDevice,
                MaxCommandsPerBatch = _options.MaxCommandsPerBatch,
                DefaultTimeoutMs = _options.DefaultTimeoutMs,
                CurrentPending = gate.Pending
            };
        }

        public async Task<RobotWriteBatchResultDto> WriteBatchAsync(
            string deviceName,
            RobotWriteBatchRequest request,
            CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(deviceName))
                throw new RobotWriteException("设备名不能为空", ErrorCodes.InvalidParameter);

            if (request?.Commands == null || request.Commands.Count == 0)
                throw new RobotWriteException("写入命令列表不能为空", ErrorCodes.InvalidParameter);

            if (request.Commands.Count > _options.MaxCommandsPerBatch)
            {
                throw new RobotWriteException(
                    $"单批最多 {_options.MaxCommandsPerBatch} 条命令，当前 {request.Commands.Count}",
                    ErrorCodes.InvalidParameter);
            }

            var device = await LoadDeviceAsync(deviceName, ct).ConfigureAwait(false);
            if (device == null)
                throw new RobotWriteException($"设备 {deviceName} 不存在或未启用", ErrorCodes.DeviceNotFound);

            if (!IsFanuc(device.DeviceType))
            {
                throw new RobotWriteException(
                    $"设备类型 {device.DeviceType} 暂不支持写入（当前仅 FANUC）",
                    ErrorCodes.UnsupportedAddressType);
            }

            var communication = _robotManager.Get(deviceName);
            if (communication == null || !communication.IsConnected)
            {
                throw new RobotWriteException(
                    $"设备 {deviceName} 未连接，无法写入",
                    ErrorCodes.DeviceNotConnected);
            }

            var gate = GetGate(deviceName);
            if (Interlocked.Increment(ref gate.Pending) > _options.MaxPendingPerDevice)
            {
                Interlocked.Decrement(ref gate.Pending);
                throw new RobotWriteException(
                    $"设备 {deviceName} 写入队列已满（pending>{_options.MaxPendingPerDevice}），请稍后重试；本次未丢弃且未执行",
                    ErrorCodes.WriteQueueFull);
            }

            var timeoutMs = ClampTimeout(request.TimeoutMs);
            var timeout = TimeSpan.FromMilliseconds(timeoutMs);
            var sw = Stopwatch.StartNew();

            try
            {
                // 按设备串行化写批，避免短时间大量写请求挤爆 STA 队列导致采集卡顿
                var gotLock = await gate.Mutex.WaitAsync(timeout, ct).ConfigureAwait(false);
                if (!gotLock)
                {
                    throw new RobotWriteException(
                        $"等待设备写入锁超时（{timeoutMs}ms），设备繁忙",
                        ErrorCodes.WriteTimeout);
                }

                try
                {
                    var signals = await LoadSignalsAsync(device.Id, ct).ConfigureAwait(false);
                    var commands = new List<FanucWriteCommand>(request.Commands.Count);
                    var preFailures = new List<RobotWriteItemResultDto>();

                    for (int i = 0; i < request.Commands.Count; i++)
                    {
                        var item = request.Commands[i];
                        var built = TryBuildCommand(item, signals, request.AllowUnconfiguredAddresses, out var fail);
                        if (built == null)
                        {
                            preFailures.Add(fail!);
                            continue;
                        }
                        commands.Add(built);
                    }

                    // 校验阶段全部失败：直接返回，不进 STA
                    if (commands.Count == 0)
                    {
                        return BuildResult(deviceName, device.DeviceType, sw.Elapsed.TotalMilliseconds, preFailures);
                    }

                    IReadOnlyList<FanucWriteResult> writeResults;
                    try
                    {
                        writeResults = await communication.WriteBatchAsync(commands, timeout, ct)
                            .ConfigureAwait(false);
                    }
                    catch (TimeoutException ex)
                    {
                        _healthMetrics.RecordWriteFailure(deviceName, commands.Count);
                        throw new RobotWriteException(ex.Message, ErrorCodes.WriteTimeout);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        _healthMetrics.RecordWriteFailure(deviceName, commands.Count);
                        _logger.LogError(ex, "【机器人写入】执行异常 Device={Device}", deviceName);
                        throw new RobotWriteException($"写入执行失败: {ex.Message}", ErrorCodes.WriteFailed);
                    }

                    var results = new List<RobotWriteItemResultDto>(preFailures.Count + writeResults.Count);
                    results.AddRange(preFailures);
                    foreach (var r in writeResults)
                    {
                        results.Add(new RobotWriteItemResultDto
                        {
                            AddressType = r.AddressType,
                            Address = r.Address,
                            Success = r.Success,
                            Message = r.Message,
                            ClientTag = r.ClientTag,
                            ErrorCode = r.Success ? null : ErrorCodes.WriteFailed
                        });
                    }

                    var succeeded = results.Count(x => x.Success);
                    var failed = results.Count - succeeded;
                    if (succeeded > 0)
                        _healthMetrics.RecordWriteSuccess(deviceName, succeeded, sw.Elapsed.TotalMilliseconds);
                    if (failed > 0)
                        _healthMetrics.RecordWriteFailure(deviceName, failed);

                    AuditLog(deviceName, request, results, sw.Elapsed.TotalMilliseconds);

                    return BuildResult(deviceName, device.DeviceType, sw.Elapsed.TotalMilliseconds, results);
                }
                finally
                {
                    gate.Mutex.Release();
                }
            }
            finally
            {
                Interlocked.Decrement(ref gate.Pending);
            }
        }

        private FanucWriteCommand? TryBuildCommand(
            RobotWriteItemRequest item,
            IReadOnlyDictionary<(string Type, int Addr), FanucSignalConfig> signals,
            bool allowUnconfigured,
            out RobotWriteItemResultDto? fail)
        {
            fail = null;
            var type = (item.AddressType ?? string.Empty).Trim().ToUpperInvariant();

            if (string.IsNullOrEmpty(type) || item.Address < 1)
            {
                fail = FailItem(item, type, "AddressType/Address 无效", ErrorCodes.InvalidParameter);
                return null;
            }

            if (type == "UI")
            {
                fail = FailItem(item, type, "UI 不支持写入（FRRJIF 无 WriteUI）", ErrorCodes.UnsupportedAddressType);
                return null;
            }

            if (!SupportedFanucAddressTypes.Contains(type))
            {
                fail = FailItem(item, type, $"不支持的地址类型: {type}", ErrorCodes.UnsupportedAddressType);
                return null;
            }

            FanucSignalConfig? signal = null;
            var requireConfigured = _options.RequireConfiguredSignal && !allowUnconfigured;
            if (requireConfigured)
            {
                if (!signals.TryGetValue((type, item.Address), out signal))
                {
                    fail = FailItem(item, type,
                        $"地址 {type}[{item.Address}] 未在信号配置表中，拒绝写入（可设 allowUnconfiguredAddresses=true）",
                        ErrorCodes.InvalidParameter);
                    return null;
                }
            }
            else
            {
                signals.TryGetValue((type, item.Address), out signal);
            }

            try
            {
                switch (type)
                {
                    case "R":
                    {
                        var value = RequireNumeric(item);
                        ValidateRange(signal, value, type, item.Address);
                        return FanucWriteCommand.R(item.Address, value, item.ClientTag);
                    }
                    case "DI":
                    case "DO":
                    case "UO":
                    {
                        var on = item.BoolValue ?? ((item.Value ?? 0) != 0);
                        return FanucWriteCommand.Digital(type, item.Address, on, item.ClientTag);
                    }
                    case "GI":
                    case "GO":
                    {
                        var value = (int)Math.Round(RequireNumeric(item));
                        ValidateRange(signal, value, type, item.Address);
                        return FanucWriteCommand.Group(type, item.Address, value, item.ClientTag);
                    }
                    case "PR_JOINT":
                    {
                        if (item.AxisValues == null || item.AxisValues.Length < 6)
                            throw new ArgumentException("PR_JOINT 需要 AxisValues 至少 6 个元素 (J1~J6)");
                        return FanucWriteCommand.PrJoint(item.Address, item.AxisValues, item.UserFrame, item.UserTool, item.ClientTag);
                    }
                    case "PR_WORLD":
                    {
                        if (item.AxisValues == null || item.AxisValues.Length < 6)
                            throw new ArgumentException("PR_WORLD 需要 AxisValues 至少 6 个元素 (X,Y,Z,W,P,R)");
                        return FanucWriteCommand.PrWorld(
                            item.Address, item.AxisValues, item.Config, item.UserFrame, item.UserTool, item.ClientTag);
                    }
                    default:
                        fail = FailItem(item, type, $"不支持的地址类型: {type}", ErrorCodes.UnsupportedAddressType);
                        return null;
                }
            }
            catch (Exception ex)
            {
                fail = FailItem(item, type, ex.Message, ErrorCodes.InvalidParameter);
                return null;
            }
        }

        private void ValidateRange(FanucSignalConfig? signal, double value, string type, int address)
        {
            if (!_options.EnforceSignalValueRange || signal == null)
                return;

            if (signal.MinValue.HasValue && value < signal.MinValue.Value)
                throw new ArgumentException($"{type}[{address}] 值 {value} 低于配置下限 {signal.MinValue}");

            if (signal.MaxValue.HasValue && value > signal.MaxValue.Value)
                throw new ArgumentException($"{type}[{address}] 值 {value} 高于配置上限 {signal.MaxValue}");
        }

        private static double RequireNumeric(RobotWriteItemRequest item)
        {
            if (item.Value.HasValue) return item.Value.Value;
            if (item.BoolValue.HasValue) return item.BoolValue.Value ? 1 : 0;
            throw new ArgumentException("缺少 Value（或 BoolValue）");
        }

        private static RobotWriteItemResultDto FailItem(
            RobotWriteItemRequest item, string type, string message, string errorCode)
        {
            return new RobotWriteItemResultDto
            {
                AddressType = string.IsNullOrEmpty(type) ? item.AddressType : type,
                Address = item.Address,
                Success = false,
                Message = message,
                ClientTag = item.ClientTag,
                ErrorCode = errorCode
            };
        }

        private static RobotWriteBatchResultDto BuildResult(
            string deviceName,
            string deviceType,
            double elapsedMs,
            List<RobotWriteItemResultDto> results)
        {
            var succeeded = results.Count(x => x.Success);
            return new RobotWriteBatchResultDto
            {
                DeviceName = deviceName,
                DeviceType = deviceType,
                Success = results.Count > 0 && results.All(x => x.Success),
                Total = results.Count,
                Succeeded = succeeded,
                Failed = results.Count - succeeded,
                ElapsedMs = Math.Round(elapsedMs, 2),
                Results = results
            };
        }

        private void AuditLog(
            string deviceName,
            RobotWriteBatchRequest request,
            List<RobotWriteItemResultDto> results,
            double elapsedMs)
        {
            foreach (var r in results)
            {
                if (r.Success)
                {
                    _logger.LogInformation(
                        "【机器人写入审计】OK Device={Device} Type={Type} Addr={Addr} Tag={Tag} Operator={Operator} Reason={Reason} ElapsedMs={Elapsed}",
                        deviceName, r.AddressType, r.Address, r.ClientTag, request.Operator, request.Reason, elapsedMs);
                }
                else
                {
                    _logger.LogWarning(
                        "【机器人写入审计】FAIL Device={Device} Type={Type} Addr={Addr} Tag={Tag} Operator={Operator} Reason={Reason} Msg={Msg}",
                        deviceName, r.AddressType, r.Address, r.ClientTag, request.Operator, request.Reason, r.Message);
                }
            }
        }

        private async Task<DeviceConfigDto?> LoadDeviceAsync(string deviceName, CancellationToken ct)
        {
            await using var scope = _scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            return await db.DeviceConfigs
                .AsNoTracking()
                .FirstOrDefaultAsync(x => x.DeviceName == deviceName && x.Enable, ct)
                .ConfigureAwait(false);
        }

        private async Task<IReadOnlyDictionary<(string Type, int Addr), FanucSignalConfig>> LoadSignalsAsync(
            long deviceConfigId, CancellationToken ct)
        {
            await using var scope = _scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            var list = await db.SignalFanucConfigs
                .AsNoTracking()
                .Where(x => x.DeviceConfigId == deviceConfigId)
                .ToListAsync(ct)
                .ConfigureAwait(false);

            var map = new Dictionary<(string, int), FanucSignalConfig>();
            foreach (var s in list)
            {
                var t = (s.AddressType ?? string.Empty).Trim().ToUpperInvariant();
                if (string.IsNullOrEmpty(t)) continue;
                map[(t, s.Address)] = s;
            }
            return map;
        }

        private DeviceWriteGate GetGate(string deviceName)
            => _gates.GetOrAdd(deviceName, _ => new DeviceWriteGate());

        private int ClampTimeout(int? timeoutMs)
        {
            var ms = timeoutMs ?? _options.DefaultTimeoutMs;
            if (ms < 200) ms = 200;
            if (ms > _options.MaxTimeoutMs) ms = _options.MaxTimeoutMs;
            return ms;
        }

        private static bool IsFanuc(string? deviceType)
            => string.Equals(deviceType?.Trim(), "FANUC", StringComparison.OrdinalIgnoreCase);

        private sealed class DeviceWriteGate
        {
            public readonly SemaphoreSlim Mutex = new(1, 1);
            public int Pending;
        }
    }

    /// <summary>
    /// 写入业务异常（由 Controller 映射为 ApiResponse + ErrorCode）
    /// </summary>
    public sealed class RobotWriteException : Exception
    {
        public string ErrorCode { get; }

        public RobotWriteException(string message, string errorCode) : base(message)
        {
            ErrorCode = errorCode;
        }
    }
}
