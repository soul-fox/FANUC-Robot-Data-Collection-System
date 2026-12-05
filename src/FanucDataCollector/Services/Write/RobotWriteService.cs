using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using FanucDataCollector.Controllers.Models;
using FanucDataCollector.Data;
using FanucDataCollector.Options;
using FanucDataCollector.Options.Fanuc;
using FanucDataCollector.Services.Events;
using FanucDataCollector.Services.Fanuc;
using FanucDataCollector.Services.Siemens;
using FanucDataCollector.Services.Monitoring;
using FanucDataCollector.Options.Siemens;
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

        public static readonly string[] SupportedSiemensAddressTypes =
        {
            "DB", "I", "Q", "M"
        };

        public static readonly string[] SupportedSiemensDataTypes =
        {
            "Bool", "Byte", "Int", "UInt", "DInt", "UDInt", "Real", "LReal", "String", "WString",
            // 兼容别名（读写层已识别）
            "Word", "DWord", "Float", "Double"
        };

        private readonly IServiceScopeFactory _scopeFactory;
        private readonly FanucRobotManager _robotManager;
        private readonly SiemensPlcManager _siemensManager;
        private readonly HealthMetricsService _healthMetrics;
        private readonly IEventPublisher _eventPublisher;
        private readonly RobotWriteOptions _options;
        private readonly ILogger<RobotWriteService> _logger;
        private readonly ConcurrentDictionary<string, DeviceWriteGate> _gates = new(StringComparer.OrdinalIgnoreCase);

        public RobotWriteService(
            IServiceScopeFactory scopeFactory,
            FanucRobotManager robotManager,
            SiemensPlcManager siemensManager,
            HealthMetricsService healthMetrics,
            IEventPublisher eventPublisher,
            IOptions<RobotWriteOptions> options,
            ILogger<RobotWriteService> logger)
        {
            _scopeFactory = scopeFactory;
            _robotManager = robotManager;
            _siemensManager = siemensManager;
            _healthMetrics = healthMetrics;
            _eventPublisher = eventPublisher;
            _options = options.Value;
            _logger = logger;
        }

        public async Task<RobotWriteCapabilitiesDto> GetCapabilitiesAsync(string deviceName, CancellationToken ct = default)
        {
            var device = await LoadDeviceAsync(deviceName, ct).ConfigureAwait(false);
            var gate = GetGate(deviceName);
            var type = NormalizeType(device?.DeviceType);

            bool connected;
            string[] addressTypes;
            string[] dataTypes;

            if (IsFanuc(type))
            {
                connected = _robotManager.Get(deviceName)?.IsConnected == true;
                addressTypes = SupportedFanucAddressTypes;
                dataTypes = Array.Empty<string>();
            }
            else if (IsSiemens(type))
            {
                connected = _siemensManager.Get(deviceName)?.IsConnected == true;
                addressTypes = SupportedSiemensAddressTypes;
                dataTypes = SupportedSiemensDataTypes;
            }
            else
            {
                connected = false;
                addressTypes = Array.Empty<string>();
                dataTypes = Array.Empty<string>();
            }

            return new RobotWriteCapabilitiesDto
            {
                DeviceName = deviceName,
                DeviceType = device?.DeviceType ?? string.Empty,
                Connected = connected,
                SupportedAddressTypes = addressTypes,
                SupportedDataTypes = dataTypes,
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

            var maxPerBatch = Math.Max(1, _options.MaxCommandsPerBatch);
            if (request.Commands.Count > maxPerBatch)
            {
                // 工艺表等大包自动拆批，避免调用方踩 MaxCommandsPerBatch
                var chunkSw = Stopwatch.StartNew();
                var merged = new List<RobotWriteItemResultDto>(request.Commands.Count);
                string deviceType = string.Empty;
                var chunkIndex = 0;
                var totalChunks = (request.Commands.Count + maxPerBatch - 1) / maxPerBatch;

                _logger.LogInformation(
                    "【机器人写入】命令数 {Total} 超过单批上限 {Max}，拆为 {Chunks} 批 Device={Device}",
                    request.Commands.Count, maxPerBatch, totalChunks, deviceName);

                for (int offset = 0; offset < request.Commands.Count; offset += maxPerBatch)
                {
                    ct.ThrowIfCancellationRequested();
                    chunkIndex++;
                    var take = Math.Min(maxPerBatch, request.Commands.Count - offset);
                    var chunk = request.Commands.Skip(offset).Take(take).ToList();
                    var chunkReq = new RobotWriteBatchRequest
                    {
                        Commands = chunk,
                        TimeoutMs = request.TimeoutMs,
                        AllowUnconfiguredAddresses = request.AllowUnconfiguredAddresses,
                        Operator = request.Operator,
                        Reason = string.IsNullOrWhiteSpace(request.Reason)
                            ? $"chunk {chunkIndex}/{totalChunks}"
                            : $"{request.Reason} (chunk {chunkIndex}/{totalChunks})"
                    };

                    var partial = await WriteBatchAsync(deviceName, chunkReq, ct).ConfigureAwait(false);
                    deviceType = partial.DeviceType;
                    if (partial.Results != null && partial.Results.Count > 0)
                        merged.AddRange(partial.Results);
                }

                return BuildResult(deviceName, deviceType, chunkSw.Elapsed.TotalMilliseconds, merged);
            }

            var device = await LoadDeviceAsync(deviceName, ct).ConfigureAwait(false);
            if (device == null)
                throw new RobotWriteException($"设备 {deviceName} 不存在或未启用", ErrorCodes.DeviceNotFound);

            var deviceTypeNorm = NormalizeType(device.DeviceType);
            if (IsSiemens(deviceTypeNorm))
                return await WriteSiemensBatchAsync(deviceName, device, request, ct).ConfigureAwait(false);

            if (!IsFanuc(deviceTypeNorm))
            {
                throw new RobotWriteException(
                    $"设备类型 {device.DeviceType} 暂不支持写入",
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
                    var signals = IsLightweightHeartbeat(request)
                        ? EmptyFanucSignals
                        : await LoadSignalsAsync(device.Id, ct).ConfigureAwait(false);
                    var commands = new List<FanucWriteCommand>(request.Commands.Count);
                    var commandMeta = new List<(string? SignalName, object? Value)>(request.Commands.Count);
                    var preFailures = new List<RobotWriteItemResultDto>();

                    for (int i = 0; i < request.Commands.Count; i++)
                    {
                        var item = request.Commands[i];
                        var built = TryBuildCommand(item, signals, request.AllowUnconfiguredAddresses, out var fail, out var signalName);
                        if (built == null)
                        {
                            preFailures.Add(fail!);
                            continue;
                        }
                        commands.Add(built);
                        object? written = built.BoolValue.HasValue
                            ? built.BoolValue.Value
                            : built.NumericValue.HasValue
                                ? (object)built.NumericValue.Value
                                : null;
                        commandMeta.Add((signalName, written));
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
                    for (var i = 0; i < writeResults.Count; i++)
                    {
                        var r = writeResults[i];
                        results.Add(new RobotWriteItemResultDto
                        {
                            AddressType = r.AddressType,
                            Address = r.Address,
                            Success = r.Success,
                            Message = r.Message,
                            ClientTag = r.ClientTag,
                            ErrorCode = r.Success ? null : ErrorCodes.WriteFailed
                        });

                        if (r.Success && i < commandMeta.Count && !string.IsNullOrWhiteSpace(commandMeta[i].SignalName))
                        {
                            await PublishWriteAsSignalChangedAsync(
                                deviceName,
                                commandMeta[i].SignalName!,
                                r.AddressType,
                                r.Address,
                                commandMeta[i].Value,
                                ct).ConfigureAwait(false);
                        }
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
            out RobotWriteItemResultDto? fail,
            out string? signalName)
        {
            fail = null;
            signalName = null;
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

            signalName = signal?.SignalName;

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

        private async Task<RobotWriteBatchResultDto> WriteSiemensBatchAsync(
            string deviceName,
            DeviceConfigDto device,
            RobotWriteBatchRequest request,
            CancellationToken ct)
        {
            var communication = _siemensManager.Get(deviceName);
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
                var gotLock = await gate.Mutex.WaitAsync(timeout, ct).ConfigureAwait(false);
                if (!gotLock)
                {
                    throw new RobotWriteException(
                        $"等待设备写入锁超时（{timeoutMs}ms），设备繁忙",
                        ErrorCodes.WriteTimeout);
                }

                try
                {
                    var signals = IsLightweightHeartbeat(request)
                        ? EmptySiemensSignals
                        : await LoadSiemensSignalsAsync(device.Id, ct).ConfigureAwait(false);
                    var results = new List<RobotWriteItemResultDto>();

                    foreach (var item in request.Commands)
                    {
                        try
                        {
                            var built = TryBuildSiemensWrite(item, signals, request.AllowUnconfiguredAddresses, out var fail);
                            if (built == null)
                            {
                                results.Add(fail!);
                                continue;
                            }

                            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                            cts.CancelAfter(timeout);
                            await communication.WriteSiemensValueAsync(
                                    built.AddressType,
                                    built.DbNumber,
                                    built.StartByte,
                                    built.Bit,
                                    built.DataType,
                                    built.Value,
                                    built.Length)
                                .WaitAsync(cts.Token)
                                .ConfigureAwait(false);

                            results.Add(new RobotWriteItemResultDto
                            {
                                AddressType = built.AddressType,
                                Address = built.StartByte,
                                AddressRaw = built.AddressRaw,
                                Success = true,
                                Message = "OK",
                                ClientTag = item.ClientTag
                            });

                            if (!string.IsNullOrWhiteSpace(built.SignalName))
                            {
                                await PublishWriteAsSignalChangedAsync(
                                    deviceName,
                                    built.SignalName!,
                                    built.AddressType,
                                    built.StartByte,
                                    built.Value,
                                    ct).ConfigureAwait(false);
                            }
                        }
                        catch (Exception ex)
                        {
                            results.Add(new RobotWriteItemResultDto
                            {
                                AddressType = item.AddressType,
                                Address = item.StartByte ?? item.Address,
                                AddressRaw = item.AddressRaw,
                                Success = false,
                                Message = ex.Message,
                                ClientTag = item.ClientTag,
                                ErrorCode = ErrorCodes.WriteFailed
                            });
                        }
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

        private sealed class SiemensWriteTarget
        {
            public string AddressType { get; init; } = "DB";
            public int? DbNumber { get; init; }
            public int StartByte { get; init; }
            public int? Bit { get; init; }
            public string AddressRaw { get; init; } = string.Empty;
            public string DataType { get; init; } = "Bool";
            public int Length { get; init; } = 1;
            public object Value { get; init; } = false;
            public string? SignalName { get; init; }
        }

        /// <summary>
        /// 仪表盘/调试写入成功后补发 SignalChanged，使 InstantEvent 等规则能立即边沿判定
        /// （原先仅靠采集回读，write-debug 只有审计日志、看不到触发）。
        /// </summary>
        private async Task PublishWriteAsSignalChangedAsync(
            string deviceName,
            string signalName,
            string addressType,
            int address,
            object? value,
            CancellationToken ct)
        {
            try
            {
                await _eventPublisher.PublishAsync(new SignalChangedEvent
                {
                    DeviceName = deviceName,
                    SignalName = signalName,
                    AddressType = addressType,
                    Address = address,
                    Value = value,
                    Timestamp = DateTime.UtcNow
                }, ct).ConfigureAwait(false);

                _logger.LogInformation(
                    "【写入触发】已发布 SignalChanged Device={Device} Signal={Signal} Value={Value}",
                    deviceName, signalName, value);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex,
                    "【写入触发】发布 SignalChanged 失败 Device={Device} Signal={Signal}",
                    deviceName, signalName);
            }
        }

        private SiemensWriteTarget? TryBuildSiemensWrite(
            RobotWriteItemRequest item,
            IReadOnlyList<SiemensSignalConfig> signals,
            bool allowUnconfigured,
            out RobotWriteItemResultDto? fail)
        {
            fail = null;
            var type = (item.AddressType ?? string.Empty).Trim().ToUpperInvariant();
            if (string.IsNullOrEmpty(type) || !SupportedSiemensAddressTypes.Contains(type))
            {
                fail = FailItem(item, type, $"不支持的 S7 地址类型: {type}", ErrorCodes.UnsupportedAddressType);
                return null;
            }

            var startByte = item.StartByte ?? item.Address;
            var dbNumber = item.DbNumber;
            var bit = item.Bit;
            var dataType = string.IsNullOrWhiteSpace(item.DataType) ? null : item.DataType.Trim();
            var length = item.Length is > 0 ? item.Length.Value : 1;
            string? addressRaw = string.IsNullOrWhiteSpace(item.AddressRaw) ? null : item.AddressRaw.Trim();

            SiemensSignalConfig? matched = null;
            var requireConfigured = _options.RequireConfiguredSignal && !allowUnconfigured;

            // 1) ClientTag 常被前端填成信号名（调试页选信号）；同字节多信号时必须优先按名匹配，
            //    否则 FirstOrDefault 会误命中「管段编号」等，导致 SignalChanged 发错信号、报工规则不触发。
            var tag = item.ClientTag?.Trim();
            if (!string.IsNullOrEmpty(tag))
            {
                matched = signals.FirstOrDefault(s =>
                    string.Equals(s.SignalName, tag, StringComparison.OrdinalIgnoreCase));
            }

            // 2) 完整地址字符串
            if (matched == null && !string.IsNullOrEmpty(addressRaw))
            {
                matched = signals.FirstOrDefault(s =>
                    string.Equals(DeviceSignalMapper.BuildSiemensAddressRaw(s), addressRaw, StringComparison.OrdinalIgnoreCase));
            }

            // 3) 区+字节(+DB/+位/+数据类型) —— 多候选时打分，避免 Bool 报工位撞上同 StartByte 的 Int
            if (matched == null)
            {
                var wantDataType = dataType;
                matched = signals
                    .Select(s =>
                    {
                        var at = (s.AddressType ?? "").Trim().ToUpperInvariant();
                        if (at != type) return (s, score: -1);
                        if (s.StartByte != startByte) return (s, score: -1);
                        if (type == "DB" && (s.DbNumber ?? 1) != (dbNumber ?? s.DbNumber ?? 1))
                            return (s, score: -1);

                        var score = 0;
                        if (!string.IsNullOrWhiteSpace(wantDataType)
                            && string.Equals(s.DataType, wantDataType, StringComparison.OrdinalIgnoreCase))
                            score += 10;
                        else if (!string.IsNullOrWhiteSpace(wantDataType)
                                 && !string.IsNullOrWhiteSpace(s.DataType)
                                 && !string.Equals(s.DataType, wantDataType, StringComparison.OrdinalIgnoreCase))
                            return (s, score: -1); // 请求已带数据类型则拒绝跨类型误配

                        if (bit.HasValue && s.Bit.HasValue)
                        {
                            if (s.Bit.Value == bit.Value) score += 5;
                            else if (string.Equals(s.DataType, "Bool", StringComparison.OrdinalIgnoreCase))
                                return (s, score: -1);
                        }
                        else if (bit.HasValue
                                 && string.Equals(s.DataType, "Bool", StringComparison.OrdinalIgnoreCase)
                                 && !s.Bit.HasValue)
                        {
                            // 信号未配位号，弱匹配
                            score += 1;
                        }

                        return (s, score);
                    })
                    .Where(x => x.score >= 0)
                    .OrderByDescending(x => x.score)
                    .Select(x => x.s)
                    .FirstOrDefault();
            }

            if (requireConfigured && matched == null)
            {
                fail = FailItem(item, type,
                    $"地址 {type} 未在西门子信号配置表中，拒绝写入",
                    ErrorCodes.InvalidParameter);
                return null;
            }

            if (matched != null)
            {
                type = (matched.AddressType ?? type).Trim().ToUpperInvariant();
                startByte = matched.StartByte;
                dbNumber = matched.DbNumber;
                bit = matched.Bit;
                dataType ??= matched.DataType;
                length = matched.Length > 0 ? matched.Length : length;
                addressRaw = DeviceSignalMapper.BuildSiemensAddressRaw(matched);
                ValidateSiemensRange(matched, item);
            }
            else
            {
                dataType ??= "Bool";
                if (string.IsNullOrEmpty(addressRaw))
                {
                    var temp = new SiemensSignalConfig
                    {
                        AddressType = type,
                        DbNumber = dbNumber,
                        StartByte = startByte,
                        Bit = bit,
                        DataType = dataType,
                        Length = length
                    };
                    addressRaw = DeviceSignalMapper.BuildSiemensAddressRaw(temp);
                }
            }

            if (!string.IsNullOrEmpty(dataType)
                && !SupportedSiemensDataTypes.Any(d =>
                    string.Equals(d, dataType, StringComparison.OrdinalIgnoreCase)))
            {
                fail = FailItem(item, type, $"不支持的 S7 数据类型: {dataType}", ErrorCodes.InvalidParameter);
                return null;
            }

            object value;
            try
            {
                if (SiemensCommunication.IsStringDataType(dataType))
                {
                    // TextValue 优先；否则把 Value 当数字转文本；都没有则写空串
                    value = item.TextValue
                            ?? item.Value?.ToString(CultureInfo.InvariantCulture)
                            ?? string.Empty;
                    length = SiemensCommunication.NormalizeStringLength(dataType, length);
                }
                else if (string.Equals(dataType, "Bool", StringComparison.OrdinalIgnoreCase))
                    value = item.BoolValue ?? ((item.Value ?? 0) != 0);
                else
                    value = RequireNumeric(item);
            }
            catch (Exception ex)
            {
                fail = FailItem(item, type, ex.Message, ErrorCodes.InvalidParameter);
                return null;
            }

            return new SiemensWriteTarget
            {
                AddressType = type,
                DbNumber = dbNumber,
                StartByte = startByte,
                Bit = bit,
                AddressRaw = addressRaw!,
                DataType = dataType!,
                Length = length,
                Value = value,
                SignalName = matched?.SignalName
            };
        }

        private void ValidateSiemensRange(SiemensSignalConfig signal, RobotWriteItemRequest item)
        {
            if (!_options.EnforceSignalValueRange) return;
            if (string.Equals(signal.DataType, "Bool", StringComparison.OrdinalIgnoreCase)) return;
            if (SiemensCommunication.IsStringDataType(signal.DataType)) return;
            var value = RequireNumeric(item);
            if (signal.MinValue.HasValue && value < signal.MinValue.Value)
                throw new ArgumentException($"值 {value} 低于配置下限 {signal.MinValue}");
            if (signal.MaxValue.HasValue && value > signal.MaxValue.Value)
                throw new ArgumentException($"值 {value} 高于配置上限 {signal.MaxValue}");
        }

        private async Task<IReadOnlyList<SiemensSignalConfig>> LoadSiemensSignalsAsync(
            long deviceConfigId, CancellationToken ct)
        {
            await using var scope = _scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            return await db.SignalSiemensConfigs
                .AsNoTracking()
                .Where(x => x.DeviceConfigId == deviceConfigId && x.Enable)
                .ToListAsync(ct)
                .ConfigureAwait(false);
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
            // 设备心跳每秒写一次：Information 审计会把磁盘/日志拖垮，仅 Debug；失败仍限频 Warning
            var isHeartbeat = IsLightweightHeartbeat(request);
            foreach (var r in results)
            {
                if (r.Success)
                {
                    if (isHeartbeat)
                    {
                        _logger.LogDebug(
                            "【机器人写入审计】OK Device={Device} Type={Type} Addr={Addr} Tag={Tag} Operator={Operator} Reason={Reason} ElapsedMs={Elapsed}",
                            deviceName, r.AddressType, r.Address, r.ClientTag, request.Operator, request.Reason, elapsedMs);
                    }
                    else
                    {
                        _logger.LogInformation(
                            "【机器人写入审计】OK Device={Device} Type={Type} Addr={Addr} Tag={Tag} Operator={Operator} Reason={Reason} ElapsedMs={Elapsed}",
                            deviceName, r.AddressType, r.Address, r.ClientTag, request.Operator, request.Reason, elapsedMs);
                    }
                }
                else if (!isHeartbeat)
                {
                    _logger.LogWarning(
                        "【机器人写入审计】FAIL Device={Device} Type={Type} Addr={Addr} Tag={Tag} Operator={Operator} Reason={Reason} Msg={Msg}",
                        deviceName, r.AddressType, r.Address, r.ClientTag, request.Operator, request.Reason, r.Message);
                }
            }
        }

        private static readonly IReadOnlyDictionary<(string Type, int Addr), FanucSignalConfig> EmptyFanucSignals =
            new Dictionary<(string, int), FanucSignalConfig>();

        private static readonly IReadOnlyList<SiemensSignalConfig> EmptySiemensSignals =
            Array.Empty<SiemensSignalConfig>();

        /// <summary>心跳写入：已解析地址，勿每次打全量信号表与 Information 审计。</summary>
        private static bool IsLightweightHeartbeat(RobotWriteBatchRequest request)
            => string.Equals(request.Operator, "device_heartbeat", StringComparison.OrdinalIgnoreCase)
               && request.AllowUnconfiguredAddresses;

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

        private static RobotWriteItemResultDto FailItem(
            RobotWriteItemRequest item, string type, string message, string errorCode)
        {
            return new RobotWriteItemResultDto
            {
                AddressType = string.IsNullOrEmpty(type) ? item.AddressType : type,
                Address = item.StartByte ?? item.Address,
                AddressRaw = item.AddressRaw,
                Success = false,
                Message = message,
                ClientTag = item.ClientTag,
                ErrorCode = errorCode
            };
        }

        private static string NormalizeType(string? deviceType)
            => (deviceType ?? string.Empty).Trim().ToUpperInvariant();

        private static bool IsFanuc(string? deviceType)
        {
            var t = NormalizeType(deviceType);
            return t is "" or "FANUC";
        }

        private static bool IsSiemens(string? deviceType)
            => NormalizeType(deviceType) == "SIEMENS_S7";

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
