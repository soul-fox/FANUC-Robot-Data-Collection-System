using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Threading.Channels;
using FanucDataCollector.Data;
using FanucDataCollector.Data.Entities;
using FanucDataCollector.Services.Events;
using Microsoft.EntityFrameworkCore;

namespace FanucDataCollector.Services.BigScreenNs
{
    /// <summary>
    /// 大屏产量：脉冲 +1，或过程开窗（一件一行）。旁路订阅，不影响触发规则。
    /// </summary>
    public class BigScreenProductionEngine : BackgroundService
    {
        private readonly ILogger<BigScreenProductionEngine> _logger;
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ChannelReader<object> _reader;
        private readonly ConcurrentDictionary<string, SignalEdgeState> _last = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, PendingInc> _pending = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, ActiveWin> _windows = new(StringComparer.OrdinalIgnoreCase);
        private volatile List<PulseRule> _pulse = new();
        private volatile List<CycleRule> _cycles = new();

        public BigScreenProductionEngine(
            IEventPublisher publisher,
            IServiceScopeFactory scopeFactory,
            ILogger<BigScreenProductionEngine> logger)
        {
            _scopeFactory = scopeFactory;
            _logger = logger;
            if (publisher is not InMemoryEventPublisher mem)
                throw new InvalidOperationException("BigScreenProductionEngine 需要 InMemoryEventPublisher");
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
                _logger.LogWarning(ex, "大屏产量启动关闭孤儿开窗失败，继续运行");
            }

            _ = Task.Run(() => ReloadLoopAsync(stoppingToken), stoppingToken);
            _ = Task.Run(() => FlushLoopAsync(stoppingToken), stoppingToken);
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
                        _logger.LogError(ex, "大屏产量处理信号失败");
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                // shutdown
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "大屏产量主循环异常退出（已捕获，不触发 StopHost）");
            }
        }

        private async Task ReloadLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try { await ReloadRulesAsync(ct); }
                catch (Exception ex) { _logger.LogWarning(ex, "刷新大屏产量规则失败"); }
                await Task.Delay(TimeSpan.FromSeconds(12), ct);
            }
        }

        private async Task FlushLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try { await FlushPulseAsync(ct); }
                catch (Exception ex) { _logger.LogWarning(ex, "产量脉冲累加失败"); }
                await Task.Delay(400, ct);
            }
        }

        private async Task TickLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try { await TickAsync(); }
                catch (Exception ex) { _logger.LogWarning(ex, "产量开窗定时任务失败"); }
                await Task.Delay(200, ct);
            }
        }

        private async Task ReloadRulesAsync(CancellationToken ct)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            var screens = await db.BigScreens.AsNoTracking().Where(x => x.Enable).ToListAsync(ct);
            var pulse = new List<PulseRule>();
            var cycles = new List<CycleRule>();
            foreach (var s in screens)
            {
                pulse.AddRange(ParsePulse(s));
                cycles.AddRange(ParseCycle(s));
            }
            _pulse = pulse;
            _cycles = cycles;
        }

        internal static List<PulseRule> ParsePulse(BigScreen screen)
        {
            var result = new List<PulseRule>();
            foreach (var w in EnumWidgets(screen.LayoutJson))
            {
                var type = GetStr(w, "type");
                if (!string.Equals(type, "productionTable", StringComparison.OrdinalIgnoreCase)) continue;
                var props = w.TryGetProperty("props", out var p) ? p : default;
                var binding = w.TryGetProperty("binding", out var b) ? b : default;
                var source = GetStr(props, "countSource");
                if (!string.Equals(source, "signal", StringComparison.OrdinalIgnoreCase)) continue;
                var device = GetStr(binding, "deviceName");
                var signal = GetStr(binding, "signalName");
                var station = GetStr(props, "stationCode");
                if (string.IsNullOrWhiteSpace(device) || string.IsNullOrWhiteSpace(signal) || string.IsNullOrWhiteSpace(station))
                    continue;
                var step = GetDecimal(props, "countStep", 1);
                if (step == 0) step = 1;
                result.Add(new PulseRule
                {
                    DeviceName = device,
                    SignalName = signal,
                    StationCode = station,
                    MetricKind = Or(GetStr(props, "metricKind"), "output"),
                    Edge = Or(GetStr(props, "triggerEdge"), "rising"),
                    OnValues = GetStrList(props, "onValues", new[] { "1", "true", "on", "yes" }),
                    QtyDelta = step,
                    CountOk = GetBool(props, "countOkOnPulse"),
                    DebounceMs = Math.Max(0, GetInt(props, "countDebounceMs", 80))
                });
            }
            return result;
        }

        internal static List<CycleRule> ParseCycle(BigScreen screen)
        {
            var result = new List<CycleRule>();
            foreach (var w in EnumWidgets(screen.LayoutJson))
            {
                var type = GetStr(w, "type");
                if (!string.Equals(type, "productionTable", StringComparison.OrdinalIgnoreCase)) continue;
                var id = GetStr(w, "id");
                if (string.IsNullOrWhiteSpace(id)) continue;
                var props = w.TryGetProperty("props", out var p) ? p : default;
                var binding = w.TryGetProperty("binding", out var b) ? b : default;
                var source = GetStr(props, "countSource");
                if (string.IsNullOrWhiteSpace(source)) source = "cycle";
                if (!string.Equals(source, "cycle", StringComparison.OrdinalIgnoreCase)) continue;

                var openDevice = GetStr(props, "openDeviceName");
                if (string.IsNullOrWhiteSpace(openDevice)) openDevice = GetStr(binding, "deviceName");
                var openSignal = GetStr(props, "openSignalName");
                if (string.IsNullOrWhiteSpace(openSignal)) openSignal = GetStr(binding, "signalName");
                if (string.IsNullOrWhiteSpace(openDevice) || string.IsNullOrWhiteSpace(openSignal)) continue;

                var rule = new CycleRule
                {
                    ScreenId = screen.Id.ToString(),
                    ScreenCode = screen.Code ?? "",
                    WidgetId = id,
                    StationCode = GetStr(props, "stationCode"),
                    MetricKind = Or(GetStr(props, "metricKind"), "output"),
                    OpenDevice = openDevice,
                    OpenSignal = openSignal,
                    OpenEdge = Or(GetStr(props, "openEdge"), "rising").ToLowerInvariant(),
                    OpenValues = GetStrList(props, "openValues", new[] { "1", "true", "on" }),
                    StopMode = Or(GetStr(props, "stopMode"), "sameSignal").ToLowerInvariant(),
                    StopDevice = GetStr(props, "stopDeviceName"),
                    StopSignal = GetStr(props, "stopSignalName"),
                    StopEdge = Or(GetStr(props, "stopEdge"), "falling").ToLowerInvariant(),
                    StopValues = GetStrList(props, "stopValues", new[] { "0", "false", "off" }),
                    TimeoutSeconds = GetInt(props, "timeoutSeconds", 300),
                    SampleMode = Or(GetStr(props, "sampleMode"), "lastOnClose").ToLowerInvariant(),
                    SampleIntervalMs = Math.Max(50, GetInt(props, "sampleIntervalMs", 200)),
                    DebounceMs = Math.Max(0, GetInt(props, "countDebounceMs", 80)),
                    CountStep = GetDecimal(props, "countStep", 1),
                    CountOk = GetBool(props, "countOkOnPulse"),
                    Columns = ParseColumns(props, openDevice)
                };
                if (string.IsNullOrWhiteSpace(rule.StopDevice)) rule.StopDevice = rule.OpenDevice;
                if (string.IsNullOrWhiteSpace(rule.StopSignal)) rule.StopSignal = rule.OpenSignal;
                if (rule.CountStep == 0) rule.CountStep = 1;
                // 单信号完成一件：无需关窗信号
                if (IsPulseComplete(rule.StopMode))
                {
                    rule.TimeoutSeconds = 0;
                    if (string.IsNullOrWhiteSpace(rule.SampleMode) || rule.SampleMode == "continuous")
                        rule.SampleMode = "lastOnClose";
                }
                result.Add(rule);
            }
            return result;
        }

        private static bool IsPulseComplete(string? stopMode) =>
            string.Equals(stopMode, "pulse", StringComparison.OrdinalIgnoreCase)
            || string.Equals(stopMode, "single", StringComparison.OrdinalIgnoreCase)
            || string.Equals(stopMode, "edgeComplete", StringComparison.OrdinalIgnoreCase);

        private static List<ColSpec> ParseColumns(JsonElement props, string fallbackDevice)
        {
            var list = new List<ColSpec>();
            if (props.ValueKind != JsonValueKind.Object) return list;
            if (!props.TryGetProperty("productionColumns", out var arr) || arr.ValueKind != JsonValueKind.Array)
                return list;
            var idx = 0;
            foreach (var it in arr.EnumerateArray())
            {
                idx++;
                var kind = Or(GetStr(it, "kind"), "signal").ToLowerInvariant();
                var d = GetStr(it, "deviceName");
                if (string.IsNullOrWhiteSpace(d)) d = fallbackDevice;
                var id = GetStr(it, "id");
                if (string.IsNullOrWhiteSpace(id))
                    id = kind == "conditional" ? $"cond_{idx}" : $"col_{idx}";
                var col = new ColSpec
                {
                    Id = id,
                    Kind = kind,
                    Role = Or(GetStr(it, "role"), "none").ToLowerInvariant(),
                    DeviceName = d,
                    SignalName = GetStr(it, "signalName"),
                    Label = GetStr(it, "label"),
                    Alias = GetStr(it, "alias"),
                    Expression = GetStr(it, "expression"),
                    ComputeAvg = GetBool(it, "computeAvg")
                };
                if (kind == "conditional")
                    col.Cases = RecordColumnResolver.ParseCases(it, fallbackDevice);
                list.Add(col);
            }
            return list;
        }

        private async Task OnSignalAsync(SignalChangedEvent sig)
        {
            var key = Key(sig.DeviceName, sig.SignalName);
            var last = SignalEdgeTracker.Touch(_last, key, sig.Value, sig.Timestamp);

            foreach (var rule in _pulse)
            {
                if (!Match(sig.DeviceName, rule.DeviceName) || !Match(sig.SignalName, rule.SignalName)) continue;
                if (!SignalEdgeTracker.MatchEdge(rule.Edge, last, sig.Value, rule.OnValues, sig.Timestamp)) continue;
                if (rule.DebounceMs > 0 && last.LastCountAt.HasValue
                    && (sig.Timestamp - last.LastCountAt.Value).TotalMilliseconds < rule.DebounceMs)
                    continue;
                last.LastCountAt = sig.Timestamp;
                EnqueuePulse(rule);
            }

            foreach (var rule in _cycles)
            {
                if (_windows.ContainsKey(rule.RuleKey))
                {
                    if (IsPulseComplete(rule.StopMode))
                        continue; // 脉冲完成模式不应有挂起开窗；若有则等 Tick/重启清理
                    if (IsStop(rule, sig))
                        await CloseWindowAsync(rule, "signal");
                    else if (rule.SampleMode is "continuous")
                        Sample(rule, DateTime.Now);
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

        private async Task TickAsync()
        {
            var now = DateTime.Now;
            foreach (var rule in _cycles)
            {
                if (!_windows.TryGetValue(rule.RuleKey, out var win)) continue;
                // 脉冲完成模式不应挂起开窗；异常残留则立即关窗落库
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
                if (rule.SampleMode is "continuous")
                    Sample(rule, now);
            }
        }

        private bool IsStart(CycleRule rule, SignalChangedEvent sig)
        {
            if (!Match(sig.DeviceName, rule.OpenDevice) || !Match(sig.SignalName, rule.OpenSignal)) return false;
            var last = GetLast(rule.OpenDevice, rule.OpenSignal);
            return SignalEdgeTracker.MatchEdge(rule.OpenEdge, last, sig.Value, rule.OpenValues, sig.Timestamp);
        }

        private bool IsStop(CycleRule rule, SignalChangedEvent sig)
        {
            var device = string.Equals(rule.StopMode, "dedicated", StringComparison.OrdinalIgnoreCase)
                ? rule.StopDevice : rule.OpenDevice;
            var name = string.Equals(rule.StopMode, "dedicated", StringComparison.OrdinalIgnoreCase)
                ? rule.StopSignal : rule.OpenSignal;
            if (!Match(sig.DeviceName, device) || !Match(sig.SignalName, name)) return false;
            var last = GetLast(device, name);
            var same = !string.Equals(rule.StopMode, "dedicated", StringComparison.OrdinalIgnoreCase);
            var edge = same
                ? (string.IsNullOrWhiteSpace(rule.StopEdge) ? "falling" : rule.StopEdge)
                : rule.StopEdge;
            var values = same
                ? (rule.StopValues.Count > 0 ? rule.StopValues : new List<string> { "0", "false", "off" })
                : rule.StopValues;
            if (string.Equals(edge, "falling", StringComparison.OrdinalIgnoreCase) && same)
                return SignalEdgeTracker.MatchEdge("falling", last, sig.Value, rule.OpenValues, sig.Timestamp);
            return SignalEdgeTracker.MatchEdge(edge, last, sig.Value, values, sig.Timestamp);
        }

        private void Sample(CycleRule rule, DateTime now)
        {
            if (!_windows.TryGetValue(rule.RuleKey, out var win)) return;
            if (win.LastSampleAt.HasValue
                && rule.SampleMode is "continuous"
                && (now - win.LastSampleAt.Value).TotalMilliseconds < rule.SampleIntervalMs)
                return;

            void Capture(string device, string signal)
            {
                if (string.IsNullOrWhiteSpace(device) || string.IsNullOrWhiteSpace(signal)) return;
                if (!_last.TryGetValue(Key(device, signal), out var lv)) return;
                var raw = Convert.ToString(lv.Value) ?? "";
                var num = TryNum(raw);
                var k = $"{device}/{signal}";
                win.Last[k] = raw;
                if (num.HasValue)
                {
                    if (!win.Sum.TryGetValue(k, out var acc)) acc = (0, 0);
                    win.Sum[k] = (acc.sum + num.Value, acc.n + 1);
                }
            }

            foreach (var col in rule.Columns)
            {
                if (col.Kind is "signal" or "producttype" or "qty")
                {
                    Capture(col.DeviceName, col.SignalName);
                    continue;
                }
                if (col.Kind is not "conditional") continue;
                foreach (var c in col.Cases)
                {
                    foreach (var w in c.When)
                        Capture(
                            string.IsNullOrWhiteSpace(w.DeviceName) ? rule.OpenDevice : w.DeviceName,
                            w.SignalName);
                    var then = c.Then;
                    if (then != null && string.Equals(then.Type, "signal", StringComparison.OrdinalIgnoreCase))
                        Capture(
                            string.IsNullOrWhiteSpace(then.DeviceName) ? rule.OpenDevice : then.DeviceName,
                            then.SignalName ?? "");
                }
            }

            // 条件列：按当前快照解析，写入 col:{id}
            foreach (var col in rule.Columns.Where(c => c.Kind == "conditional"))
            {
                var text = RecordColumnResolver.Resolve(col.ToRecordSpec(), win.Last);
                if (text == null) continue;
                win.Last[RecordColumnResolver.ColKey(col.Id)] = text;
                win.Last[ColKey(col)] = text;
            }

            win.SampleCount++;
            win.LastSampleAt = now;
        }

        private async Task OpenWindowAsync(CycleRule rule, DateTime at)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            var entity = new BigScreenProductionCycle
            {
                ScreenId = rule.ScreenId,
                ScreenCode = rule.ScreenCode,
                WidgetId = rule.WidgetId,
                StationCode = rule.StationCode,
                Status = "open",
                StartAt = at,
                CreatedAt = DateTime.UtcNow
            };
            db.BigScreenProductionCycles.Add(entity);
            await db.SaveChangesAsync();
            var win = new ActiveWin { CycleId = entity.Id, StartAt = at, Rule = rule };
            _windows[rule.RuleKey] = win;
            Sample(rule, at);
        }

        private async Task CloseWindowAsync(CycleRule rule, string reason)
        {
            if (!_windows.TryRemove(rule.RuleKey, out var win)) return;
            var end = DateTime.Now;
            Sample(rule, end);
            var durationMs = Math.Max(0, (int)(end - win.StartAt).TotalMilliseconds);
            var cycleSec = Math.Round(durationMs / 1000.0, 3);
            var last = new Dictionary<string, string>(win.Last, StringComparer.OrdinalIgnoreCase);
            var avg = win.Sum.ToDictionary(kv => kv.Key, kv => kv.Value.n > 0 ? kv.Value.sum / kv.Value.n : 0d, StringComparer.OrdinalIgnoreCase);
            var computed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var nums = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            nums["cycle"] = cycleSec;
            nums["duration"] = cycleSec;

            string productType = "";
            decimal qty = rule.CountStep;
            decimal? okQty = rule.CountOk ? rule.CountStep : null;

            foreach (var col in rule.Columns)
            {
                var alias = string.IsNullOrWhiteSpace(col.Alias) ? col.Id : col.Alias;
                if (string.IsNullOrWhiteSpace(alias)) alias = col.Label;
                var kind = col.Kind;
                if (kind is "cycletime")
                {
                    computed[ColKey(col)] = cycleSec.ToString(CultureInfo.InvariantCulture);
                    if (!string.IsNullOrWhiteSpace(alias)) nums[alias] = cycleSec;
                    if (col.Role is "cycle") { /* already cycleSec */ }
                    continue;
                }
                if (kind is "qty")
                {
                    var q = qty;
                    var k = SigKey(col);
                    if (col.ComputeAvg && avg.TryGetValue(k, out var av)) q = (decimal)av;
                    else if (last.TryGetValue(k, out var raw) && decimal.TryParse(raw, NumberStyles.Any, CultureInfo.InvariantCulture, out var n))
                        q = n;
                    qty = q;
                    computed[ColKey(col)] = qty.ToString(CultureInfo.InvariantCulture);
                    if (!string.IsNullOrWhiteSpace(alias)) nums[alias] = (double)qty;
                    continue;
                }
                if (kind is "formula")
                {
                    var v = BigScreenFormulaEval.Evaluate(col.Expression, nums);
                    if (v.HasValue)
                    {
                        computed[ColKey(col)] = v.Value.ToString(CultureInfo.InvariantCulture);
                        if (!string.IsNullOrWhiteSpace(alias)) nums[alias] = v.Value;
                        if (col.Role is "qty") qty = (decimal)v.Value;
                        if (col.Role is "ok") okQty = (decimal)v.Value;
                        if (col.Role is "cycle") cycleSec = v.Value;
                    }
                    continue;
                }
                if (kind is "conditional")
                {
                    var resolved = RecordColumnResolver.Resolve(col.ToRecordSpec(), last)
                                   ?? (last.TryGetValue(RecordColumnResolver.ColKey(col.Id), out var cached) ? cached : null);
                    if (resolved == null) continue;
                    var ck = ColKey(col);
                    computed[ck] = resolved;
                    computed[RecordColumnResolver.ColKey(col.Id)] = resolved;
                    last[RecordColumnResolver.ColKey(col.Id)] = resolved;
                    if (!string.IsNullOrWhiteSpace(alias) && TryNum(resolved) is double cn)
                        nums[alias] = cn;
                    if (col.Role is "producttype")
                        productType = resolved;
                    if (col.Role is "qty" && TryNum(resolved) is double cqn)
                        qty = (decimal)cqn;
                    if (col.Role is "ok" && TryNum(resolved) is double cok)
                        okQty = (decimal)cok;
                    continue;
                }
                if (kind is "opendatetime" or "opendate" or "opentime") continue;

                var sk = SigKey(col);
                string? rawVal = null;
                if (col.ComputeAvg && avg.TryGetValue(sk, out var a))
                    rawVal = a.ToString(CultureInfo.InvariantCulture);
                else if (last.TryGetValue(sk, out var lv))
                    rawVal = lv;
                if (rawVal != null && !string.IsNullOrWhiteSpace(alias) && TryNum(rawVal) is double nn)
                    nums[alias] = nn;
                if (col.Role is "producttype" || kind is "producttype")
                    productType = rawVal ?? "";
                if (col.Role is "qty" && TryNum(rawVal) is double qn)
                    qty = (decimal)qn;
                if (col.Role is "ok" && TryNum(rawVal) is double ok)
                    okQty = (decimal)ok;
            }

            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            var entity = await db.BigScreenProductionCycles.FirstOrDefaultAsync(x => x.Id == win.CycleId);
            if (entity != null)
            {
                entity.Status = "closed";
                entity.EndAt = end;
                entity.DurationMs = durationMs;
                entity.CloseReason = reason;
                entity.ProductType = productType ?? "";
                entity.Qty = qty;
                entity.OkQty = okQty;
                entity.CycleSec = (decimal)cycleSec;
                entity.LastJson = JsonSerializer.Serialize(last);
                entity.AvgJson = JsonSerializer.Serialize(avg);
                entity.ComputedJson = JsonSerializer.Serialize(computed);
                entity.SampleCount = win.SampleCount;
                await db.SaveChangesAsync();
            }

            if (!string.IsNullOrWhiteSpace(rule.StationCode))
            {
                var stats = scope.ServiceProvider.GetRequiredService<IProductionStatService>();
                try
                {
                    await stats.IncrementAsync(new IncrementProductionStatRequest
                    {
                        StationCode = rule.StationCode,
                        MetricKind = rule.MetricKind,
                        ProductType = productType,
                        QtyDelta = qty,
                        OkQtyDelta = okQty,
                        CycleSec = (decimal)cycleSec
                    });
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "产量日汇总累加失败");
                }
            }

            _logger.LogInformation("大屏产量关窗 Widget={W} Product={P} Qty={Q} Cycle={C}s Reason={R}",
                rule.WidgetId, productType, qty, cycleSec, reason);
        }

        private void EnqueuePulse(PulseRule rule)
        {
            var day = DateTime.Today.ToString("yyyy-MM-dd");
            var key = $"{rule.StationCode}|{rule.MetricKind}||{day}";
            _pending.AddOrUpdate(key,
                _ => new PendingInc
                {
                    StationCode = rule.StationCode,
                    MetricKind = rule.MetricKind,
                    QtyDelta = rule.QtyDelta,
                    OkQtyDelta = rule.CountOk ? rule.QtyDelta : null
                },
                (_, cur) =>
                {
                    cur.QtyDelta += rule.QtyDelta;
                    if (rule.CountOk)
                        cur.OkQtyDelta = (cur.OkQtyDelta ?? 0) + rule.QtyDelta;
                    return cur;
                });
        }

        private async Task FlushPulseAsync(CancellationToken ct)
        {
            if (_pending.IsEmpty) return;
            var batch = new List<PendingInc>();
            foreach (var kv in _pending)
            {
                if (_pending.TryRemove(kv.Key, out var inc))
                    batch.Add(inc);
            }
            if (batch.Count == 0) return;
            using var scope = _scopeFactory.CreateScope();
            var stats = scope.ServiceProvider.GetRequiredService<IProductionStatService>();
            foreach (var inc in batch)
            {
                try
                {
                    await stats.IncrementAsync(new IncrementProductionStatRequest
                    {
                        StationCode = inc.StationCode,
                        MetricKind = inc.MetricKind,
                        QtyDelta = inc.QtyDelta,
                        OkQtyDelta = inc.OkQtyDelta
                    }, ct);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "产量脉冲累加失败 Station={S}", inc.StationCode);
                }
            }
        }

        private async Task CloseOrphansAsync(CancellationToken ct)
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
                var opens = await db.BigScreenProductionCycles.Where(x => x.Status == "open").ToListAsync(ct);
                foreach (var s in opens)
                {
                    s.Status = "closed";
                    s.EndAt = DateTime.Now;
                    s.CloseReason = "restart";
                    s.DurationMs = Math.Max(0, (int)((s.EndAt.Value - s.StartAt).TotalMilliseconds));
                    s.CycleSec = Math.Round(s.DurationMs / 1000m, 3);
                }
                if (opens.Count > 0) await db.SaveChangesAsync(ct);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "关闭未结束产量开窗失败（可能尚未建表）");
            }
        }

        private SignalEdgeState? GetLast(string device, string signal)
        {
            _last.TryGetValue(Key(device, signal), out var v);
            return v;
        }

        private static IEnumerable<JsonElement> EnumWidgets(string? json)
        {
            if (string.IsNullOrWhiteSpace(json)) yield break;
            JsonDocument? doc = null;
            try { doc = JsonDocument.Parse(json); }
            catch { yield break; }
            using (doc)
            {
                if (!doc.RootElement.TryGetProperty("widgets", out var widgets) || widgets.ValueKind != JsonValueKind.Array)
                    yield break;
                foreach (var w in widgets.EnumerateArray())
                    yield return w.Clone();
            }
        }

        private static string Key(string d, string s) => $"{d}\u001f{s}";
        private static string SigKey(ColSpec c) => $"{c.DeviceName}/{c.SignalName}";
        private static string ColKey(ColSpec c) => string.IsNullOrWhiteSpace(c.Id) ? (string.IsNullOrWhiteSpace(c.Alias) ? c.Label : c.Alias) : c.Id;
        private static bool Match(string a, string b) => string.Equals(a?.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase);
        private static string Or(string v, string d) => string.IsNullOrWhiteSpace(v) ? d : v;
        private static double? TryNum(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            var s = raw.Trim();
            if (s.Equals("true", StringComparison.OrdinalIgnoreCase) || s.Equals("on", StringComparison.OrdinalIgnoreCase)) return 1;
            if (s.Equals("false", StringComparison.OrdinalIgnoreCase) || s.Equals("off", StringComparison.OrdinalIgnoreCase)) return 0;
            return double.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out var n) ? n : null;
        }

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
            return int.TryParse(v.ToString(), out var p) ? p : fallback;
        }

        private static decimal GetDecimal(JsonElement el, string name, decimal fallback)
        {
            if (el.ValueKind != JsonValueKind.Object) return fallback;
            if (!el.TryGetProperty(name, out var v)) return fallback;
            if (v.ValueKind == JsonValueKind.Number && v.TryGetDecimal(out var n)) return n;
            return decimal.TryParse(v.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var p) ? p : fallback;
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

        internal sealed class PulseRule
        {
            public string DeviceName { get; set; } = "";
            public string SignalName { get; set; } = "";
            public string StationCode { get; set; } = "";
            public string MetricKind { get; set; } = "output";
            public string Edge { get; set; } = "rising";
            public List<string> OnValues { get; set; } = new();
            public decimal QtyDelta { get; set; } = 1;
            public bool CountOk { get; set; }
            public int DebounceMs { get; set; }
        }

        internal sealed class CycleRule
        {
            public string ScreenId { get; set; } = "";
            public string ScreenCode { get; set; } = "";
            public string WidgetId { get; set; } = "";
            public string StationCode { get; set; } = "";
            public string MetricKind { get; set; } = "output";
            public string OpenDevice { get; set; } = "";
            public string OpenSignal { get; set; } = "";
            public string OpenEdge { get; set; } = "rising";
            public List<string> OpenValues { get; set; } = new();
            public string StopMode { get; set; } = "sameSignal";
            public string StopDevice { get; set; } = "";
            public string StopSignal { get; set; } = "";
            public string StopEdge { get; set; } = "falling";
            public List<string> StopValues { get; set; } = new();
            public int TimeoutSeconds { get; set; } = 300;
            public string SampleMode { get; set; } = "lastOnClose";
            public int SampleIntervalMs { get; set; } = 200;
            /// <summary>单信号完成一件时的防抖（ms）</summary>
            public int DebounceMs { get; set; }
            public decimal CountStep { get; set; } = 1;
            public bool CountOk { get; set; }
            public List<ColSpec> Columns { get; set; } = new();
            public string RuleKey => $"{ScreenId}:{WidgetId}";
        }

        internal sealed class ColSpec
        {
            public string Id { get; set; } = "";
            public string Kind { get; set; } = "signal";
            public string Role { get; set; } = "none";
            public string DeviceName { get; set; } = "";
            public string SignalName { get; set; } = "";
            public string Label { get; set; } = "";
            public string Alias { get; set; } = "";
            public string Expression { get; set; } = "";
            public bool ComputeAvg { get; set; }
            public List<RecordColumnCaseSpec> Cases { get; set; } = new();

            public BigScreenRecordColumnSpec ToRecordSpec() => new()
            {
                Id = Id,
                Kind = Kind,
                DeviceName = DeviceName,
                SignalName = SignalName,
                Label = Label,
                ComputeAvg = ComputeAvg,
                Cases = Cases ?? new List<RecordColumnCaseSpec>()
            };
        }

        private sealed class ActiveWin
        {
            public long CycleId { get; set; }
            public DateTime StartAt { get; set; }
            public DateTime? LastSampleAt { get; set; }
            public int SampleCount { get; set; }
            public CycleRule Rule { get; set; } = new();
            public Dictionary<string, string> Last { get; } = new(StringComparer.OrdinalIgnoreCase);
            public Dictionary<string, (double sum, int n)> Sum { get; } = new(StringComparer.OrdinalIgnoreCase);
        }

        private sealed class PendingInc
        {
            public string StationCode { get; set; } = "";
            public string MetricKind { get; set; } = "output";
            public decimal QtyDelta { get; set; }
            public decimal? OkQtyDelta { get; set; }
        }
    }
}
