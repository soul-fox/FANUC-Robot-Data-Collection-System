using System.Globalization;
using FanucDataCollector.Options;
using FanucDataCollector.Options.Fanuc;
using FanucDataCollector.Options.Siemens;
using FanucDataCollector.Services.Fanuc;
using FanucDataCollector.Services.Siemens;

namespace FanucDataCollector.Services
{
    /// <summary>
    /// 心跳专用写通道：使用与采集分离的第二连接，避免抢 STA 队列 / S7 _sync。
    /// </summary>
    public sealed class DeviceHeartbeatChannelService
    {
        private readonly FanucRobotManager _fanucManager;
        private readonly SiemensPlcManager _siemensManager;
        private readonly ILogger<DeviceHeartbeatChannelService> _logger;

        public DeviceHeartbeatChannelService(
            FanucRobotManager fanucManager,
            SiemensPlcManager siemensManager,
            ILogger<DeviceHeartbeatChannelService> logger)
        {
            _fanucManager = fanucManager;
            _siemensManager = siemensManager;
            _logger = logger;
        }

        public async Task<bool> EnsureConnectedAsync(HeartbeatEndpoint endpoint, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (endpoint.IsSiemens)
            {
                var cfg = ToSiemensConfig(endpoint);
                return await _siemensManager.EnsureHeartbeatConnectedAsync(cfg).ConfigureAwait(false);
            }

            var fanuc = ToFanucConfig(endpoint);
            return await _fanucManager.EnsureHeartbeatConnectedAsync(fanuc).ConfigureAwait(false);
        }

        public bool IsConnected(HeartbeatEndpoint endpoint)
        {
            if (endpoint.IsSiemens)
                return _siemensManager.GetHeartbeat(endpoint.DeviceName)?.IsConnected == true;
            return _fanucManager.GetHeartbeat(endpoint.DeviceName)?.IsConnected == true;
        }

        public void Disconnect(string deviceName)
        {
            _siemensManager.DisconnectHeartbeat(deviceName);
            _fanucManager.DisconnectHeartbeat(deviceName);
        }

        public async Task WriteAsync(HeartbeatEndpoint endpoint, string rawValue, CancellationToken ct)
        {
            if (endpoint.IsSiemens)
            {
                var comm = _siemensManager.GetHeartbeat(endpoint.DeviceName)
                           ?? throw new InvalidOperationException($"西门子心跳通道未创建: {endpoint.DeviceName}");
                if (!comm.IsConnected)
                    throw new InvalidOperationException($"西门子心跳通道未连接: {endpoint.DeviceName}");

                var value = CoerceSiemensValue(endpoint, rawValue);
                var length = endpoint.Length > 0 ? endpoint.Length : 1;
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(endpoint.WriteTimeoutMs);
                await comm.WriteSiemensValueAsync(
                        endpoint.AddressType,
                        endpoint.DbNumber,
                        endpoint.StartByte ?? endpoint.Address,
                        endpoint.Bit,
                        endpoint.DataType,
                        value,
                        length)
                    .WaitAsync(timeoutCts.Token)
                    .ConfigureAwait(false);
                return;
            }

            var fanuc = _fanucManager.GetHeartbeat(endpoint.DeviceName)
                        ?? throw new InvalidOperationException($"FANUC 心跳通道未创建: {endpoint.DeviceName}");
            if (!fanuc.IsConnected)
                throw new InvalidOperationException($"FANUC 心跳通道未连接: {endpoint.DeviceName}");

            var cmd = BuildFanucCommand(endpoint, rawValue)
                      ?? throw new InvalidOperationException($"FANUC 心跳值无法转换: {rawValue}");
            using var fanucCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            fanucCts.CancelAfter(endpoint.WriteTimeoutMs);
            var results = await fanuc.WriteBatchAsync(
                    new[] { cmd },
                    TimeSpan.FromMilliseconds(endpoint.WriteTimeoutMs),
                    fanucCts.Token)
                .ConfigureAwait(false);
            var r = results.FirstOrDefault();
            if (r == null || !r.Success)
                throw new InvalidOperationException(r?.Message ?? "FANUC 心跳写入失败");
        }

        private static SiemensConfig ToSiemensConfig(HeartbeatEndpoint e) => new()
        {
            Id = e.DeviceId,
            DeviceName = e.DeviceName,
            DeviceType = e.DeviceType,
            Enable = true,
            Ip = e.Ip,
            Port = e.Port > 0 ? e.Port : 102,
            Rack = e.Rack ?? 0,
            Slot = e.Slot ?? 1
        };

        private static FanucConfig ToFanucConfig(HeartbeatEndpoint e) => new()
        {
            Id = e.DeviceId,
            DeviceName = e.DeviceName,
            DeviceType = e.DeviceType,
            Enable = true,
            Ip = e.Ip,
            Port = e.Port
        };

        private static object CoerceSiemensValue(HeartbeatEndpoint endpoint, string raw)
        {
            var dt = endpoint.DataType ?? "Bool";
            if (SiemensCommunication.IsStringDataType(dt))
                return raw ?? "";

            if (string.Equals(dt, "Bool", StringComparison.OrdinalIgnoreCase)
                || string.Equals(dt, "Boolean", StringComparison.OrdinalIgnoreCase))
            {
                if (bool.TryParse(raw, out var b)) return b;
                if (raw is "1" or "0") return raw == "1";
                throw new InvalidOperationException($"Bool 心跳值无效: {raw}");
            }

            if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var n)
                || double.TryParse(raw, NumberStyles.Float, CultureInfo.CurrentCulture, out n))
                return n;

            throw new InvalidOperationException($"数值心跳值无效: {raw}");
        }

        private static FanucWriteCommand? BuildFanucCommand(HeartbeatEndpoint endpoint, string raw)
        {
            var type = (endpoint.AddressType ?? "").Trim().ToUpperInvariant();
            var addr = endpoint.Address;
            var tag = endpoint.ClientTag;

            if (type is "DI" or "DO" or "UO")
            {
                bool on;
                if (bool.TryParse(raw, out var b)) on = b;
                else if (raw is "1" or "0") on = raw == "1";
                else return null;
                return FanucWriteCommand.Digital(type, addr, on, tag);
            }

            if (type is "GI" or "GO")
            {
                if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var n)
                    && !double.TryParse(raw, NumberStyles.Float, CultureInfo.CurrentCulture, out n))
                    return null;
                return FanucWriteCommand.Group(type, addr, (int)Math.Round(n), tag);
            }

            if (type == "R")
            {
                if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var n)
                    && !double.TryParse(raw, NumberStyles.Float, CultureInfo.CurrentCulture, out n))
                    return null;
                return FanucWriteCommand.R(addr, n, tag);
            }

            // 未标明类型但 DataType=Bool 时按 DO 语义不成立；拒绝未知类型
            return null;
        }
    }

    /// <summary>心跳写目标（已解析的信号地址 + 连接参数）。</summary>
    public sealed class HeartbeatEndpoint
    {
        public long DeviceId { get; init; }
        public string DeviceName { get; init; } = "";
        public string DeviceType { get; init; } = "";
        public string Ip { get; init; } = "";
        public int Port { get; init; }
        public int? Rack { get; init; }
        public int? Slot { get; init; }

        public long SignalConfigId { get; init; }
        public string AddressType { get; init; } = "";
        public int Address { get; init; }
        public int? DbNumber { get; init; }
        public int? StartByte { get; init; }
        public int? Bit { get; init; }
        public string DataType { get; init; } = "Bool";
        public string? AddressRaw { get; init; }
        public int Length { get; init; } = 1;
        public string? ClientTag { get; init; }

        public int IntervalMs { get; set; } = 1000;
        public string Mode { get; set; } = "toggle";
        public string ValueA { get; set; } = "1";
        public string ValueB { get; set; } = "0";
        public int WriteTimeoutMs { get; set; } = 800;

        public bool IsSiemens
        {
            get
            {
                var t = (DeviceType ?? "").Trim().ToUpperInvariant();
                return t.Contains("SIEMENS") || t == "S7";
            }
        }

        /// <summary>连接指纹：变化则需重建心跳通道。</summary>
        public string ConnectionFingerprint =>
            $"{DeviceName}|{DeviceType}|{Ip}|{Port}|{Rack}|{Slot}|{SignalConfigId}|{AddressType}|{Address}|{DbNumber}|{StartByte}|{Bit}|{DataType}";
    }
}
