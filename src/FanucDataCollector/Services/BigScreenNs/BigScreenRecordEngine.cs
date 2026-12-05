using System.Collections.Concurrent;
using System.Text.Json;
using System.Threading.Channels;
using FanucDataCollector.Data;
using FanucDataCollector.Data.Entities;
using FanucDataCollector.Services.Events;
using Microsoft.EntityFrameworkCore;

namespace FanucDataCollector.Services.BigScreenNs
{
    /// <summary>
    /// 大屏过程记录：按控件配置开窗/采样/关窗。旁路订阅信号事件，不影响触发规则。
    /// </summary>
    public class BigScreenRecordEngine : BackgroundService
    {
        private const int MaxSamplesPerSession = 8000;

        private readonly ILogger<BigScreenRecordEngine> _logger;
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ChannelReader<object> _reader;
        private readonly ConcurrentDictionary<string, SignalEdgeState> _last = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, ActiveWindow> _windows = new(StringComparer.OrdinalIgnoreCase);
        private volatile List<BigScreenRecordRule> _rules = new();

        public BigScreenRecordEngine(
            IEventPublisher publisher,
            IServiceScopeFactory scopeFactory,
            ILogger<BigScreenRecordEngine> logger)
        {
            _scopeFactory = scopeFactory;
            _logger = logger;
            if (publisher is not InMemoryEventPublisher mem)
                throw new InvalidOperationException("BigScreenRecordEngine 需要 InMemoryEventPublisher");
            _reader = mem.SubscribeExtra();
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            // 启动段与循环内均吞异常，避免 StopHost 因开机 DB 抖动整站退出
            try
            {
                await CloseOrphansAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "大屏过程记录启动关闭孤儿会话失败，继续运行");
            }

            _ = Task.Run(() => ReloadLoopAsync(stoppingToken), stoppingToken);
            _ = Task.Run(() => TickLoopAsync(stoppingToken), stoppingToken);

            try
            {
                await foreach (var ev in _reader.ReadAllAsync(stoppingToken))
                {
                    try
                    {
                        if (ev is SignalChangedEvent sig)
                            await OnSignalAsync(sig);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "大屏过程记录处理信号失败");
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                // shutdown
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "大屏过程记录主循环异常退出（已捕获，不触发 StopHost）");
            }
        }

        private async Task ReloadLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try { await ReloadRulesAsync(ct); }
                catch (Exception ex) { _logger.LogWarning(ex, "刷新大屏过程记录规则失败"); }
                await Task.Delay(TimeSpan.FromSeconds(12), ct);
            }
        }

        private async Task TickLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try { await TickAsync(); }
                catch (Exception ex) { _logger.LogWarning(ex, "大屏过程记录定时任务失败"); }
                await Task.Delay(200, ct);
            }
        }

        private async Task ReloadRulesAsync(CancellationToken ct)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            var list = new List<BigScreenRecordRule>();
            var screens = await db.BigScreens.AsNoTracking().Where(x => x.Enable).ToListAsync(ct);
            foreach (var s in screens)
            {
                list.AddRange(ParseRules(s));
            }
            var consoles = await db.SubFrontends.AsNoTracking().Where(x => x.Enable).ToListAsync(ct);
            foreach (var c in consoles)
            {
                list.AddRange(ParseSubFrontendRules(c));
            }
            _rules = list;
        }

        internal static List<BigScreenRecordRule> ParseRules(BigScreen screen)
        {
            var result = new List<BigScreenRecordRule>();
            if (string.IsNullOrWhiteSpace(screen.LayoutJson)) return result;
            try
            {
                using var doc = JsonDocument.Parse(screen.LayoutJson);
                if (!doc.RootElement.TryGetProperty("widgets", out var widgets) || widgets.ValueKind != JsonValueKind.Array)
                    return result;
                foreach (var w in widgets.EnumerateArray())
                {
                    var type = GetStr(w, "type");
                    if (!string.Equals(type, "recordTable", StringComparison.OrdinalIgnoreCase)) continue;
                    var id = GetStr(w, "id");
                    if (string.IsNullOrWhiteSpace(id)) continue;
                    var props = w.TryGetProperty("props", out var p) ? p : default;
                    var binding = w.TryGetProperty("binding", out var b) ? b : default;
                    var openDevice = GetStr(props, "openDeviceName");
                    if (string.IsNullOrWhiteSpace(openDevice)) openDevice = GetStr(binding, "deviceName");
                    var openSignal = GetStr(props, "openSignalName");
                    if (string.IsNullOrWhiteSpace(openSignal)) openSignal = GetStr(binding, "signalName");
                    if (string.IsNullOrWhiteSpace(openDevice) || string.IsNullOrWhiteSpace(openSignal)) continue;

                    var rule = new BigScreenRecordRule
                    {
                        ScreenId = screen.Id.ToString(),
                        ScreenCode = screen.Code ?? "",
                        WidgetId = id,
                        OpenDevice = openDevice,
                        OpenSignal = openSignal,
                        OpenEdge = (GetStr(props, "openEdge") ?? "rising").ToLowerInvariant(),
                        OpenValues = GetStrList(props, "openValues", new[] { "1", "true", "on" }),
                        StopMode = (GetStr(props, "stopMode") ?? "sameSignal").ToLowerInvariant(),
                        StopDevice = GetStr(props, "stopDeviceName"),
                        StopSignal = GetStr(props, "stopSignalName"),
                        StopEdge = (GetStr(props, "stopEdge") ?? "falling").ToLowerInvariant(),
                        StopValues = GetStrList(props, "stopValues", new[] { "0", "false", "off" }),
                        TimeoutSeconds = GetInt(props, "timeoutSeconds", 300),
                        SampleMode = (GetStr(props, "sampleMode") ?? "continuous").ToLowerInvariant(),
                        SampleDelayMs = Math.Max(0, GetInt(props, "sampleDelayMs", 0)),
                        SampleIntervalMs = Math.Max(50, GetInt(props, "sampleIntervalMs", 200)),
                        DebounceMs = Math.Max(0, GetInt(props, "countDebounceMs", 80))
                    };
                    if (string.IsNullOrWhiteSpace(rule.StopDevice)) rule.StopDevice = rule.OpenDevice;
                    if (string.IsNullOrWhiteSpace(rule.StopSignal)) rule.StopSignal = rule.OpenSignal;
                    if (IsPulseComplete(rule.StopMode))
                    {
                        rule.TimeoutSeconds = 0;
                        // 脉冲完成：开窗瞬间采一帧即可，避免等连续采样
                        if (string.IsNullOrWhiteSpace(rule.SampleMode)
                            || string.Equals(rule.SampleMode, "continuous", StringComparison.OrdinalIgnoreCase))
                        {
                            rule.SampleMode = "delayedOnce";
                            rule.SampleDelayMs = 0;
                        }
                    }
                    var columns = RecordColumnResolver.ParseColumns(props, rule.OpenDevice);
                    rule.ConditionalColumns = RecordColumnResolver.ConditionalOnly(columns);
                    rule.ServerDateTimeColumns = RecordColumnResolver.ServerDateTimeOnly(columns);
                    rule.RecordSignals = RecordColumnResolver.CollectSampleTargets(columns, rule.OpenDevice);
                    result.Add(rule);
                }
            }
            catch
            {
                // 布局 JSON 不合法时跳过该屏
            }
            return result;
        }

        /// <summary>
        /// 子前端过程记录：ScreenId=sf:{code}，控件字段在 widget 根上（非大屏 props/binding）。
        /// </summary>
        internal static List<BigScreenRecordRule> ParseSubFrontendRules(SubFrontend console)
        {
            var result = new List<BigScreenRecordRule>();
            if (string.IsNullOrWhiteSpace(console.LayoutJson) || string.IsNullOrWhiteSpace(console.Code))
                return result;
            try
            {
                using var doc = JsonDocument.Parse(console.LayoutJson);
                var screenId = $"sf:{console.Code.Trim()}";
                var screenCode = console.Code.Trim();
                foreach (var w in EnumerateSubFrontendWidgets(doc.RootElement))
                {
                    var type = GetStr(w, "type");
                    if (!string.Equals(type, "processRecord", StringComparison.OrdinalIgnoreCase)) continue;
                    var id = GetStr(w, "id");
                    if (string.IsNullOrWhiteSpace(id)) continue;
                    // 字段直接在控件根；兼容误写在 props 下
                    var props = w.TryGetProperty("props", out var p) && p.ValueKind == JsonValueKind.Object ? p : w;
                    var openDevice = GetStr(props, "deviceName");
                    if (string.IsNullOrWhiteSpace(openDevice)) openDevice = GetStr(props, "openDeviceName");
                    var openSignal = GetStr(props, "signalName");
                    if (string.IsNullOrWhiteSpace(openSignal)) openSignal = GetStr(props, "openSignalName");
                    if (string.IsNullOrWhiteSpace(openDevice) || string.IsNullOrWhiteSpace(openSignal)) continue;

                    var rule = new BigScreenRecordRule
                    {
                        ScreenId = screenId,
                        ScreenCode = screenCode,
                        WidgetId = id,
                        OpenDevice = openDevice,
                        OpenSignal = openSignal,
                        OpenEdge = (GetStr(props, "openEdge") ?? "rising").ToLowerInvariant(),
                        OpenValues = GetStrList(props, "openValues", new[] { "1", "true", "on" }),
                        StopMode = (GetStr(props, "stopMode") ?? "sameSignal").ToLowerInvariant(),
                        StopDevice = GetStr(props, "stopDeviceName"),
                        StopSignal = GetStr(props, "stopSignalName"),
                        StopEdge = (GetStr(props, "stopEdge") ?? "falling").ToLowerInvariant(),
                        StopValues = GetStrList(props, "stopValues", new[] { "0", "false", "off" }),
                        TimeoutSeconds = GetInt(props, "timeoutSeconds", 300),
                        SampleMode = (GetStr(props, "sampleMode") ?? "continuous").ToLowerInvariant(),
                        SampleDelayMs = Math.Max(0, GetInt(props, "sampleDelayMs", 0)),
                        SampleIntervalMs = Math.Max(50, GetInt(props, "sampleIntervalMs", 200)),
                        DebounceMs = Math.Max(0, GetInt(props, "countDebounceMs", 80))
                    };
                    if (string.IsNullOrWhiteSpace(rule.StopDevice)) rule.StopDevice = rule.OpenDevice;
                    if (string.IsNullOrWhiteSpace(rule.StopSignal)) rule.StopSignal = rule.OpenSignal;
                    if (IsPulseComplete(rule.StopMode))
                    {
                        rule.TimeoutSeconds = 0;
                        if (string.IsNullOrWhiteSpace(rule.SampleMode)
                            || string.Equals(rule.SampleMode, "continuous", StringComparison.OrdinalIgnoreCase))
                        {
                            rule.SampleMode = "delayedOnce";
                            rule.SampleDelayMs = 0;
                        }
                    }
                    var columns = RecordColumnResolver.ParseColumns(props, rule.OpenDevice);
                    rule.ConditionalColumns = RecordColumnResolver.ConditionalOnly(columns);
                    rule.ServerDateTimeColumns = RecordColumnResolver.ServerDateTimeOnly(columns);
                    rule.RecordSignals = RecordColumnResolver.CollectSampleTargets(columns, rule.OpenDevice);
                    result.Add(rule);
                }
            }
            catch
            {
                // 布局 JSON 不合法时跳过
            }
            return result;
        }

        internal static IEnumerable<JsonElement> EnumerateSubFrontendWidgets(JsonElement root)
        {
            if (root.ValueKind != JsonValueKind.Object) yield break;
            if (!root.TryGetProperty("pages", out var pages) || pages.ValueKind != JsonValueKind.Array)
                yield break;
            foreach (var page in pages.EnumerateArray())
            {
                foreach (var w in EnumeratePageWidgets(page))
                    yield return w;
            }
        }

        private static IEnumerable<JsonElement> EnumeratePageWidgets(JsonElement page)
        {
            if (page.ValueKind != JsonValueKind.Object) yield break;
            if (page.TryGetProperty("widgets", out var widgets) && widgets.ValueKind == JsonValueKind.Array)
            {
                foreach (var w in widgets.EnumerateArray())
                    yield return w;
            }
            if (page.TryGetProperty("children", out var children) && children.ValueKind == JsonValueKind.Array)
            {
                foreach (var child in children.EnumerateArray())
                {
                    foreach (var w in EnumeratePageWidgets(child))
                        yield return w;
                }
            }
        }

        private async Task OnSignalAsync(SignalChangedEvent sig)
        {
            var key = Key(sig.DeviceName, sig.SignalName);
            SignalEdgeTracker.Touch(_last, key, sig.Value, sig.Timestamp);

            var rules = _rules;
            foreach (var rule in rules)
            {
                if (_windows.ContainsKey(rule.RuleKey))
                {
                    if (IsPulseComplete(rule.StopMode))
                        continue;
                    if (IsStop(rule, sig))
                        await CloseWindowAsync(rule, "signal");
                    else if (string.Equals(rule.SampleMode, "continuous", StringComparison.OrdinalIgnoreCase))
                        MaybeSampleContinuous(rule, sig.Timestamp);
                }
                else if (IsStart(rule, sig))
                {
                    if (IsPulseComplete(rule.StopMode) && rule.DebounceMs > 0)
                    {
                        var openLast = GetLast(rule.OpenDevice, rule.OpenSignal);
                        if (openLast?.LastCountAt is DateTime lastAt
                            && (sig.Timestamp - lastAt).TotalMilliseconds < rule.DebounceMs)
                            continue;
                        if (openLast != null) openLast.LastCountAt = sig.Timestamp;
                    }
                    await OpenWindowAsync(rule, sig.Timestamp);
                    if (IsPulseComplete(rule.StopMode))
                        await CloseWindowAsync(rule, "pulse");
                }
            }
        }

        private static bool IsPulseComplete(string? stopMode) =>
            string.Equals(stopMode, "pulse", StringComparison.OrdinalIgnoreCase)
            || string.Equals(stopMode, "single", StringComparison.OrdinalIgnoreCase)
            || string.Equals(stopMode, "edgeComplete", StringComparison.OrdinalIgnoreCase);

        private async Task TickAsync()
        {
            var now = DateTime.UtcNow;
            foreach (var rule in _rules)
            {
                if (!_windows.TryGetValue(rule.RuleKey, out var win)) continue;

                if (IsPulseComplete(rule.StopMode))
                {
                    await CloseWindowAsync(rule, "pulse");
                    continue;
                }

                if (rule.TimeoutSeconds > 0 && (now - win.StartAt).TotalSeconds >= rule.TimeoutSeconds)
                {
                    await CloseWindowAsync(rule, "timeout");
                    continue;
                }

                if (string.Equals(rule.SampleMode, "delayedOnce", StringComparison.OrdinalIgnoreCase)
                    && !win.OnceTaken
                    && (now - win.StartAt).TotalMilliseconds >= rule.SampleDelayMs)
                {
                    TakeSnapshot(rule, win, now);
                    win.OnceTaken = true;
                    await FlushSamplesAsync(win, force: true);
                }
                else if (string.Equals(rule.SampleMode, "continuous", StringComparison.OrdinalIgnoreCase))
                {
                    MaybeSampleContinuous(rule, now);
                    if (win.Pending.Count >= 40)
                        await FlushSamplesAsync(win, force: false);
                }
            }
        }

        private bool IsStart(BigScreenRecordRule rule, SignalChangedEvent sig)
        {
            if (!Match(sig.DeviceName, rule.OpenDevice) || !Match(sig.SignalName, rule.OpenSignal))
                return false;
            var last = GetLast(rule.OpenDevice, rule.OpenSignal);
            return SignalEdgeTracker.MatchEdge(rule.OpenEdge, last, sig.Value, rule.OpenValues, sig.Timestamp);
        }

        private bool IsStop(BigScreenRecordRule rule, SignalChangedEvent sig)
        {
            var device = string.Equals(rule.StopMode, "dedicated", StringComparison.OrdinalIgnoreCase)
                ? rule.StopDevice : rule.OpenDevice;
            var name = string.Equals(rule.StopMode, "dedicated", StringComparison.OrdinalIgnoreCase)
                ? rule.StopSignal : rule.OpenSignal;
            if (!Match(sig.DeviceName, device) || !Match(sig.SignalName, name))
                return false;
            var last = GetLast(device, name);
            var same = !string.Equals(rule.StopMode, "dedicated", StringComparison.OrdinalIgnoreCase);
            var edge = same
                ? (string.IsNullOrWhiteSpace(rule.StopEdge) ? "valueequals" : rule.StopEdge)
                : rule.StopEdge;
            var values = same
                ? (rule.StopValues.Count > 0 ? rule.StopValues : new List<string> { "0", "false", "off" })
                : rule.StopValues;
            if (string.Equals(edge, "falling", StringComparison.OrdinalIgnoreCase) && same)
                return SignalEdgeTracker.MatchEdge("falling", last, sig.Value, rule.OpenValues, sig.Timestamp);
            return SignalEdgeTracker.MatchEdge(edge, last, sig.Value, values, sig.Timestamp);
        }

        private SignalEdgeState? GetLast(string device, string signal)
        {
            _last.TryGetValue(Key(device, signal), out var v);
            return v;
        }

        private async Task OpenWindowAsync(BigScreenRecordRule rule, DateTime at)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            var entity = new BigScreenRecordSession
            {
                ScreenId = rule.ScreenId,
                ScreenCode = rule.ScreenCode,
                WidgetId = rule.WidgetId,
                Status = "open",
                StartAt = at,
                SampleMode = rule.SampleMode,
                SampleDelayMs = rule.SampleDelayMs,
                CreatedAt = DateTime.UtcNow
            };
            db.BigScreenRecordSessions.Add(entity);
            await db.SaveChangesAsync();

            var win = new ActiveWindow
            {
                SessionId = entity.Id,
                StartAt = at,
                Rule = rule
            };
            StampServerDateTimeColumns(rule, win);
            entity.LastJson = JsonSerializer.Serialize(win.Last);
            await db.SaveChangesAsync();
            _windows[rule.RuleKey] = win;
            _logger.LogInformation("大屏过程记录开窗 Screen={Screen} Widget={Widget} Session={Id}",
                rule.ScreenId, rule.WidgetId, entity.Id);
        }

        private static void StampServerDateTimeColumns(BigScreenRecordRule rule, ActiveWindow win, DateTime? at = null)
        {
            if (rule.ServerDateTimeColumns == null || rule.ServerDateTimeColumns.Count == 0) return;
            var text = RecordColumnResolver.FormatServerNow(at);
            foreach (var col in rule.ServerDateTimeColumns)
            {
                var id = RecordColumnResolver.ColumnStorageId(col);
                if (string.IsNullOrWhiteSpace(id)) continue;
                win.Last[RecordColumnResolver.ColKey(id)] = text;
            }
        }

        private void MaybeSampleContinuous(BigScreenRecordRule rule, DateTime now)
        {
            if (!_windows.TryGetValue(rule.RuleKey, out var win)) return;
            if ((now - win.StartAt).TotalMilliseconds < rule.SampleDelayMs) return;
            if (win.SampleCount >= MaxSamplesPerSession) return;
            if (win.LastSampleAt.HasValue && (now - win.LastSampleAt.Value).TotalMilliseconds < rule.SampleIntervalMs)
                return;
            TakeSnapshot(rule, win, now);
        }

        private void TakeSnapshot(BigScreenRecordRule rule, ActiveWindow win, DateTime now)
        {
            var elapsed = Math.Max(0, (int)(now - win.StartAt).TotalMilliseconds);
            var targets = rule.RecordSignals.Count > 0
                ? rule.RecordSignals
                : new List<BigScreenRecordSignalSpec>
                {
                    new() { DeviceName = rule.OpenDevice, SignalName = rule.OpenSignal }
                };

            var snapshotValues = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            foreach (var spec in targets)
            {
                if (!_last.TryGetValue(Key(spec.DeviceName, spec.SignalName), out var lv)) continue;
                var raw = Convert.ToString(lv.Value);
                double? num = BigScreenRecordQueryService.TryParseNumber(raw)
                    ?? (double.TryParse(Convert.ToString(lv.Value), System.Globalization.NumberStyles.Any,
                        System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : null);
                var sample = new BigScreenRecordSample
                {
                    SessionId = win.SessionId,
                    SampledAt = now,
                    ElapsedMs = elapsed,
                    DeviceName = spec.DeviceName,
                    SignalName = spec.SignalName,
                    NumericValue = num,
                    RawValue = raw
                };
                lock (win.Pending)
                {
                    win.Pending.Add(sample);
                }
                win.SampleCount++;
                var avgKey = $"{spec.DeviceName}/{spec.SignalName}";
                if (num.HasValue)
                {
                    if (!win.Sum.TryGetValue(avgKey, out var acc)) acc = (0, 0);
                    win.Sum[avgKey] = (acc.sum + num.Value, acc.n + 1);
                }
                win.Last[avgKey] = raw ?? "";
                snapshotValues[avgKey] = raw ?? "";
            }

            // 条件列：按当前快照解析，写入 col:{id} 供会话一行展示
            foreach (var col in rule.ConditionalColumns)
            {
                var text = RecordColumnResolver.Resolve(col, snapshotValues);
                if (text == null) continue;
                win.Last[RecordColumnResolver.ColKey(col.Id)] = text;
            }

            // 服务器当前时间列：每次采样刷新为采集机本地此刻
            StampServerDateTimeColumns(rule, win);

            win.LastSampleAt = now;
        }

        private async Task CloseWindowAsync(BigScreenRecordRule rule, string reason)
        {
            if (!_windows.TryRemove(rule.RuleKey, out var win)) return;
            var end = DateTime.UtcNow;
            if (IsPulseComplete(rule.StopMode))
            {
                // 单信号完成：关窗前强制采一帧（含条件列）
                TakeSnapshot(rule, win, end);
                win.OnceTaken = true;
            }
            else if (string.Equals(rule.SampleMode, "delayedOnce", StringComparison.OrdinalIgnoreCase) && !win.OnceTaken)
            {
                if ((end - win.StartAt).TotalMilliseconds >= rule.SampleDelayMs)
                    TakeSnapshot(rule, win, end);
            }
            else if (win.SampleCount == 0)
            {
                TakeSnapshot(rule, win, end);
            }
            await FlushSamplesAsync(win, force: true);

            var avg = win.Sum.ToDictionary(
                kv => kv.Key,
                kv => kv.Value.n > 0 ? kv.Value.sum / kv.Value.n : 0d);

            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            var entity = await db.BigScreenRecordSessions.FirstOrDefaultAsync(x => x.Id == win.SessionId);
            if (entity == null) return;
            entity.Status = "closed";
            entity.EndAt = end;
            entity.DurationMs = Math.Max(0, (int)(end - win.StartAt).TotalMilliseconds);
            entity.CloseReason = reason;
            entity.SampleCount = win.SampleCount;
            entity.AvgJson = JsonSerializer.Serialize(avg);
            entity.LastJson = JsonSerializer.Serialize(win.Last);
            await db.SaveChangesAsync();
            _logger.LogInformation("大屏过程记录关窗 Session={Id} Reason={Reason} Samples={N}",
                win.SessionId, reason, win.SampleCount);
        }

        private async Task FlushSamplesAsync(ActiveWindow win, bool force)
        {
            List<BigScreenRecordSample> batch;
            lock (win.Pending)
            {
                if (!force && win.Pending.Count < 20) return;
                if (win.Pending.Count == 0) return;
                batch = win.Pending.ToList();
                win.Pending.Clear();
            }
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            db.BigScreenRecordSamples.AddRange(batch);
            await db.SaveChangesAsync();
        }

        private async Task CloseOrphansAsync(CancellationToken ct)
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
                var opens = await db.BigScreenRecordSessions.Where(x => x.Status == "open").ToListAsync(ct);
                foreach (var s in opens)
                {
                    s.Status = "closed";
                    s.EndAt = DateTime.UtcNow;
                    s.CloseReason = "restart";
                    s.DurationMs = Math.Max(0, (int)((s.EndAt.Value - s.StartAt).TotalMilliseconds));
                }
                if (opens.Count > 0) await db.SaveChangesAsync(ct);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "关闭未结束过程记录失败（可能尚未建表）");
            }
        }

        private static string Key(string d, string s) => $"{d}\u001f{s}";
        private static bool Match(string a, string b) => string.Equals(a?.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase);

        private static string GetStr(JsonElement el, string name)
        {
            if (el.ValueKind != JsonValueKind.Object) return "";
            if (!el.TryGetProperty(name, out var v)) return "";
            return v.ValueKind == JsonValueKind.String ? (v.GetString() ?? "") : v.ToString();
        }

        private static int GetInt(JsonElement el, string name, int fallback)
        {
            if (el.ValueKind != JsonValueKind.Object) return fallback;
            if (!el.TryGetProperty(name, out var v)) return fallback;
            if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n)) return n;
            if (int.TryParse(v.ToString(), out var p)) return p;
            return fallback;
        }

        private static bool GetBool(JsonElement el, string name)
        {
            if (el.ValueKind != JsonValueKind.Object || !el.TryGetProperty(name, out var v)) return false;
            if (v.ValueKind == JsonValueKind.True) return true;
            if (v.ValueKind == JsonValueKind.False) return false;
            var s = v.ToString().Trim().ToLowerInvariant();
            return s is "true" or "1" or "yes";
        }

        private static List<string> GetStrList(JsonElement el, string name, IEnumerable<string> fallback)
        {
            if (el.ValueKind != JsonValueKind.Object || !el.TryGetProperty(name, out var v) || v.ValueKind != JsonValueKind.Array)
                return fallback.ToList();
            var list = new List<string>();
            foreach (var i in v.EnumerateArray())
            {
                var s = i.ValueKind == JsonValueKind.String ? i.GetString() : i.ToString();
                if (!string.IsNullOrWhiteSpace(s)) list.Add(s!);
            }
            return list.Count > 0 ? list : fallback.ToList();
        }

        private sealed class ActiveWindow
        {
            public long SessionId { get; set; }
            public DateTime StartAt { get; set; }
            public DateTime? LastSampleAt { get; set; }
            public bool OnceTaken { get; set; }
            public int SampleCount { get; set; }
            public BigScreenRecordRule Rule { get; set; } = new();
            public List<BigScreenRecordSample> Pending { get; } = new();
            public Dictionary<string, (double sum, int n)> Sum { get; } = new();
            public Dictionary<string, string> Last { get; } = new();
        }
    }
}
