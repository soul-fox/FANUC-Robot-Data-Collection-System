using System.Globalization;
using System.Text;
using System.Text.Json;
using FanucDataCollector.Data;
using Microsoft.EntityFrameworkCore;

namespace FanucDataCollector.Services.Events.Actions.Handlers
{
    /// <summary>
    /// 通用出站：HTTP 通知上游（完工回传等）。
    /// 优先用可视化 bodyFields 组装 JSON；否则回退 bodyTemplate。
    /// </summary>
    public class HttpNotifyUpstreamActionHandler : ITriggerActionHandler
    {
        private static readonly JsonSerializerOptions JsonOpts = new()
        {
            PropertyNamingPolicy = null,
            WriteIndented = false
        };

        private readonly IServiceScopeFactory _scopeFactory;
        private readonly IHttpClientFactory _httpClientFactory;
        private readonly HttpNotifyActionQueue _asyncQueue;
        private readonly ILogger<HttpNotifyUpstreamActionHandler> _logger;

        public HttpNotifyUpstreamActionHandler(
            IServiceScopeFactory scopeFactory,
            IHttpClientFactory httpClientFactory,
            HttpNotifyActionQueue asyncQueue,
            ILogger<HttpNotifyUpstreamActionHandler> logger)
        {
            _scopeFactory = scopeFactory;
            _httpClientFactory = httpClientFactory;
            _asyncQueue = asyncQueue;
            _logger = logger;
        }

        public string Type => "HttpNotifyUpstream";

        public async Task ExecuteAsync(TriggerActionContext context, TriggerRuleAction action, CancellationToken ct = default)
        {
            var url = ActionTemplateResolver.Resolve(action.Url, context, action)?.Trim();
            if (string.IsNullOrWhiteSpace(url)
                && action.ExtensionData != null
                && action.ExtensionData.TryGetValue("url", out var urlEl)
                && urlEl.ValueKind == JsonValueKind.String)
                url = ActionTemplateResolver.Resolve(urlEl.GetString(), context, action)?.Trim();

            if (string.IsNullOrWhiteSpace(url))
            {
                var msg = "HttpNotifyUpstream：未配置 url";
                _logger.LogWarning("【规则动作】{Msg} RuleId={RuleId}", msg, context.Rule.Id);
                if (IsInterlock(action)) throw new InvalidOperationException(msg);
                return;
            }

            var method = (action.HttpMethod
                ?? ReadExtString(action, "httpMethod")
                ?? "POST").Trim().ToUpperInvariant();
            if (method.Length == 0) method = "POST";

            // 模板解析仍在引擎线程完成，保证上下文完整；真正 HTTP 可异步
            await EnrichWorkOrderVarsAsync(context, ct);

            var bodyMode = (action.BodyMode
                ?? ReadExtString(action, "bodyMode")
                ?? "").Trim().ToLowerInvariant();
            var fields = action.BodyFields ?? ReadBodyFieldsFromExtension(action);
            string body;
            if (fields is { Count: > 0 } && bodyMode is not "template")
            {
                body = BuildBodyFromFields(fields, bodyMode, context, action);
            }
            else
            {
                var bodyTpl = action.BodyTemplate ?? ReadExtString(action, "bodyTemplate") ?? "";
                body = ActionTemplateResolver.Resolve(bodyTpl, context, action) ?? "";
            }

            var job = new HttpNotifyJob(
                RuleId: context.Rule.Id,
                DeviceName: context.DeviceName,
                Method: method,
                Url: url!,
                Body: body ?? "");

            // Interlock：必须同步等待结果，才能中断后续动作并写回 Vars
            if (IsInterlock(action))
            {
                await SendSyncAsync(job, context, action, ct).ConfigureAwait(false);
                return;
            }

            // 非互锁：独立队列发送，不阻塞事件引擎 / 其它动作
            if (await _asyncQueue.TryEnqueueAsync(job, ct).ConfigureAwait(false))
            {
                _logger.LogInformation(
                    "【规则动作】HttpNotifyUpstream 已入独立队列 RuleId={RuleId} Url={Url}",
                    context.Rule.Id, url);
                return;
            }

            // 队列满：AlarmOnly 语义下仅记日志，不拖死引擎
            _logger.LogWarning(
                "【规则动作】HttpNotifyUpstream 独立队列满，本次跳过 RuleId={RuleId} Url={Url}",
                context.Rule.Id, url);
        }

        private async Task SendSyncAsync(
            HttpNotifyJob job,
            TriggerActionContext context,
            TriggerRuleAction action,
            CancellationToken ct)
        {
            try
            {
                var client = _httpClientFactory.CreateClient("WorkIntakePull");
                using var req = new HttpRequestMessage(new HttpMethod(job.Method), job.Url);
                if (!string.IsNullOrWhiteSpace(job.Body)
                    && (job.Method == "POST" || job.Method == "PUT" || job.Method == "PATCH"))
                {
                    req.Content = new StringContent(job.Body, Encoding.UTF8, "application/json");
                }

                _logger.LogInformation(
                    "【规则动作】HttpNotifyUpstream(同步/Interlock) 发送 RuleId={RuleId} Method={Method} Url={Url} BodyLen={Len}",
                    job.RuleId, job.Method, job.Url, job.Body?.Length ?? 0);

                var resp = await client.SendAsync(req, ct);
                var respBody = await resp.Content.ReadAsStringAsync(ct);
                context.Vars["upstreamHttpStatus"] = ((int)resp.StatusCode).ToString();
                context.Vars["upstreamHttpBody"] = Truncate(respBody, 500);

                if (!resp.IsSuccessStatusCode)
                {
                    var msg =
                        $"HttpNotifyUpstream 上游返回 {(int)resp.StatusCode}: {Truncate(respBody, 200)}";
                    _logger.LogWarning("【规则动作】{Msg} RuleId={RuleId} Url={Url}", msg, job.RuleId, job.Url);
                    if (IsInterlock(action)) throw new InvalidOperationException(msg);
                    return;
                }

                _logger.LogInformation(
                    "【规则动作】HttpNotifyUpstream 成功 RuleId={RuleId} Url={Url} Status={Status}",
                    job.RuleId, job.Url, (int)resp.StatusCode);
            }
            catch (Exception ex) when (ex is not InvalidOperationException)
            {
                _logger.LogError(ex, "【规则动作】HttpNotifyUpstream 异常 RuleId={RuleId} Url={Url}",
                    job.RuleId, job.Url);
                if (IsInterlock(action)) throw new InvalidOperationException($"HttpNotifyUpstream 失败: {ex.Message}", ex);
            }
        }

        private static string BuildBodyFromFields(
            List<HttpNotifyBodyField> fields,
            string bodyMode,
            TriggerActionContext context,
            TriggerRuleAction action)
        {
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var f in fields)
            {
                var key = (f.Key ?? "").Trim();
                if (key.Length == 0) continue;
                map[key] = ResolveFieldValue(f, context, action) ?? "";
            }

            if (string.Equals(bodyMode, "batcharray", StringComparison.OrdinalIgnoreCase)
                || string.Equals(bodyMode, "batch", StringComparison.OrdinalIgnoreCase))
            {
                var payload = new Dictionary<string, object?>
                {
                    ["totalNum"] = 1,
                    ["data"] = new[] { map }
                };
                return JsonSerializer.Serialize(payload, JsonOpts);
            }

            return JsonSerializer.Serialize(map, JsonOpts);
        }

        private static string? ResolveFieldValue(
            HttpNotifyBodyField field,
            TriggerActionContext context,
            TriggerRuleAction action)
        {
            var source = (field.Source ?? "fixed").Trim().ToLowerInvariant();
            var raw = field.Value ?? "";
            var dateFmt = NormalizeDateFormat(field.DateFormat);

            switch (source)
            {
                case "fixed":
                case "const":
                    // 固定值仍允许少量 {{var.xxx}} 模板
                    return ActionTemplateResolver.Resolve(raw, context, action) ?? raw;

                case "workorder":
                case "wo":
                    return ResolveWorkOrderField(raw, context, dateFmt);

                case "attribute":
                case "attr":
                    return LookupAttribute(raw, context);

                case "var":
                case "context":
                    {
                        var key = raw.Trim();
                        if (key.Length == 0) return "";
                        if (context.Vars.TryGetValue(key, out var v)) return v;
                        if (context.MatchAttributes.TryGetValue(key, out var m)) return m;
                        return ActionTemplateResolver.Resolve("{{var." + key + "}}", context, action);
                    }

                case "now":
                    return FormatDateTime(DateTime.Now, dateFmt);

                case "operator":
                case "user":
                    if (!string.IsNullOrWhiteSpace(action.Operator)) return action.Operator.Trim();
                    if (context.Vars.TryGetValue("operator", out var op)) return op;
                    return "";

                default:
                    return ActionTemplateResolver.Resolve(raw, context, action) ?? raw;
            }
        }

        private static string ResolveWorkOrderField(string fieldKey, TriggerActionContext context, string dateFmt)
        {
            var k = (fieldKey ?? "").Trim();
            if (k.Length == 0) return "";

            // 优先本地格式别名
            var localKey = dateFmt == "local"
                ? $"wo.{k}Local"
                : $"wo.{k}";
            if (context.Vars.TryGetValue(localKey, out var localHit) && !string.IsNullOrEmpty(localHit))
                return localHit;
            if (context.Vars.TryGetValue($"wo.{k}", out var hit))
            {
                if (dateFmt == "local" && LooksLikeIsoDate(hit))
                    return FormatDateTime(ParseDate(hit) ?? DateTime.Now, "local");
                return hit;
            }

            // 兼容不带 wo. 前缀的别名
            return k.ToLowerInvariant() switch
            {
                "orderno" or "order_no" => context.Vars.GetValueOrDefault("wo.orderNo") ?? "",
                "externalid" or "external_id" or "taskid" =>
                    context.Vars.GetValueOrDefault("wo.externalId")
                    ?? LookupAttribute("TaskId", context)
                    ?? LookupAttribute("任务内码", context)
                    ?? "",
                "actualstartat" or "startedat" or "actualbegin" =>
                    PickWoDate(context, "wo.actualStartAt", "wo.actualStartAtLocal", dateFmt),
                "actualendat" or "completedat" or "actualend" =>
                    PickWoDate(context, "wo.actualEndAt", "wo.actualEndAtLocal", dateFmt),
                "status" => context.Vars.GetValueOrDefault("wo.status") ?? "",
                "plannedqty" => context.Vars.GetValueOrDefault("wo.plannedQty") ?? "",
                "completedqty" => context.Vars.GetValueOrDefault("wo.completedQty") ?? "",
                "id" or "workorderid" => context.Vars.GetValueOrDefault("workOrderId") ?? "",
                _ => context.Vars.GetValueOrDefault($"wo.{k}") ?? LookupAttribute(k, context) ?? ""
            };
        }

        private static string PickWoDate(
            TriggerActionContext context, string isoKey, string localKey, string dateFmt)
        {
            if (dateFmt == "local" && context.Vars.TryGetValue(localKey, out var loc) && !string.IsNullOrEmpty(loc))
                return loc;
            if (context.Vars.TryGetValue(isoKey, out var iso) && !string.IsNullOrEmpty(iso))
            {
                if (dateFmt == "local")
                    return FormatDateTime(ParseDate(iso) ?? DateTime.Now, "local");
                return iso;
            }
            return "";
        }

        private static string? LookupAttribute(string key, TriggerActionContext context)
        {
            var k = (key ?? "").Trim();
            if (k.Length == 0) return null;
            if (context.MatchAttributes.TryGetValue(k, out var m) && m != null) return m;
            if (context.Vars.TryGetValue(k, out var v) && v != null) return v;
            // 忽略大小写扫一遍 MatchAttributes
            foreach (var kv in context.MatchAttributes)
            {
                if (string.Equals(kv.Key, k, StringComparison.OrdinalIgnoreCase))
                    return kv.Value;
            }
            foreach (var kv in context.Vars)
            {
                if (string.Equals(kv.Key, k, StringComparison.OrdinalIgnoreCase))
                    return kv.Value;
            }
            return null;
        }

        private async Task EnrichWorkOrderVarsAsync(TriggerActionContext context, CancellationToken ct)
        {
            var woId = context.WorkOrderId ?? ActionTemplateResolver.ResolveWorkOrderId(context, new TriggerRuleAction());
            if (woId is not > 0) return;
            context.WorkOrderId = woId;
            context.Vars["workOrderId"] = woId.Value.ToString();

            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            var wo = await db.WorkOrders.AsNoTracking().FirstOrDefaultAsync(w => w.Id == woId.Value, ct);
            if (wo == null) return;

            context.Vars["wo.orderNo"] = wo.OrderNo ?? "";
            context.Vars["wo.externalId"] = wo.ExternalId ?? "";
            context.Vars["wo.status"] = wo.Status ?? "";
            context.Vars["wo.startedAt"] = FormatDateTime(wo.ActualStartAt, "iso");
            context.Vars["wo.completedAt"] = FormatDateTime(wo.ActualEndAt, "iso");
            context.Vars["wo.actualStartAt"] = FormatDateTime(wo.ActualStartAt, "iso");
            context.Vars["wo.actualEndAt"] = FormatDateTime(wo.ActualEndAt, "iso");
            context.Vars["wo.actualStartAtLocal"] = FormatDateTime(wo.ActualStartAt, "local");
            context.Vars["wo.actualEndAtLocal"] = FormatDateTime(wo.ActualEndAt, "local");
            context.Vars["wo.startedAtLocal"] = context.Vars["wo.actualStartAtLocal"];
            context.Vars["wo.completedAtLocal"] = context.Vars["wo.actualEndAtLocal"];
            context.Vars["wo.plannedQty"] = wo.PlannedQty.ToString(CultureInfo.InvariantCulture);
            context.Vars["wo.completedQty"] = wo.CompletedQty.ToString(CultureInfo.InvariantCulture);

            // 工单属性写入 Vars / MatchAttributes，供 attribute 取值（含中文键）
            var attrs = await db.WorkOrderAttributeValues.AsNoTracking()
                .Include(v => v.AttributeDefinition)
                .Where(v => v.WorkOrderId == woId.Value)
                .ToListAsync(ct);
            foreach (var a in attrs)
            {
                var key = a.AttributeDefinition?.AttributeKey?.Trim();
                if (string.IsNullOrEmpty(key)) continue;
                var val = a.AttributeValue ?? "";
                context.Vars[key] = val;
                if (!context.MatchAttributes.ContainsKey(key))
                    context.MatchAttributes[key] = val;
            }
        }

        private static List<HttpNotifyBodyField>? ReadBodyFieldsFromExtension(TriggerRuleAction action)
        {
            if (action.ExtensionData == null
                || !action.ExtensionData.TryGetValue("bodyFields", out var el))
                return null;
            try
            {
                return JsonSerializer.Deserialize<List<HttpNotifyBodyField>>(el.GetRawText(), new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true
                });
            }
            catch
            {
                return null;
            }
        }

        private static string NormalizeDateFormat(string? fmt)
        {
            var f = (fmt ?? "local").Trim().ToLowerInvariant();
            return f is "iso" or "o" or "roundtrip" ? "iso" : "local";
        }

        private static string FormatDateTime(DateTime? dt, string dateFmt)
        {
            if (!dt.HasValue) return "";
            return FormatDateTime(dt.Value, dateFmt);
        }

        private static string FormatDateTime(DateTime dt, string dateFmt)
        {
            if (dateFmt == "iso")
                return dt.ToString("o", CultureInfo.InvariantCulture);
            // 上游 MOM 常用本地墙钟
            var local = dt.Kind == DateTimeKind.Utc ? dt.ToLocalTime() : dt;
            return local.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        }

        private static DateTime? ParseDate(string? s)
        {
            if (string.IsNullOrWhiteSpace(s)) return null;
            if (DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dt))
                return dt;
            if (DateTime.TryParse(s, out dt)) return dt;
            return null;
        }

        private static bool LooksLikeIsoDate(string s) =>
            s.Contains('T', StringComparison.Ordinal) || s.EndsWith("Z", StringComparison.OrdinalIgnoreCase);

        private static string? ReadExtString(TriggerRuleAction action, string key)
        {
            if (action.ExtensionData == null
                || !action.ExtensionData.TryGetValue(key, out var el))
                return null;
            return el.ValueKind == JsonValueKind.String ? el.GetString() : el.ToString();
        }

        private static string Truncate(string? s, int max)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Length <= max ? s : s[..max] + "…";
        }

        private static bool IsInterlock(TriggerRuleAction action) =>
            string.Equals(action.FailureStrategy, "Interlock", StringComparison.OrdinalIgnoreCase);
    }
}
