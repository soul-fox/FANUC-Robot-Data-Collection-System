using System.Collections.Concurrent;
using System.Globalization;
using FanucDataCollector.Options.Siemens;
using FanucDataCollector.Services;
using S7.Net;
using S7.Net.Types;

namespace FanucDataCollector.Services.Siemens
{
    /// <summary>单台西门子 PLC 连接（按 deviceName 隔离）。</summary>
    public sealed class SiemensCommunication : IDisposable
    {
        /// <summary>单次 PDU 内批量变量上限（留余量给报文头）。</summary>
        private const int MaxItemsPerPdu = 18;

        private readonly ILogger<SiemensCommunication> _logger;
        private readonly object _sync = new();
        private Plc? _plc;
        private SiemensConfig? _config;

        public SiemensCommunication(ILogger<SiemensCommunication> logger)
        {
            _logger = logger;
        }

        public string DeviceName => _config?.DeviceName ?? string.Empty;
        public bool IsConnected
        {
            get
            {
                lock (_sync)
                {
                    return _plc?.IsConnected == true;
                }
            }
        }

        public void BindConfig(SiemensConfig config)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
        }

        public Task<bool> ConnectAsync(SiemensConfig config)
        {
            BindConfig(config);
            return Task.Run(() =>
            {
                lock (_sync)
                {
                    try
                    {
                        DisposePlcUnlocked();
                        var rack = (short)(config.Rack ?? 0);
                        var slot = (short)(config.Slot ?? 1);
                        var port = config.Port > 0 ? config.Port : 102;
                        // S7-1200/1500 均走 ISO-on-TCP；机架/槽位由配置决定
                        _plc = new Plc(CpuType.S71200, config.Ip, port, rack, slot);
                        _plc.Open();
                        _logger.LogInformation(
                            "西门子 PLC 已连接 → {Device} ({Ip}:{Port} rack={Rack} slot={Slot})",
                            config.DeviceName, config.Ip, port, rack, slot);
                        return true;
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex,
                            "西门子 PLC 连接失败 → {Device} ({Ip})",
                            config.DeviceName, config.Ip);
                        DisposePlcUnlocked();
                        return false;
                    }
                }
            });
        }

        public Task<bool> ReconnectAsync()
        {
            if (_config == null) return Task.FromResult(false);
            return ConnectAsync(_config);
        }

        public void Disconnect()
        {
            lock (_sync)
            {
                DisposePlcUnlocked();
            }
        }

        public Task<object?> ReadSignalAsync(SiemensSignalConfig signal)
        {
            return Task.Run(() =>
            {
                lock (_sync)
                {
                    EnsureConnectedUnlocked();
                    return ReadSignalUnlocked(signal);
                }
            });
        }

        /// <summary>
        /// 批量读取：数值类走 ReadMultipleVars（大幅减少往返）；String/WString 按条读取。
        /// Key = 信号 Id。
        /// </summary>
        public Task<Dictionary<long, object?>> ReadSignalsBatchAsync(IReadOnlyList<SiemensSignalConfig> signals)
        {
            return Task.Run(() =>
            {
                lock (_sync)
                {
                    EnsureConnectedUnlocked();
                    var result = new Dictionary<long, object?>();
                    if (signals == null || signals.Count == 0) return result;

                    var batch = new List<(SiemensSignalConfig Sig, DataItem Item)>();

                    foreach (var signal in signals)
                    {
                        try
                        {
                            if (IsStringDataType(signal.DataType))
                            {
                                result[signal.Id] = ReadStringUnlocked(signal);
                                continue;
                            }

                            batch.Add((signal, ToDataItem(signal)));
                        }
                        catch (Exception ex)
                        {
                            _logger.LogWarning(ex,
                                "S7 准备读取失败: {Signal} ({Addr})",
                                signal.SignalName, DeviceSignalMapper.BuildSiemensAddressRaw(signal));
                            result[signal.Id] = null;
                        }
                    }

                    foreach (var chunk in Chunk(batch, MaxItemsPerPdu))
                    {
                        var items = chunk.Select(x => x.Item).ToList();
                        try
                        {
                            _plc!.ReadMultipleVars(items);
                            for (var i = 0; i < chunk.Count; i++)
                            {
                                var sig = chunk[i].Sig;
                                result[sig.Id] = NormalizeReadValue(items[i].Value, sig.DataType);
                            }
                        }
                        catch (Exception ex)
                        {
                            _logger.LogWarning(ex, "S7 批量读取失败，回退为逐点读取 Device={Device}", DeviceName);
                            foreach (var (sig, _) in chunk)
                            {
                                try
                                {
                                    result[sig.Id] = ReadSignalUnlocked(sig);
                                }
                                catch (Exception oneEx)
                                {
                                    _logger.LogWarning(oneEx,
                                        "S7 信号读取失败: {Signal} ({Addr})",
                                        sig.SignalName, DeviceSignalMapper.BuildSiemensAddressRaw(sig));
                                    result[sig.Id] = null;
                                }
                            }
                        }
                    }

                    return result;
                }
            });
        }

        public Task WriteSignalAsync(SiemensSignalConfig signal, object value)
        {
            return Task.Run(() =>
            {
                lock (_sync)
                {
                    EnsureConnectedUnlocked();
                    WriteSiemensUnlocked(
                        signal.AddressType,
                        signal.DbNumber,
                        signal.StartByte,
                        signal.Bit,
                        signal.DataType,
                        value,
                        signal.Length);
                }
            });
        }

        public Task WriteAddressAsync(string addressRaw, string dataType, object value, int length = 1)
        {
            return Task.Run(() =>
            {
                lock (_sync)
                {
                    EnsureConnectedUnlocked();
                    if (IsStringDataType(dataType))
                    {
                        throw new InvalidOperationException(
                            "String/WString 写入请使用区类型+起始字节（WriteSiemensValueAsync）");
                    }

                    // 不信任可能脏的地址串：按类型用 DataItem 写时需结构化字段；此处仅兼容旧调用
                    var typed = CoerceWriteValue(value, dataType);
                    if (IsCleanPlcAddress(addressRaw))
                    {
                        _plc!.Write(addressRaw.Trim(), typed);
                        return;
                    }

                    throw new InvalidOperationException($"非法或不完整的 S7 地址: {addressRaw}");
                }
            });
        }

        public Task WriteSiemensValueAsync(
            string addressType,
            int? dbNumber,
            int startByte,
            int? bit,
            string dataType,
            object value,
            int length = 1)
        {
            return Task.Run(() =>
            {
                lock (_sync)
                {
                    EnsureConnectedUnlocked();
                    WriteSiemensUnlocked(addressType, dbNumber, startByte, bit, dataType, value, length);
                }
            });
        }

        private object? ReadSignalUnlocked(SiemensSignalConfig signal)
        {
            if (IsStringDataType(signal.DataType))
                return ReadStringUnlocked(signal);

            var item = ToDataItem(signal);
            var list = new List<DataItem> { item };
            _plc!.ReadMultipleVars(list);
            return NormalizeReadValue(list[0].Value, signal.DataType);
        }

        private void WriteSiemensUnlocked(
            string? addressType,
            int? dbNumber,
            int startByte,
            int? bit,
            string? dataType,
            object value,
            int length)
        {
            if (IsStringDataType(dataType))
            {
                WriteStringUnlocked(addressType, dbNumber, startByte, dataType!, value, length);
                return;
            }

            var temp = new SiemensSignalConfig
            {
                AddressType = addressType ?? "DB",
                DbNumber = dbNumber,
                StartByte = startByte,
                Bit = bit,
                DataType = dataType ?? "Bool",
                Length = length > 0 ? length : 1
            };
            var item = ToDataItem(temp);
            item.Value = CoerceWriteValue(value, dataType);
            _plc!.Write(new[] { item });
        }

        private object? ReadStringUnlocked(SiemensSignalConfig signal)
        {
            var (area, db) = ResolveArea(signal.AddressType, signal.DbNumber);
            var reserved = NormalizeStringLength(signal.DataType, signal.Length);
            if (reserved <= 1)
            {
                _logger.LogWarning(
                    "S7 String/WString 长度疑似未配置: {Signal} Length={Length}，请按 PLC 声明的最大字符数填写",
                    signal.SignalName, signal.Length);
            }

            // WString 起始字节须偶对齐
            if (IsWStringDataType(signal.DataType) && (signal.StartByte % 2) != 0)
            {
                throw new InvalidOperationException(
                    $"WString 起始字节必须为偶数: {signal.SignalName} StartByte={signal.StartByte}");
            }

            var varType = IsWStringDataType(signal.DataType) ? VarType.S7WString : VarType.S7String;
            // count = 保留字符数（不含头）；库会按 2+n / 4+2n 读字节
            var raw = _plc!.Read(area, db, signal.StartByte, varType, reserved);
            if (raw is string s) return s;
            if (raw is byte[] bytes)
            {
                return IsWStringDataType(signal.DataType)
                    ? S7WString.FromByteArray(bytes)
                    : S7String.FromByteArray(bytes);
            }

            return raw?.ToString() ?? string.Empty;
        }

        private void WriteStringUnlocked(
            string? addressType,
            int? dbNumber,
            int startByte,
            string dataType,
            object value,
            int length)
        {
            var (area, db) = ResolveArea(addressType, dbNumber);
            var reserved = NormalizeStringLength(dataType, length);
            if (IsWStringDataType(dataType) && (startByte % 2) != 0)
            {
                throw new InvalidOperationException($"WString 起始字节必须为偶数: StartByte={startByte}");
            }

            var text = value?.ToString() ?? string.Empty;
            byte[] bytes = IsWStringDataType(dataType)
                ? S7WString.ToByteArray(text, reserved)
                : S7String.ToByteArray(text, reserved);
            _plc!.WriteBytes(area, db, startByte, bytes);
        }

        private static DataItem ToDataItem(SiemensSignalConfig signal)
        {
            var (area, db) = ResolveArea(signal.AddressType, signal.DbNumber);
            var dt = (signal.DataType ?? "Bool").Trim();
            var item = new DataItem
            {
                DataType = area,
                DB = db,
                StartByteAdr = signal.StartByte,
                Count = 1,
                BitAdr = 0
            };

            if (string.Equals(dt, "Bool", StringComparison.OrdinalIgnoreCase)
                || string.Equals(dt, "Boolean", StringComparison.OrdinalIgnoreCase))
            {
                item.VarType = VarType.Bit;
                item.BitAdr = (byte)Math.Clamp(signal.Bit ?? 0, 0, 7);
            }
            else if (string.Equals(dt, "LReal", StringComparison.OrdinalIgnoreCase)
                     || string.Equals(dt, "Double", StringComparison.OrdinalIgnoreCase))
            {
                // 64-bit IEEE；起始字节建议按 PLC 对齐（通常偶对齐/8 字节边界）
                item.VarType = VarType.LReal;
            }
            else if (string.Equals(dt, "Real", StringComparison.OrdinalIgnoreCase)
                     || string.Equals(dt, "Float", StringComparison.OrdinalIgnoreCase))
            {
                // 关键：勿用 DBD 字符串地址（会被解析成 DWord/uint）
                item.VarType = VarType.Real;
            }
            else if (string.Equals(dt, "DInt", StringComparison.OrdinalIgnoreCase))
            {
                item.VarType = VarType.DInt;
            }
            else if (string.Equals(dt, "DWord", StringComparison.OrdinalIgnoreCase)
                     || string.Equals(dt, "UDInt", StringComparison.OrdinalIgnoreCase))
            {
                item.VarType = VarType.DWord;
            }
            else if (string.Equals(dt, "Word", StringComparison.OrdinalIgnoreCase)
                     || string.Equals(dt, "UInt", StringComparison.OrdinalIgnoreCase))
            {
                item.VarType = VarType.Word;
            }
            else if (string.Equals(dt, "Byte", StringComparison.OrdinalIgnoreCase))
            {
                item.VarType = VarType.Byte;
            }
            else
            {
                // Int / INT
                item.VarType = VarType.Int;
            }

            return item;
        }

        private static (DataType area, int db) ResolveArea(string? addressType, int? dbNumber)
        {
            var area = (addressType ?? "DB").Trim().ToUpperInvariant();
            return area switch
            {
                "I" or "E" => (DataType.Input, 0),
                "Q" or "A" => (DataType.Output, 0),
                "M" => (DataType.Memory, 0),
                _ => (DataType.DataBlock, dbNumber is > 0 ? dbNumber.Value : 1)
            };
        }

        public static bool IsStringDataType(string? dataType)
        {
            var dt = (dataType ?? "").Trim();
            return string.Equals(dt, "String", StringComparison.OrdinalIgnoreCase)
                   || string.Equals(dt, "WString", StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsWStringDataType(string? dataType)
            => string.Equals((dataType ?? "").Trim(), "WString", StringComparison.OrdinalIgnoreCase);

        /// <summary>Length = PLC 中声明的最大字符数（非字节数）。</summary>
        public static int NormalizeStringLength(string? dataType, int length)
        {
            var n = length > 0 ? length : 1;
            if (IsWStringDataType(dataType))
                return Math.Clamp(n, 1, 16382);
            return Math.Clamp(n, 1, 254);
        }

        private static bool IsCleanPlcAddress(string? addressRaw)
        {
            if (string.IsNullOrWhiteSpace(addressRaw)) return false;
            var a = addressRaw.Trim();
            if (a.Contains(' ') || a.Contains('(') || a.Contains(')')) return false;
            return a.StartsWith("DB", StringComparison.OrdinalIgnoreCase)
                   || a.StartsWith("M", StringComparison.OrdinalIgnoreCase)
                   || a.StartsWith("I", StringComparison.OrdinalIgnoreCase)
                   || a.StartsWith("Q", StringComparison.OrdinalIgnoreCase)
                   || a.StartsWith("E", StringComparison.OrdinalIgnoreCase)
                   || a.StartsWith("A", StringComparison.OrdinalIgnoreCase);
        }

        private static List<List<T>> Chunk<T>(List<T> source, int size)
        {
            var list = new List<List<T>>();
            for (var i = 0; i < source.Count; i += size)
                list.Add(source.GetRange(i, Math.Min(size, source.Count - i)));
            return list;
        }

        private void EnsureConnectedUnlocked()
        {
            if (_plc?.IsConnected != true)
                throw new InvalidOperationException($"西门子设备 {DeviceName} 未连接");
        }

        private void DisposePlcUnlocked()
        {
            if (_plc == null) return;
            try
            {
                if (_plc.IsConnected) _plc.Close();
            }
            catch { /* ignore */ }
            _plc = null;
        }

        public void Dispose() => Disconnect();

        private static object? NormalizeReadValue(object? raw, string? dataType)
        {
            if (raw == null) return null;
            var dt = (dataType ?? "Bool").Trim();

            if (IsStringDataType(dt))
                return raw.ToString() ?? string.Empty;

            if (string.Equals(dt, "Bool", StringComparison.OrdinalIgnoreCase)
                || string.Equals(dt, "Boolean", StringComparison.OrdinalIgnoreCase))
            {
                if (raw is bool b) return b;
                return Convert.ToInt32(raw, CultureInfo.InvariantCulture) != 0;
            }

            if (string.Equals(dt, "LReal", StringComparison.OrdinalIgnoreCase)
                || string.Equals(dt, "Double", StringComparison.OrdinalIgnoreCase))
            {
                if (raw is double ld) return ld;
                if (raw is float lf) return (double)lf;
                if (raw is ulong ul) return BitConverter.Int64BitsToDouble(unchecked((long)ul));
                if (raw is long ll) return BitConverter.Int64BitsToDouble(ll);
                return Convert.ToDouble(raw, CultureInfo.InvariantCulture);
            }

            if (string.Equals(dt, "Real", StringComparison.OrdinalIgnoreCase)
                || string.Equals(dt, "Float", StringComparison.OrdinalIgnoreCase))
            {
                // DataItem/VarType.Real → float；若仍拿到 uint（旧路径）则按 IEEE 位重解释
                if (raw is float f) return f;
                if (raw is double d) return (float)d;
                if (raw is uint u) return Conversion.ConvertToFloat(u);
                if (raw is int i) return Conversion.ConvertToFloat(unchecked((uint)i));
                return Convert.ToSingle(raw, CultureInfo.InvariantCulture);
            }

            if (string.Equals(dt, "DInt", StringComparison.OrdinalIgnoreCase))
            {
                if (raw is int di) return di;
                if (raw is uint ud) return unchecked((int)ud);
                return Convert.ToInt32(raw, CultureInfo.InvariantCulture);
            }

            if (string.Equals(dt, "DWord", StringComparison.OrdinalIgnoreCase)
                || string.Equals(dt, "UDInt", StringComparison.OrdinalIgnoreCase))
            {
                if (raw is uint udw) return udw;
                return Convert.ToUInt32(raw, CultureInfo.InvariantCulture);
            }

            if (string.Equals(dt, "Word", StringComparison.OrdinalIgnoreCase)
                || string.Equals(dt, "UInt", StringComparison.OrdinalIgnoreCase))
            {
                if (raw is ushort uw) return uw;
                return Convert.ToUInt16(raw, CultureInfo.InvariantCulture);
            }

            if (string.Equals(dt, "Byte", StringComparison.OrdinalIgnoreCase))
            {
                if (raw is byte by) return by;
                return Convert.ToByte(raw, CultureInfo.InvariantCulture);
            }

            // Int
            if (raw is short sh) return sh;
            if (raw is ushort ush) return unchecked((short)ush);
            return Convert.ToInt16(raw, CultureInfo.InvariantCulture);
        }

        private static object CoerceWriteValue(object value, string? dataType)
        {
            var dt = (dataType ?? "Bool").Trim();
            if (IsStringDataType(dt))
                return value?.ToString() ?? string.Empty;

            if (string.Equals(dt, "Bool", StringComparison.OrdinalIgnoreCase)
                || string.Equals(dt, "Boolean", StringComparison.OrdinalIgnoreCase))
            {
                if (value is bool b) return b;
                if (value is string s && bool.TryParse(s, out var pb)) return pb;
                return Convert.ToDouble(value, CultureInfo.InvariantCulture) != 0;
            }

            if (string.Equals(dt, "LReal", StringComparison.OrdinalIgnoreCase)
                || string.Equals(dt, "Double", StringComparison.OrdinalIgnoreCase))
                return Convert.ToDouble(value, CultureInfo.InvariantCulture);

            if (string.Equals(dt, "Real", StringComparison.OrdinalIgnoreCase)
                || string.Equals(dt, "Float", StringComparison.OrdinalIgnoreCase))
                return Convert.ToSingle(value, CultureInfo.InvariantCulture);

            if (string.Equals(dt, "DInt", StringComparison.OrdinalIgnoreCase))
                return Convert.ToInt32(value, CultureInfo.InvariantCulture);

            if (string.Equals(dt, "DWord", StringComparison.OrdinalIgnoreCase)
                || string.Equals(dt, "UDInt", StringComparison.OrdinalIgnoreCase))
                return Convert.ToUInt32(value, CultureInfo.InvariantCulture);

            if (string.Equals(dt, "Word", StringComparison.OrdinalIgnoreCase)
                || string.Equals(dt, "UInt", StringComparison.OrdinalIgnoreCase))
                return Convert.ToUInt16(value, CultureInfo.InvariantCulture);

            if (string.Equals(dt, "Byte", StringComparison.OrdinalIgnoreCase))
                return Convert.ToByte(value, CultureInfo.InvariantCulture);

            return Convert.ToInt16(value, CultureInfo.InvariantCulture);
        }
    }

    /// <summary>多台西门子 PLC 连接池（采集连接与心跳连接分离，互不抢同一 _sync）。</summary>
    public sealed class SiemensPlcManager
    {
        private readonly ConcurrentDictionary<string, SiemensCommunication> _map =
            new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, SiemensCommunication> _heartbeatMap =
            new(StringComparer.OrdinalIgnoreCase);
        private readonly ILoggerFactory _loggerFactory;
        private readonly ILogger<SiemensPlcManager> _logger;

        public SiemensPlcManager(ILoggerFactory loggerFactory, ILogger<SiemensPlcManager> logger)
        {
            _loggerFactory = loggerFactory;
            _logger = logger;
        }

        public SiemensCommunication GetOrCreate(SiemensConfig config)
        {
            return _map.GetOrAdd(config.DeviceName, _ =>
            {
                var comm = new SiemensCommunication(
                    _loggerFactory.CreateLogger<SiemensCommunication>());
                comm.BindConfig(config);
                _logger.LogInformation("已创建西门子通信对象 → {Device} ({Ip})", config.DeviceName, config.Ip);
                return comm;
            });
        }

        /// <summary>心跳专用第二连接，与采集连接隔离。</summary>
        public SiemensCommunication GetOrCreateHeartbeat(SiemensConfig config)
        {
            return _heartbeatMap.GetOrAdd(config.DeviceName, _ =>
            {
                var comm = new SiemensCommunication(
                    _loggerFactory.CreateLogger<SiemensCommunication>());
                comm.BindConfig(config);
                _logger.LogInformation("已创建西门子心跳通道 → {Device} ({Ip})", config.DeviceName, config.Ip);
                return comm;
            });
        }

        public SiemensCommunication? Get(string deviceName)
        {
            _map.TryGetValue(deviceName, out var c);
            return c;
        }

        public SiemensCommunication? GetHeartbeat(string deviceName)
        {
            _heartbeatMap.TryGetValue(deviceName, out var c);
            return c;
        }

        public async Task<bool> EnsureConnectedAsync(SiemensConfig config)
        {
            var comm = GetOrCreate(config);
            if (comm.IsConnected) return true;
            return await comm.ConnectAsync(config).ConfigureAwait(false);
        }

        public async Task<bool> EnsureHeartbeatConnectedAsync(SiemensConfig config)
        {
            var comm = GetOrCreateHeartbeat(config);
            if (comm.IsConnected) return true;
            return await comm.ConnectAsync(config).ConfigureAwait(false);
        }

        public void Disconnect(string deviceName)
        {
            if (string.IsNullOrWhiteSpace(deviceName)) return;
            if (_map.TryRemove(deviceName, out var comm))
            {
                try { comm.Dispose(); }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "断开西门子时异常 → {Device}", deviceName);
                }
            }
        }

        public void DisconnectHeartbeat(string deviceName)
        {
            if (string.IsNullOrWhiteSpace(deviceName)) return;
            if (_heartbeatMap.TryRemove(deviceName, out var comm))
            {
                try { comm.Dispose(); }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "断开西门子心跳通道时异常 → {Device}", deviceName);
                }
            }
        }

        public void DisconnectAll()
        {
            foreach (var kv in _map)
            {
                try { kv.Value.Dispose(); } catch { /* ignore */ }
            }
            _map.Clear();
            foreach (var kv in _heartbeatMap)
            {
                try { kv.Value.Dispose(); } catch { /* ignore */ }
            }
            _heartbeatMap.Clear();
        }
    }
}
