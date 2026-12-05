using FanucDataCollector.Data;
using FanucDataCollector.Options.Fanuc;
using FanucDataCollector.Services.Events;
using FanucDataCollector.Services.TimeSeries;
using FanucDataCollector.Hubs;
using InfluxDB.Client;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using System.Globalization;
using System.Text.Json;
using static FanucDataCollector.Services.Events.TriggerRule;

namespace FanucDataCollector.Services.Monitoring
{
    public class AlarmService
    {
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<AlarmService> _logger;
        private readonly IHubContext<DataCollectionHub, IDataCollectionClient> _hubContext;
        private readonly InfluxDBClient? _influxClient;
        private readonly InfluxDBOptions? _influxOptions;

        public AlarmService(
            IServiceScopeFactory scopeFactory,
            ILogger<AlarmService> logger,
            IHubContext<DataCollectionHub, IDataCollectionClient> hubContext,
            InfluxDBClient? influxClient = null,
            InfluxDBOptions? influxOptions = null)
        {
            _scopeFactory = scopeFactory;
            _logger = logger;
            _hubContext = hubContext;
            _influxClient = influxClient;
            _influxOptions = influxOptions;
        }

        /// <summary>
        /// 记录报警快照到数据库并 SignalR 推送（记录窗口内）
        /// </summary>
        public Task RecordAlarmSnapshotAsync(
            EventTriggerEngine.RecordingWindow window,
            FanucSignalConfig signal,
            double currentValue,
            double latchedThreshold,
            AlarmConfiguration alarmConfig)
            => RecordAlarmSnapshotCoreAsync(
                window.DeviceName,
                window.DeviceType,
                signal.Id,
                signal.SignalName,
                currentValue,
                latchedThreshold,
                alarmConfig,
                window.SessionId,
                window.SnapshotId,
                window.ProductId);

        /// <summary>
        /// 始终监控报警（如 Bool 位报警，无记录窗口）
        /// </summary>
        public Task RecordContinuousAlarmAsync(
            string deviceName,
            string deviceType,
            long signalConfigId,
            string signalName,
            double currentValue,
            AlarmConfiguration alarmConfig)
        {
            var threshold = string.Equals(alarmConfig.Condition, "BoolFalse", StringComparison.OrdinalIgnoreCase)
                ? 0.0
                : 1.0;
            return RecordAlarmSnapshotCoreAsync(
                deviceName,
                deviceType,
                signalConfigId,
                signalName,
                currentValue,
                threshold,
                alarmConfig,
                sessionId: string.Empty,
                recordingWindowId: null,
                productId: null);
        }

        private async Task RecordAlarmSnapshotCoreAsync(
            string deviceName,
            string? deviceType,
            long signalConfigId,
            string signalName,
            double currentValue,
            double latchedThreshold,
            AlarmConfiguration alarmConfig,
            string? sessionId,
            long? recordingWindowId,
            long? productId)
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var dbContext = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();

                var severity = ResolveSeverity(alarmConfig.Severity, currentValue, latchedThreshold, alarmConfig.Condition);
                var alarmText = BuildAlarmDisplayText(signalName, currentValue, latchedThreshold, alarmConfig);
                var isBool = EventTriggerEngine.IsBoolAlarmCondition(alarmConfig.Condition);
                var alarmType = isBool
                    ? "BoolSignal"
                    : alarmConfig.ThresholdSourceType == "FromSignal"
                        ? "DynamicThreshold"
                        : "StaticThreshold";

                var snapshotData = new Dictionary<string, object?>
                {
                    ["MonitoredSignal"] = signalName,
                    ["MonitoredSignalConfigId"] = signalConfigId,
                    ["CurrentValue"] = currentValue,
                    ["LatchedThreshold"] = latchedThreshold,
                    ["Condition"] = alarmConfig.Condition,
                    ["IsDynamic"] = alarmConfig.ThresholdSourceType == "FromSignal",
                    ["ThresholdSourceType"] = alarmConfig.ThresholdSourceType,
                    ["ThresholdSourceAddress"] = alarmConfig.ThresholdSourceAddressType != null
                        ? $"{alarmConfig.ThresholdSourceAddressType}[{alarmConfig.ThresholdSourceAddress}]"
                        : null,
                    ["ThresholdOffset"] = alarmConfig.ThresholdOffset,
                    ["ThresholdOffsetMode"] = alarmConfig.ThresholdOffsetMode,
                    ["ThresholdSourceSignalConfigId"] = alarmConfig.ThresholdSourceSignalConfigId,
                    ["AlarmTime"] = DateTime.UtcNow,
                    ["DeviceName"] = deviceName,
                    ["RecordingWindowSnapshotId"] = recordingWindowId,
                    ["SessionId"] = sessionId ?? string.Empty,
                    ["Description"] = alarmConfig.Description,
                    ["Message"] = alarmText,
                    ["Severity"] = severity,
                    ["IsConfirmed"] = false,
                    ["AlarmType"] = alarmType
                };

                var snapshot = new EventSnapshotEntity
                {
                    SessionId = sessionId ?? string.Empty,
                    DeviceType = string.IsNullOrWhiteSpace(deviceType) ? "Unknown" : deviceType,
                    SignalConfigId = signalConfigId,
                    SnapshotType = "Instant",
                    EventType = "Alarm",
                    TriggerSignalName = signalName,
                    StartTimestamp = DateTime.UtcNow,
                    SnapshotData = JsonSerializer.Serialize(snapshotData),
                    Description = alarmText,
                    ProductId = productId,
                    CreatedAt = DateTime.UtcNow
                };

                await dbContext.EventSnapshots.AddAsync(snapshot);
                await dbContext.SaveChangesAsync();

                _logger.LogWarning(
                    "【报警记录】Device={Device}, Signal={Signal}, Value={Value:F2}, Threshold={Threshold:F2}, Condition={Condition}, Text={Text}",
                    deviceName, signalName, currentValue, latchedThreshold, alarmConfig.Condition, alarmText);

                var alarmEvent = new AlarmEventDto
                {
                    Id = snapshot.Id,
                    DeviceName = deviceName,
                    SignalName = signalName,
                    CurrentValue = currentValue,
                    Threshold = latchedThreshold,
                    Condition = alarmConfig.Condition,
                    IsDynamic = alarmConfig.ThresholdSourceType == "FromSignal",
                    AlarmTime = DateTime.UtcNow,
                    SessionId = sessionId ?? string.Empty,
                    RecordingWindowId = recordingWindowId ?? 0,
                    Severity = severity,
                    Description = alarmText
                };

                await _hubContext.Clients.All.ReceiveAlarm(alarmEvent);
                _logger.LogInformation("【报警推送】已通过 SignalR 推送报警事件，ID={Id}", snapshot.Id);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "记录报警快照失败");
            }
        }

        private static string BuildAlarmDisplayText(
            string signalName,
            double currentValue,
            double latchedThreshold,
            AlarmConfiguration alarmConfig)
        {
            if (!string.IsNullOrWhiteSpace(alarmConfig.Description))
                return alarmConfig.Description.Trim();

            if (EventTriggerEngine.IsBoolAlarmCondition(alarmConfig.Condition))
            {
                var state = string.Equals(alarmConfig.Condition, "BoolTrue", StringComparison.OrdinalIgnoreCase)
                    ? "为真(ON)"
                    : "为假(OFF)";
                return $"{signalName} {state}";
            }

            return $"报警: {signalName} = {currentValue:F2}, 阈值 = {latchedThreshold:F2} ({alarmConfig.Condition})";
        }

        public async Task<List<AlarmApiDto>> GetRealtimeAlarmsAsync(int limit = 50)
        {
            limit = Math.Clamp(limit, 1, 500);
            // 实时：最近一段时间 + 优先未确认，取最新 N 条
            var list = await QueryAlarmsAsync(
                startTime: DateTime.UtcNow.AddDays(-7),
                endTime: null,
                deviceName: null,
                severity: null,
                limit: Math.Max(limit * 3, 100),
                offset: 0);

            return list
                .OrderBy(a => a.IsConfirmed)
                .ThenByDescending(a => a.Timestamp)
                .Take(limit)
                .ToList();
        }

        public async Task<List<AlarmApiDto>> QueryAlarmsAsync(
            DateTime? startTime,
            DateTime? endTime,
            string? deviceName,
            string? severity,
            int limit = 200,
            int offset = 0)
        {
            limit = Math.Clamp(limit, 1, 1000);
            offset = Math.Max(0, offset);

            using var scope = _scopeFactory.CreateScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();

            var query = dbContext.EventSnapshots
                .AsNoTracking()
                .Where(e => e.EventType == "Alarm");

            if (startTime.HasValue)
                query = query.Where(e => e.StartTimestamp >= startTime.Value.ToUniversalTime());

            if (endTime.HasValue)
                query = query.Where(e => e.StartTimestamp <= endTime.Value.ToUniversalTime());

            // 设备名存在 SnapshotData JSON 中，先多取再内存过滤
            var take = string.IsNullOrWhiteSpace(deviceName) && string.IsNullOrWhiteSpace(severity)
                ? limit
                : Math.Min(limit + offset + 500, 2000);

            var snapshots = await query
                .OrderByDescending(e => e.StartTimestamp)
                .Take(take + offset)
                .ToListAsync();

            var alarms = snapshots
                .Select(MapSnapshotToApiDto)
                .Where(a => a != null)
                .Cast<AlarmApiDto>()
                .ToList();

            if (!string.IsNullOrWhiteSpace(deviceName))
            {
                alarms = alarms
                    .Where(a => a.DeviceName.Equals(deviceName, StringComparison.OrdinalIgnoreCase))
                    .ToList();
            }

            if (!string.IsNullOrWhiteSpace(severity))
            {
                alarms = alarms
                    .Where(a => a.Severity.Equals(severity, StringComparison.OrdinalIgnoreCase))
                    .ToList();
            }

            return alarms.Skip(offset).Take(limit).ToList();
        }

        public async Task<bool> ConfirmAlarmAsync(long id)
        {
            using var scope = _scopeFactory.CreateScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();

            var snapshot = await dbContext.EventSnapshots
                .FirstOrDefaultAsync(e => e.Id == id && e.EventType == "Alarm");
            if (snapshot == null)
                return false;

            snapshot.SnapshotData = SetConfirmedInSnapshotData(snapshot.SnapshotData, true);
            snapshot.EndTimestamp ??= DateTime.UtcNow;
            await dbContext.SaveChangesAsync();
            return true;
        }

        public async Task<int> ConfirmAlarmsBatchAsync(IEnumerable<long> ids)
        {
            var idList = ids.Distinct().ToList();
            if (idList.Count == 0)
                return 0;

            using var scope = _scopeFactory.CreateScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();

            var snapshots = await dbContext.EventSnapshots
                .Where(e => idList.Contains(e.Id) && e.EventType == "Alarm")
                .ToListAsync();

            foreach (var snapshot in snapshots)
            {
                snapshot.SnapshotData = SetConfirmedInSnapshotData(snapshot.SnapshotData, true);
                snapshot.EndTimestamp ??= DateTime.UtcNow;
            }

            await dbContext.SaveChangesAsync();
            return snapshots.Count;
        }

        public async Task<AlarmStatisticsDto> GetAlarmStatisticsAsync(
            DateTime? startTime,
            DateTime? endTime,
            string? deviceName)
        {
            var alarms = await QueryAlarmsAsync(startTime, endTime, deviceName, null, limit: 1000, offset: 0);
            return new AlarmStatisticsDto
            {
                TotalCount = alarms.Count,
                CriticalCount = alarms.Count(a => a.Severity == "Critical"),
                HighCount = alarms.Count(a => a.Severity == "High"),
                MediumCount = alarms.Count(a => a.Severity == "Medium"),
                LowCount = alarms.Count(a => a.Severity == "Low"),
                UnconfirmedCount = alarms.Count(a => !a.IsConfirmed)
            };
        }

        /// <summary>
        /// 报警前后信号趋势（默认 ±10 分钟，按设备+信号查 InfluxDB）
        /// </summary>
        public async Task<AlarmSignalTrendDto> GetAlarmSignalTrendAsync(long alarmId, int minutesBefore = 10, int minutesAfter = 10)
        {
            minutesBefore = Math.Clamp(minutesBefore, 1, 60);
            minutesAfter = Math.Clamp(minutesAfter, 1, 60);

            using var scope = _scopeFactory.CreateScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();

            var snapshot = await dbContext.EventSnapshots
                .AsNoTracking()
                .FirstOrDefaultAsync(e => e.Id == alarmId && e.EventType == "Alarm");

            if (snapshot == null)
                throw new KeyNotFoundException($"报警 ID {alarmId} 不存在");

            var alarm = MapSnapshotToApiDto(snapshot)
                        ?? throw new InvalidOperationException($"报警 ID {alarmId} 数据解析失败");

            // 报警写入用 DateTime.UtcNow；MySQL 读回常为 Unspecified，不能再 ToUniversalTime（会再偏 8 小时）
            var center = AsUtcTimestamp(alarm.Timestamp);
            var startUtc = center.AddMinutes(-minutesBefore);
            var endUtc = center.AddMinutes(minutesAfter);

            var result = new AlarmSignalTrendDto
            {
                AlarmId = alarm.Id,
                DeviceName = alarm.DeviceName,
                SignalName = alarm.SignalName,
                AlarmTime = center,
                Threshold = alarm.MaxValue ?? alarm.MinValue,
                StartTime = startUtc,
                EndTime = endUtc,
                Points = new List<AlarmSignalTrendPointDto>()
            };

            if (_influxClient == null || _influxOptions == null || string.IsNullOrWhiteSpace(_influxOptions.Bucket))
            {
                _logger.LogWarning("InfluxDB 未配置，无法查询报警信号趋势，AlarmId={Id}", alarmId);
                result.Message = "InfluxDB 未配置，无法查询信号趋势";
                return result;
            }

            if (string.IsNullOrWhiteSpace(alarm.DeviceName) || string.IsNullOrWhiteSpace(alarm.SignalName))
            {
                result.Message = "报警记录缺少设备名或信号名，无法查询趋势";
                return result;
            }

            var deviceEsc = EscapeFluxString(alarm.DeviceName.Trim());
            var signalEsc = EscapeFluxString(alarm.SignalName.Trim());
            var bucket = EscapeFluxString(_influxOptions.Bucket);
            var org = _influxOptions.Organization;

            try
            {
                var queryApi = _influxClient.GetQueryApi();

                // 1) 数值字段聚合查询
                var fluxAgg = BuildSignalTrendFlux(bucket, startUtc, endUtc, deviceEsc, signalEsc, aggregate: true);
                result.Points = await QueryNumericPointsAsync(queryApi, fluxAgg, org);

                // 2) 无点时降级：不聚合原始 value
                if (result.Points.Count == 0)
                {
                    var fluxRaw = BuildSignalTrendFlux(bucket, startUtc, endUtc, deviceEsc, signalEsc, aggregate: false);
                    result.Points = await QueryNumericPointsAsync(queryApi, fluxRaw, org);
                }

                // 3) 仍无点：探测同设备是否有该时段任意信号（区分「库空」与「信号名不匹配」）
                if (result.Points.Count == 0)
                {
                    var probeFlux = $@"
from(bucket: ""{bucket}"")
  |> range(start: {startUtc:yyyy-MM-ddTHH:mm:ss.fffZ}, stop: {endUtc:yyyy-MM-ddTHH:mm:ss.fffZ})
  |> filter(fn: (r) => r._measurement == ""robot_signal"")
  |> filter(fn: (r) => r.device_name == ""{deviceEsc}"")
  |> filter(fn: (r) => r._field == ""value"")
  |> keep(columns: [""signal_name""])
  |> distinct(column: ""signal_name"")
  |> limit(n: 20)
";
                    var availableSignals = await QueryDistinctSignalNamesAsync(queryApi, probeFlux, org);

                    _logger.LogWarning(
                        "报警趋势无点 AlarmId={Id}, Device={Device}, Signal={Signal}, Range={Start}~{End}, Org={Org}, Bucket={Bucket}, DeviceSignalsInRange={Signals}",
                        alarmId, alarm.DeviceName, alarm.SignalName,
                        startUtc.ToString("o"), endUtc.ToString("o"),
                        org, _influxOptions.Bucket,
                        availableSignals.Count == 0 ? "(无)" : string.Join(",", availableSignals));

                    if (availableSignals.Count == 0)
                    {
                        result.Message =
                            $"该时段设备「{alarm.DeviceName}」在 InfluxDB 中无任何数值点。" +
                            $"查询窗口 UTC: {startUtc:HH:mm:ss}~{endUtc:HH:mm:ss}。" +
                            "请确认采集是否在写入、Bucket/Org 是否与写入一致。";
                    }
                    else if (!availableSignals.Any(s =>
                                 string.Equals(s, alarm.SignalName.Trim(), StringComparison.OrdinalIgnoreCase)))
                    {
                        result.Message =
                            $"该时段设备有数据，但信号名「{alarm.SignalName}」未匹配。" +
                            $"同窗口可见信号示例: {string.Join(", ", availableSignals.Take(8))}。" +
                            "请核对报警 SnapshotData.MonitoredSignal 与采集配置 SignalName 是否一致。";
                    }
                    else
                    {
                        result.Message =
                            $"信号名存在但 value 字段无点（可能写入的是 value_str，如 PR 坐标）。" +
                            $"信号={alarm.SignalName}";
                    }
                }
                else
                {
                    result.Message = $"已加载 {result.Points.Count} 个点";
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "查询报警信号趋势失败，AlarmId={Id}", alarmId);
                result.Message = "查询 InfluxDB 失败：" + ex.Message;
            }

            return result;
        }

        /// <summary>
        /// 报警/采集时间戳按 UTC 语义处理：Unspecified 视为已是 UTC，避免二次时区转换。
        /// </summary>
        private static DateTime AsUtcTimestamp(DateTime dt) =>
            dt.Kind switch
            {
                DateTimeKind.Utc => dt,
                DateTimeKind.Local => dt.ToUniversalTime(),
                _ => DateTime.SpecifyKind(dt, DateTimeKind.Utc)
            };

        private static string BuildSignalTrendFlux(
            string bucket,
            DateTime startUtc,
            DateTime endUtc,
            string deviceEsc,
            string signalEsc,
            bool aggregate)
        {
            var flux = $@"
from(bucket: ""{bucket}"")
  |> range(
      start: {startUtc:yyyy-MM-ddTHH:mm:ss.fffZ},
      stop:  {endUtc:yyyy-MM-ddTHH:mm:ss.fffZ}
  )
  |> filter(fn: (r) => r._measurement == ""robot_signal"")
  |> filter(fn: (r) => r.device_name == ""{deviceEsc}"")
  |> filter(fn: (r) => r.signal_name == ""{signalEsc}"")
  |> filter(fn: (r) => r._field == ""value"")
";
            if (aggregate)
            {
                flux += @"
  |> aggregateWindow(every: 5s, fn: mean, createEmpty: false)
";
            }

            flux += @"
  |> keep(columns: [""_time"", ""_value""])
  |> sort(columns: [""_time""])
  |> limit(n: 500)
";
            return flux;
        }

        private async Task<List<AlarmSignalTrendPointDto>> QueryNumericPointsAsync(
            QueryApi queryApi,
            string flux,
            string org)
        {
            var points = new List<AlarmSignalTrendPointDto>();
            var tables = await queryApi.QueryAsync(flux, org);
            foreach (var table in tables)
            {
                foreach (var record in table.Records)
                {
                    var time = record.GetTime()?.ToDateTimeUtc();
                    if (!time.HasValue)
                        continue;

                    double? value = null;
                    var raw = record.GetValue();
                    if (raw is double d) value = d;
                    else if (raw is float f) value = f;
                    else if (raw is decimal m) value = (double)m;
                    else if (raw != null &&
                             double.TryParse(raw.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var parsed))
                        value = parsed;

                    if (!value.HasValue)
                        continue;

                    points.Add(new AlarmSignalTrendPointDto
                    {
                        Time = time.Value,
                        Value = value.Value
                    });
                }
            }

            return points;
        }

        private async Task<List<string>> QueryDistinctSignalNamesAsync(
            QueryApi queryApi,
            string flux,
            string org)
        {
            var names = new List<string>();
            try
            {
                var tables = await queryApi.QueryAsync(flux, org);
                foreach (var table in tables)
                {
                    foreach (var record in table.Records)
                    {
                        var name = record.Values.TryGetValue("signal_name", out var v)
                            ? v?.ToString()
                            : record.GetValueByKey("signal_name")?.ToString();
                        if (!string.IsNullOrWhiteSpace(name) && !names.Contains(name))
                            names.Add(name);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "探测同设备信号名失败");
            }

            return names;
        }

        private static string EscapeFluxString(string value)
        {
            return value.Replace("\\", "\\\\").Replace("\"", "\\\"");
        }

        public async Task<List<AlarmTrendPointDto>> GetAlarmTrendAsync(
            DateTime? startTime,
            DateTime? endTime,
            string interval = "1h")
        {
            var start = (startTime ?? DateTime.UtcNow.AddDays(-1)).ToUniversalTime();
            var end = (endTime ?? DateTime.UtcNow).ToUniversalTime();
            if (end < start)
                (start, end) = (end, start);

            var alarms = await QueryAlarmsAsync(start, end, null, null, limit: 1000, offset: 0);
            var bucket = ParseInterval(interval);

            var groups = alarms
                .GroupBy(a => FloorToBucket(a.Timestamp.ToUniversalTime(), bucket))
                .OrderBy(g => g.Key)
                .Select(g => new AlarmTrendPointDto
                {
                    Time = g.Key.ToString("yyyy-MM-dd HH:mm"),
                    Timestamp = g.Key,
                    Count = g.Count(),
                    Value = g.Count()
                })
                .ToList();

            return groups;
        }

        /// <summary>兼容旧调用</summary>
        public Task<List<AlarmRecord>> GetAlarmHistoryAsync(
            DateTime? startTime = null,
            DateTime? endTime = null,
            string? deviceName = null,
            int limit = 100)
        {
            return QueryAlarmsAsync(startTime, endTime, deviceName, null, limit, 0)
                .ContinueWith(t => t.Result.Select(a => new AlarmRecord
                {
                    Id = a.Id,
                    SessionId = string.Empty,
                    DeviceName = a.DeviceName,
                    SignalName = a.SignalName,
                    CurrentValue = a.Value,
                    Threshold = a.MaxValue ?? a.MinValue ?? 0,
                    Condition = string.Empty,
                    IsDynamic = a.AlarmType == "DynamicThreshold",
                    AlarmTime = a.Timestamp,
                    Description = a.Message
                }).ToList());
        }

        private static TimeSpan ParseInterval(string? interval)
        {
            return (interval ?? "1h").Trim().ToLowerInvariant() switch
            {
                "1d" or "day" or "1day" => TimeSpan.FromDays(1),
                "15m" or "15min" => TimeSpan.FromMinutes(15),
                "30m" or "30min" => TimeSpan.FromMinutes(30),
                _ => TimeSpan.FromHours(1)
            };
        }

        private static DateTime FloorToBucket(DateTime utc, TimeSpan bucket)
        {
            if (bucket <= TimeSpan.Zero)
                bucket = TimeSpan.FromHours(1);

            var ticks = utc.Ticks - (utc.Ticks % bucket.Ticks);
            return new DateTime(ticks, DateTimeKind.Utc);
        }

        /// <summary>
        /// 优先使用阈值配置的手动等级；未配置或非法时回退自动定级。
        /// 等级词汇与子前端报警列表一致：Critical / High / Medium / Low。
        /// </summary>
        private static string ResolveSeverity(
            string? configured,
            double currentValue,
            double threshold,
            string condition)
        {
            var normalized = NormalizeSeverity(configured);
            if (!string.IsNullOrEmpty(normalized))
                return normalized;
            return DetermineSeverity(currentValue, threshold, condition);
        }

        /// <summary>归一化配置/动作中的等级；无法识别则返回 null。</summary>
        public static string? NormalizeSeverity(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            return raw.Trim() switch
            {
                "Critical" or "critical" or "紧急" or "严重" => "Critical",
                "High" or "high" or "高" => "High",
                "Medium" or "medium" or "Warning" or "warning" or "中" or "警告" => "Medium",
                "Low" or "low" or "低" => "Low",
                _ => null
            };
        }

        private static string DetermineSeverity(double currentValue, double threshold, string condition)
        {
            if (EventTriggerEngine.IsBoolAlarmCondition(condition))
                return "High";

            var deviation = Math.Abs(currentValue - threshold);
            var percentage = threshold != 0 ? (deviation / Math.Abs(threshold)) * 100 : 100;

            if (percentage > 50)
                return "Critical";
            if (percentage > 20)
                return "High";
            if (percentage > 10)
                return "Medium";
            return "Low";
        }

        private AlarmApiDto? MapSnapshotToApiDto(EventSnapshotEntity snapshot)
        {
            try
            {
                using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(snapshot.SnapshotData)
                    ? "{}"
                    : snapshot.SnapshotData);
                var root = doc.RootElement;

                var deviceName = GetString(root, "DeviceName")
                                 ?? GetString(root, "deviceName")
                                 ?? string.Empty;
                var signalName = GetString(root, "MonitoredSignal")
                                 ?? snapshot.TriggerSignalName
                                 ?? string.Empty;
                var value = GetDouble(root, "CurrentValue") ?? 0;
                var threshold = GetDouble(root, "LatchedThreshold");
                var condition = GetString(root, "Condition") ?? string.Empty;
                var isDynamic = GetBool(root, "IsDynamic");
                var severity = NormalizeSeverity(GetString(root, "Severity"))
                               ?? DetermineSeverity(value, threshold ?? value, condition);
                var isConfirmed = GetBool(root, "IsConfirmed")
                                  || snapshot.EndTimestamp.HasValue;
                var alarmType = GetString(root, "AlarmType")
                                ?? (isDynamic ? "DynamicThreshold" : "StaticThreshold");
                var description = GetString(root, "Description") ?? snapshot.Description ?? string.Empty;

                return new AlarmApiDto
                {
                    Id = snapshot.Id,
                    DeviceName = deviceName,
                    SignalName = signalName,
                    Timestamp = snapshot.StartTimestamp,
                    AlarmType = alarmType,
                    Severity = severity,
                    Value = value,
                    MinValue = threshold,
                    MaxValue = threshold,
                    Message = string.IsNullOrWhiteSpace(description)
                        ? $"{signalName} {condition} 阈值 {threshold}"
                        : description,
                    IsConfirmed = isConfirmed
                };
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "解析报警记录失败，ID={Id}", snapshot.Id);
                return null;
            }
        }

        private static string SetConfirmedInSnapshotData(string? snapshotData, bool confirmed)
        {
            Dictionary<string, JsonElement> map = new(StringComparer.OrdinalIgnoreCase);
            try
            {
                using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(snapshotData) ? "{}" : snapshotData);
                foreach (var prop in doc.RootElement.EnumerateObject())
                    map[prop.Name] = prop.Value.Clone();
            }
            catch
            {
                map = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
            }

            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream))
            {
                writer.WriteStartObject();
                foreach (var kv in map)
                {
                    if (kv.Key.Equals("IsConfirmed", StringComparison.OrdinalIgnoreCase))
                        continue;
                    writer.WritePropertyName(kv.Key);
                    kv.Value.WriteTo(writer);
                }

                writer.WriteBoolean("IsConfirmed", confirmed);
                writer.WriteEndObject();
            }

            return System.Text.Encoding.UTF8.GetString(stream.ToArray());
        }

        private static string? GetString(JsonElement root, string name)
        {
            if (!TryGetPropertyIgnoreCase(root, name, out var el))
                return null;
            return el.ValueKind == JsonValueKind.String ? el.GetString() : el.ToString();
        }

        private static double? GetDouble(JsonElement root, string name)
        {
            if (!TryGetPropertyIgnoreCase(root, name, out var el))
                return null;
            if (el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out var d))
                return d;
            if (el.ValueKind == JsonValueKind.String && double.TryParse(el.GetString(), out d))
                return d;
            return null;
        }

        private static bool GetBool(JsonElement root, string name)
        {
            if (!TryGetPropertyIgnoreCase(root, name, out var el))
                return false;
            return el.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                JsonValueKind.String => bool.TryParse(el.GetString(), out var b) && b,
                _ => false
            };
        }

        private static bool TryGetPropertyIgnoreCase(JsonElement root, string name, out JsonElement value)
        {
            if (root.ValueKind != JsonValueKind.Object)
            {
                value = default;
                return false;
            }

            foreach (var prop in root.EnumerateObject())
            {
                if (prop.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                {
                    value = prop.Value;
                    return true;
                }
            }

            value = default;
            return false;
        }
    }

    /// <summary>前端报警列表 DTO（camelCase 序列化）</summary>
    public class AlarmApiDto
    {
        public long Id { get; set; }
        public string DeviceName { get; set; } = string.Empty;
        public string SignalName { get; set; } = string.Empty;
        public DateTime Timestamp { get; set; }
        public string AlarmType { get; set; } = "DynamicThreshold";
        public string Severity { get; set; } = "Medium";
        public double Value { get; set; }
        public double? MinValue { get; set; }
        public double? MaxValue { get; set; }
        public string Message { get; set; } = string.Empty;
        public bool IsConfirmed { get; set; }
    }

    public class AlarmStatisticsDto
    {
        public int TotalCount { get; set; }
        public int CriticalCount { get; set; }
        public int HighCount { get; set; }
        public int MediumCount { get; set; }
        public int LowCount { get; set; }
        public int UnconfirmedCount { get; set; }
    }

    public class AlarmTrendPointDto
    {
        public string Time { get; set; } = string.Empty;
        public DateTime Timestamp { get; set; }
        public int Count { get; set; }
        public int Value { get; set; }
    }

    public class AlarmSignalTrendDto
    {
        public long AlarmId { get; set; }
        public string DeviceName { get; set; } = string.Empty;
        public string SignalName { get; set; } = string.Empty;
        public DateTime AlarmTime { get; set; }
        public DateTime StartTime { get; set; }
        public DateTime EndTime { get; set; }
        public double? Threshold { get; set; }
        public string Message { get; set; } = string.Empty;
        public List<AlarmSignalTrendPointDto> Points { get; set; } = new();
    }

    public class AlarmSignalTrendPointDto
    {
        public DateTime Time { get; set; }
        public double Value { get; set; }
    }

    /// <summary>旧模型兼容</summary>
    public class AlarmRecord
    {
        public long Id { get; set; }
        public string SessionId { get; set; } = string.Empty;
        public string DeviceName { get; set; } = string.Empty;
        public string SignalName { get; set; } = string.Empty;
        public double CurrentValue { get; set; }
        public double Threshold { get; set; }
        public string Condition { get; set; } = string.Empty;
        public bool IsDynamic { get; set; }
        public DateTime AlarmTime { get; set; }
        public string? Description { get; set; }
    }
}
