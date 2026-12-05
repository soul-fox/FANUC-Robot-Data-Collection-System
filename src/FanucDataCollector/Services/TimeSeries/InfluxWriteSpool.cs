using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FanucDataCollector.Services.TimeSeries
{
    /// <summary>
    /// Influx 写失败/队列满时的本地落盘与回灌（按批一个 JSON 文件）。
    /// </summary>
    public sealed class InfluxWriteSpool
    {
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = false
        };

        private readonly ILogger<InfluxWriteSpool> _logger;
        private readonly string _directory;
        private readonly int _maxFiles;
        private readonly long _maxBytes;
        private readonly bool _enabled;
        private readonly object _gate = new();

        public InfluxWriteSpool(
            IOptions<InfluxDBOptions> options,
            IHostEnvironment env,
            ILogger<InfluxWriteSpool> logger)
        {
            _logger = logger;
            var cfg = options.Value.WriteOptions;
            _enabled = cfg.SpoolEnabled;
            _maxFiles = Math.Max(10, cfg.SpoolMaxFiles);
            _maxBytes = Math.Max(1024 * 1024, cfg.SpoolMaxBytes);

            var raw = string.IsNullOrWhiteSpace(cfg.SpoolDirectory)
                ? "App_Data/influx_spool"
                : cfg.SpoolDirectory.Trim();
            _directory = Path.IsPathRooted(raw)
                ? Path.GetFullPath(raw)
                : Path.GetFullPath(Path.Combine(env.ContentRootPath, raw));

            if (_enabled)
            {
                Directory.CreateDirectory(_directory);
                _logger.LogInformation(
                    "Influx spool 已启用 → Dir={Dir}, MaxFiles={MaxFiles}, MaxBytes={MaxBytes}",
                    _directory, _maxFiles, _maxBytes);
            }
        }

        public bool Enabled => _enabled;

        public int PendingFileCount
        {
            get
            {
                if (!_enabled || !Directory.Exists(_directory))
                    return 0;
                return Directory.EnumerateFiles(_directory, "*.spool.json").Count();
            }
        }

        /// <summary>落盘一批点；成功返回 true。</summary>
        public bool TryAppend(string? deviceName, IList<TimeSeriesPoint> points)
        {
            if (!_enabled || points == null || points.Count == 0)
                return false;

            try
            {
                EnforceLimits();

                var dto = new SpoolBatchDto
                {
                    DeviceName = deviceName,
                    SavedAtUtc = DateTime.UtcNow,
                    Points = points.Select(ToDto).ToList()
                };

                var name = $"{DateTime.UtcNow:yyyyMMddHHmmssfff}_{Guid.NewGuid():N}.spool.json";
                var path = Path.Combine(_directory, name);
                var tmp = path + ".tmp";

                var json = JsonSerializer.Serialize(dto, JsonOptions);
                File.WriteAllText(tmp, json);
                File.Move(tmp, path, overwrite: true);

                _logger.LogWarning(
                    "Influx 数据已落本地 spool：{Count} 条 → Device={Device}, File={File}",
                    points.Count, deviceName, name);
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "写入 Influx spool 失败，Device={Device}, Count={Count}",
                    deviceName, points.Count);
                return false;
            }
        }

        /// <summary>取出最旧一批；调用方写成功后必须 Delete。</summary>
        public bool TryTakeOldest(out string filePath, out string? deviceName, out List<TimeSeriesPoint> points)
        {
            filePath = string.Empty;
            deviceName = null;
            points = new List<TimeSeriesPoint>();

            if (!_enabled)
                return false;

            string? oldest;
            lock (_gate)
            {
                oldest = Directory.Exists(_directory)
                    ? Directory.EnumerateFiles(_directory, "*.spool.json")
                        .OrderBy(f => f, StringComparer.Ordinal)
                        .FirstOrDefault()
                    : null;
            }

            if (oldest == null)
                return false;

            try
            {
                var json = File.ReadAllText(oldest);
                var dto = JsonSerializer.Deserialize<SpoolBatchDto>(json, JsonOptions);
                if (dto?.Points == null || dto.Points.Count == 0)
                {
                    TryDelete(oldest);
                    return false;
                }

                filePath = oldest;
                deviceName = dto.DeviceName;
                points = dto.Points.Select(FromDto).ToList();
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "读取 Influx spool 失败，将删除损坏文件：{File}", oldest);
                TryDelete(oldest);
                return false;
            }
        }

        public void Delete(string filePath)
        {
            TryDelete(filePath);
        }

        private void EnforceLimits()
        {
            if (!Directory.Exists(_directory))
                return;

            lock (_gate)
            {
                var files = Directory.EnumerateFiles(_directory, "*.spool.json")
                    .OrderBy(f => f, StringComparer.Ordinal)
                    .ToList();

                long totalBytes = 0;
                foreach (var f in files)
                {
                    try { totalBytes += new FileInfo(f).Length; }
                    catch { /* ignore */ }
                }

                while (files.Count > 0 && (files.Count >= _maxFiles || totalBytes > _maxBytes))
                {
                    var victim = files[0];
                    files.RemoveAt(0);
                    try
                    {
                        var len = new FileInfo(victim).Length;
                        File.Delete(victim);
                        totalBytes = Math.Max(0, totalBytes - len);
                        _logger.LogWarning("Influx spool 超限，删除最旧文件：{File}", Path.GetFileName(victim));
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "删除超限 spool 文件失败：{File}", victim);
                        break;
                    }
                }
            }
        }

        private static void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch
            {
                // ignore
            }
        }

        private static SpoolPointDto ToDto(TimeSeriesPoint p) => new()
        {
            Measurement = p.Measurement,
            Tags = p.Tags ?? new Dictionary<string, string>(),
            Fields = (p.Fields ?? new Dictionary<string, object>())
                .ToDictionary(kv => kv.Key, kv => ToJsonElement(kv.Value)),
            Timestamp = p.Timestamp.Kind == DateTimeKind.Unspecified
                ? DateTime.SpecifyKind(p.Timestamp, DateTimeKind.Utc)
                : p.Timestamp.ToUniversalTime()
        };

        private static TimeSeriesPoint FromDto(SpoolPointDto p) => new()
        {
            Measurement = string.IsNullOrWhiteSpace(p.Measurement) ? "robot_signal" : p.Measurement,
            Tags = p.Tags ?? new Dictionary<string, string>(),
            Fields = (p.Fields ?? new Dictionary<string, JsonElement>())
                .ToDictionary(kv => kv.Key, kv => FromJsonElement(kv.Value)),
            Timestamp = p.Timestamp.Kind == DateTimeKind.Unspecified
                ? DateTime.SpecifyKind(p.Timestamp, DateTimeKind.Utc)
                : p.Timestamp.ToUniversalTime()
        };

        private static JsonElement ToJsonElement(object? value)
        {
            return JsonSerializer.SerializeToElement(NormalizeField(value));
        }

        private static object NormalizeField(object? value) => value switch
        {
            null => string.Empty,
            JsonElement je => FromJsonElement(je),
            bool or byte or sbyte or short or ushort or int or uint or long or ulong or float or double or decimal or string
                => value,
            _ => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty
        };

        private static object FromJsonElement(JsonElement el) => el.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.String => el.GetString() ?? string.Empty,
            JsonValueKind.Number when el.TryGetInt64(out var l) => l,
            JsonValueKind.Number when el.TryGetDouble(out var d) => d,
            JsonValueKind.Null => string.Empty,
            _ => el.ToString()
        };

        private sealed class SpoolBatchDto
        {
            public string? DeviceName { get; set; }
            public DateTime SavedAtUtc { get; set; }
            public List<SpoolPointDto> Points { get; set; } = new();
        }

        private sealed class SpoolPointDto
        {
            public string Measurement { get; set; } = "robot_signal";
            public Dictionary<string, string> Tags { get; set; } = new();
            public Dictionary<string, JsonElement> Fields { get; set; } = new();
            public DateTime Timestamp { get; set; }
        }
    }
}
