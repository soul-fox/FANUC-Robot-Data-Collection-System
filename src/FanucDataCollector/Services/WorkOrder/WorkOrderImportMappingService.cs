using System.Globalization;
using System.Text.Json;
using FanucDataCollector.Data;
using FanucDataCollector.Data.Entities;
using FanucDataCollector.Services.Upstream;
using Microsoft.EntityFrameworkCore;

namespace FanucDataCollector.Services.WorkOrder
{
    public class WorkOrderImportMappingService : IWorkOrderImportMappingService
    {
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        };

        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<WorkOrderImportMappingService> _logger;

        public WorkOrderImportMappingService(
            IServiceScopeFactory scopeFactory,
            ILogger<WorkOrderImportMappingService> logger)
        {
            _scopeFactory = scopeFactory;
            _logger = logger;
        }

        public async Task<List<WorkOrderImportProfile>> ListAsync(bool? enable, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            var q = db.WorkOrderImportProfiles.AsNoTracking().AsQueryable();
            if (enable.HasValue) q = q.Where(p => p.Enable == enable.Value);
            return await q.OrderByDescending(p => p.Id).ToListAsync(ct);
        }

        public async Task<WorkOrderImportProfile?> GetAsync(long id, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            return await db.WorkOrderImportProfiles.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id, ct);
        }

        public async Task<WorkOrderImportProfile> CreateAsync(UpsertImportProfileRequest req, CancellationToken ct = default)
        {
            Validate(req);
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            var entity = new WorkOrderImportProfile
            {
                Name = req.Name.Trim(),
                SourceSystem = string.IsNullOrWhiteSpace(req.SourceSystem) ? "Import" : req.SourceSystem.Trim(),
                Enable = req.Enable,
                Description = req.Description,
                WorkOrderTypeId = req.WorkOrderTypeId,
                ProductTypeId = req.ProductTypeId,
                AttributeSource = NormalizeAttributeSource(req.AttributeSource),
                MappingsJson = JsonSerializer.Serialize(req.Mappings ?? new List<ImportFieldMapping>(), JsonOptions),
                ClearUnstartedOnReceive = req.ClearUnstartedOnReceive,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            };
            db.WorkOrderImportProfiles.Add(entity);
            await db.SaveChangesAsync(ct);
            return entity;
        }

        public async Task<WorkOrderImportProfile> UpdateAsync(long id, UpsertImportProfileRequest req, CancellationToken ct = default)
        {
            Validate(req);
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            var entity = await db.WorkOrderImportProfiles.FirstOrDefaultAsync(p => p.Id == id, ct)
                ?? throw new ArgumentException("导入映射配置不存在");
            entity.Name = req.Name.Trim();
            entity.SourceSystem = string.IsNullOrWhiteSpace(req.SourceSystem) ? "Import" : req.SourceSystem.Trim();
            entity.Enable = req.Enable;
            entity.Description = req.Description;
            entity.WorkOrderTypeId = req.WorkOrderTypeId;
            entity.ProductTypeId = req.ProductTypeId;
            entity.AttributeSource = NormalizeAttributeSource(req.AttributeSource);
            entity.MappingsJson = JsonSerializer.Serialize(req.Mappings ?? new List<ImportFieldMapping>(), JsonOptions);
            entity.ClearUnstartedOnReceive = req.ClearUnstartedOnReceive;
            entity.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
            return entity;
        }

        public async Task DeleteAsync(long id, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            var entity = await db.WorkOrderImportProfiles.FirstOrDefaultAsync(p => p.Id == id, ct)
                ?? throw new ArgumentException("导入映射配置不存在");
            db.WorkOrderImportProfiles.Remove(entity);
            await db.SaveChangesAsync(ct);
        }

        public async Task<WorkOrderReceiveRequest> MapAsync(long profileId, JsonElement payload, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            var profile = await db.WorkOrderImportProfiles.AsNoTracking()
                .FirstOrDefaultAsync(p => p.Id == profileId, ct)
                ?? throw new ArgumentException("导入映射配置不存在");
            if (!profile.Enable)
                throw new InvalidOperationException("导入映射配置已禁用");

            var mappings = ParseMappings(profile.MappingsJson);
            if (mappings.Count == 0)
                throw new InvalidOperationException("映射规则为空，请先在主前端配置字段映射");

            var bag = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var attrs = new Dictionary<string, string>(StringComparer.Ordinal);
            var productAttrs = new Dictionary<string, string>(StringComparer.Ordinal);

            foreach (var map in mappings)
            {
                if (string.IsNullOrWhiteSpace(map.TargetField)) continue;
                var raw = ReadPath(payload, map.SourcePath);
                var text = NormalizeText(raw);
                if (string.IsNullOrWhiteSpace(text) && !string.IsNullOrWhiteSpace(map.DefaultValue))
                    text = map.DefaultValue!.Trim();
                if (string.IsNullOrWhiteSpace(text)) continue;

                var target = map.TargetField.Trim();
                var writeTo = ResolveWriteTo(map.WriteTo, target, out var attrKey);

                if (writeTo == "WorkOrderAttr")
                {
                    attrs[attrKey] = text;
                }
                else if (writeTo == "ProductAttr")
                {
                    productAttrs[attrKey] = text;
                }
                else
                {
                    // 兼容旧写法 attr: / productAttr:
                    if (target.StartsWith("attr:", StringComparison.OrdinalIgnoreCase))
                        attrs[target[5..].Trim()] = text;
                    else if (target.StartsWith("attributes.", StringComparison.OrdinalIgnoreCase))
                        attrs[target["attributes.".Length..].Trim()] = text;
                    else if (target.StartsWith("productAttr:", StringComparison.OrdinalIgnoreCase))
                        productAttrs[target["productAttr:".Length..].Trim()] = text;
                    else
                        bag[CanonicalFixedField(target)] = text;
                }
            }

            var req = new WorkOrderReceiveRequest
            {
                SourceSystem = bag.GetValueOrDefault("sourceSystem") ?? profile.SourceSystem,
                ExternalId = FirstNonEmpty(bag, "externalId", "ExternalId"),
                OrderNo = FirstNonEmpty(bag, "orderNo", "OrderNo", "woNo", "workOrderNo") ?? string.Empty,
                PlannedQty = ParseDecimal(FirstNonEmpty(bag, "plannedQty", "qty"), 1m),
                PlannedStart = ParseDate(FirstNonEmpty(bag, "plannedStart")),
                PlannedEnd = ParseDate(FirstNonEmpty(bag, "plannedEnd")),
                AutoDownloadRecipe = ParseBool(FirstNonEmpty(bag, "autoDownloadRecipe"), false),
                AutoStart = ParseBool(FirstNonEmpty(bag, "autoStart"), false),
                FailureStrategy = FirstNonEmpty(bag, "failureStrategy") ?? "AlarmOnly",
                Operator = FirstNonEmpty(bag, "operator"),
                Attributes = attrs.Count > 0 ? attrs : null,
                ProductAttributes = productAttrs.Count > 0 ? productAttrs : null
            };

            // 直接 ID
            if (TryParseLong(bag.GetValueOrDefault("workOrderTypeId"), out var typeId))
                req.WorkOrderTypeId = typeId;
            if (TryParseLong(bag.GetValueOrDefault("productTypeId"), out var productTypeId))
                req.ProductTypeId = productTypeId;
            if (TryParseLong(bag.GetValueOrDefault("productionLineId"), out var lineId))
                req.ProductionLineId = lineId;
            if (TryParseLong(bag.GetValueOrDefault("stationId"), out var stationId))
                req.StationId = stationId;

            // 方案上绑定的类型优先兜底
            if (req.WorkOrderTypeId <= 0 && profile.WorkOrderTypeId is > 0)
                req.WorkOrderTypeId = profile.WorkOrderTypeId.Value;
            if (!req.ProductTypeId.HasValue && profile.ProductTypeId is > 0)
                req.ProductTypeId = profile.ProductTypeId;

            // 名称 / 编码 → ID
            if (req.WorkOrderTypeId <= 0)
            {
                var typeName = bag.GetValueOrDefault("workOrderTypeName")
                    ?? bag.GetValueOrDefault("workOrderTypeCode");
                if (!string.IsNullOrWhiteSpace(typeName))
                {
                    var t = await db.WorkOrderTypes.AsNoTracking()
                        .FirstOrDefaultAsync(x => x.Name == typeName, ct)
                        ?? throw new ArgumentException($"找不到工单类型: {typeName}");
                    req.WorkOrderTypeId = t.Id;
                }
            }

            if (!req.ProductTypeId.HasValue)
            {
                var productName = bag.GetValueOrDefault("productTypeName")
                    ?? bag.GetValueOrDefault("productTypeCode");
                if (!string.IsNullOrWhiteSpace(productName))
                {
                    var p = await db.ProductTypes.AsNoTracking()
                        .FirstOrDefaultAsync(x => x.Name == productName, ct)
                        ?? throw new ArgumentException($"找不到产品类型: {productName}");
                    req.ProductTypeId = p.Id;
                }
            }

            if (!req.ProductionLineId.HasValue)
            {
                var lineCode = bag.GetValueOrDefault("productionLineCode")
                    ?? bag.GetValueOrDefault("productionLineName");
                if (!string.IsNullOrWhiteSpace(lineCode))
                {
                    var line = await db.ProductionLines.AsNoTracking()
                        .FirstOrDefaultAsync(x => x.Code == lineCode || x.Name == lineCode, ct)
                        ?? throw new ArgumentException($"找不到产线: {lineCode}");
                    req.ProductionLineId = line.Id;
                }
            }

            if (!req.StationId.HasValue)
            {
                var stationCode = bag.GetValueOrDefault("stationCode")
                    ?? bag.GetValueOrDefault("stationName");
                if (!string.IsNullOrWhiteSpace(stationCode))
                {
                    var q = db.Stations.AsNoTracking().AsQueryable();
                    if (req.ProductionLineId.HasValue)
                        q = q.Where(s => s.ProductionLineId == req.ProductionLineId.Value);
                    var st = await q.FirstOrDefaultAsync(s => s.Code == stationCode || s.Name == stationCode, ct)
                        ?? throw new ArgumentException($"找不到工位: {stationCode}");
                    req.StationId = st.Id;
                    req.ProductionLineId ??= st.ProductionLineId;
                }
            }

            if (string.IsNullOrWhiteSpace(req.OrderNo))
            {
                // 1) 有外部单号则当工单号用（幂等也认 source+externalId）
                if (!string.IsNullOrWhiteSpace(req.ExternalId))
                {
                    req.OrderNo = req.ExternalId.Trim();
                    _logger.LogInformation(
                        "【导入映射】工单号为空，改用外部单号 ExternalId={Ext} Profile={Profile}",
                        req.OrderNo, profileId);
                }
                else
                {
                    // 2) 仍没有则系统生成，避免卡死收单（库表 order_no 必填且唯一）
                    var prefix = string.IsNullOrWhiteSpace(req.SourceSystem) ? "IMP" : req.SourceSystem.Trim();
                    if (prefix.Length > 12) prefix = prefix[..12];
                    req.OrderNo = $"{prefix}-{DateTime.UtcNow:yyyyMMddHHmmss}-{Guid.NewGuid().ToString("N")[..6]}";
                    _logger.LogWarning(
                        "【导入映射】未映射工单号/外部单号，已自动生成 OrderNo={OrderNo} Profile={Profile}",
                        req.OrderNo, profileId);
                }
            }

            if (req.WorkOrderTypeId <= 0)
                throw new ArgumentException("映射后缺少工单类型（请在方案上绑定工单类型，或映射 workOrderTypeName）");

            _logger.LogInformation(
                "【导入映射】Profile={Profile} OrderNo={OrderNo} Type={Type}",
                profileId, req.OrderNo, req.WorkOrderTypeId);

            return req;
        }

        private static string? FirstNonEmpty(Dictionary<string, string> bag, params string[] keys)
        {
            foreach (var k in keys)
            {
                if (bag.TryGetValue(k, out var v) && !string.IsNullOrWhiteSpace(v))
                    return v.Trim();
            }
            return null;
        }

        /// <summary>固定字段统一成规范键名，避免 OrderNo / orderNo 对不上。</summary>
        private static string CanonicalFixedField(string target)
        {
            var t = target.Trim();
            return t.ToLowerInvariant() switch
            {
                "orderno" or "wo_no" or "wono" or "workorderno" => "orderNo",
                "externalid" or "extid" => "externalId",
                "sourcesystem" => "sourceSystem",
                "workordertypeid" => "workOrderTypeId",
                "workordertypename" => "workOrderTypeName",
                "workordertypecode" => "workOrderTypeCode",
                "plannedqty" or "qty" => "plannedQty",
                "producttypeid" => "productTypeId",
                "producttypename" => "productTypeName",
                "producttypecode" => "productTypeCode",
                "productionlineid" => "productionLineId",
                "productionlinecode" => "productionLineCode",
                "productionlinename" => "productionLineName",
                "stationid" => "stationId",
                "stationcode" => "stationCode",
                "stationname" => "stationName",
                "plannedstart" => "plannedStart",
                "plannedend" => "plannedEnd",
                "autodownloadrecipe" => "autoDownloadRecipe",
                "autostart" => "autoStart",
                "failurestrategy" => "failureStrategy",
                "operator" => "operator",
                _ => t
            };
        }

        public async Task<List<WorkOrderReceiveRequest>> MapManyAsync(
            long profileId, IEnumerable<JsonElement> payloads, CancellationToken ct = default)
        {
            var list = new List<WorkOrderReceiveRequest>();
            var i = 0;
            foreach (var p in payloads)
            {
                i++;
                try
                {
                    list.Add(await MapAsync(profileId, p, ct));
                }
                catch (Exception ex)
                {
                    throw new ArgumentException($"第 {i} 条映射失败: {ex.Message}", ex);
                }
            }
            return list;
        }

        public Task<List<WorkOrderReceiveRequest>> MapCustomerPayloadAsync(
            long profileId, JsonElement payload, string? itemsJsonPath = null, CancellationToken ct = default)
        {
            var records = ExtractRecordElements(payload, itemsJsonPath);
            if (records.Count == 0)
                throw new ArgumentException("客户 JSON 中未找到可映射的记录（根数组或 data/items 为空）");
            return MapManyAsync(profileId, records, ct);
        }

        /// <summary>
        /// 拆出「每条工单」对应的 JSON 节点。
        /// 客户常见包一层：{ "success": true, "data": [ {...}, ... ] }
        /// </summary>
        public static List<JsonElement> ExtractRecordElements(JsonElement root, string? itemsJsonPath = null)
        {
            var node = root;
            if (!string.IsNullOrWhiteSpace(itemsJsonPath))
            {
                foreach (var part in itemsJsonPath.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    if (node.ValueKind != JsonValueKind.Object || !TryGetPropertyIgnoreCase(node, part, out node))
                        return new List<JsonElement>();
                }
            }
            else if (node.ValueKind == JsonValueKind.Object)
            {
                // 自动认常见列表字段；没有则整对象当一条
                string[] candidates = ["data", "items", "list", "rows", "records", "result"];
                var found = false;
                foreach (var key in candidates)
                {
                    if (TryGetPropertyIgnoreCase(node, key, out var child) && child.ValueKind == JsonValueKind.Array)
                    {
                        node = child;
                        found = true;
                        break;
                    }
                }
                if (!found)
                    return new List<JsonElement> { node.Clone() };
            }

            if (node.ValueKind == JsonValueKind.Array)
                return node.EnumerateArray().Select(x => x.Clone()).ToList();
            if (node.ValueKind is JsonValueKind.Object or JsonValueKind.String or JsonValueKind.Number
                or JsonValueKind.True or JsonValueKind.False)
                return new List<JsonElement> { node.Clone() };
            return new List<JsonElement>();
        }

        private static void Validate(UpsertImportProfileRequest req)
        {
            if (string.IsNullOrWhiteSpace(req.Name))
                throw new ArgumentException("配置名称不能为空");
            if (req.WorkOrderTypeId <= 0)
                throw new ArgumentException("请选择工单类型（一条导入方案只对应一类工单）");
            req.AttributeSource = NormalizeAttributeSource(req.AttributeSource);
            if (req.AttributeSource is "Product" or "Mixed")
            {
                if (!req.ProductTypeId.HasValue || req.ProductTypeId.Value <= 0)
                    throw new ArgumentException("属性来源含产品时，请选择产品类型");
            }
            else
            {
                // 纯工单来源可不绑产品类型
                if (req.ProductTypeId is <= 0)
                    req.ProductTypeId = null;
            }

            req.Mappings ??= new List<ImportFieldMapping>();
            foreach (var m in req.Mappings)
            {
                if (string.IsNullOrWhiteSpace(m.TargetField))
                    throw new ArgumentException("存在空的目标字段");
            }
        }

        private static string NormalizeAttributeSource(string? raw)
        {
            var s = (raw ?? "").Trim();
            if (string.Equals(s, "Product", StringComparison.OrdinalIgnoreCase)) return "Product";
            if (string.Equals(s, "Mixed", StringComparison.OrdinalIgnoreCase)) return "Mixed";
            return "WorkOrder";
        }

        /// <summary>
        /// 返回 WriteTo：WorkOrderAttr / ProductAttr / Fixed；attrKey 仅属性时有值。
        /// </summary>
        private static string ResolveWriteTo(string? writeTo, string target, out string attrKey)
        {
            attrKey = string.Empty;
            var wt = (writeTo ?? "").Trim();
            if (string.Equals(wt, "WorkOrderAttr", StringComparison.OrdinalIgnoreCase))
            {
                attrKey = StripAttrPrefix(target);
                return "WorkOrderAttr";
            }
            if (string.Equals(wt, "ProductAttr", StringComparison.OrdinalIgnoreCase))
            {
                attrKey = StripAttrPrefix(target);
                return "ProductAttr";
            }
            if (string.Equals(wt, "Fixed", StringComparison.OrdinalIgnoreCase))
                return "Fixed";

            // 未标 WriteTo：看前缀
            if (target.StartsWith("attr:", StringComparison.OrdinalIgnoreCase)
                || target.StartsWith("attributes.", StringComparison.OrdinalIgnoreCase))
            {
                attrKey = StripAttrPrefix(target);
                return "WorkOrderAttr";
            }
            if (target.StartsWith("productAttr:", StringComparison.OrdinalIgnoreCase))
            {
                attrKey = StripAttrPrefix(target);
                return "ProductAttr";
            }
            return "Fixed";
        }

        private static string StripAttrPrefix(string target)
        {
            var t = target.Trim();
            if (t.StartsWith("attr:", StringComparison.OrdinalIgnoreCase))
                return t[5..].Trim();
            if (t.StartsWith("attributes.", StringComparison.OrdinalIgnoreCase))
                return t["attributes.".Length..].Trim();
            if (t.StartsWith("productAttr:", StringComparison.OrdinalIgnoreCase))
                return t["productAttr:".Length..].Trim();
            return t;
        }

        private static List<ImportFieldMapping> ParseMappings(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return new List<ImportFieldMapping>();
            try
            {
                return JsonSerializer.Deserialize<List<ImportFieldMapping>>(json, JsonOptions)
                    ?? new List<ImportFieldMapping>();
            }
            catch
            {
                return new List<ImportFieldMapping>();
            }
        }

        /// <summary>支持 a.b.c 与数组下标 a.0.b</summary>
        private static JsonElement? ReadPath(JsonElement root, string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return root;
            var cur = root;
            foreach (var seg in path.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (cur.ValueKind == JsonValueKind.Object)
                {
                    if (!TryGetPropertyIgnoreCase(cur, seg, out var next))
                        return null;
                    cur = next;
                }
                else if (cur.ValueKind == JsonValueKind.Array && int.TryParse(seg, out var idx))
                {
                    if (idx < 0 || idx >= cur.GetArrayLength()) return null;
                    cur = cur[idx];
                }
                else return null;
            }
            return cur;
        }

        /// <summary>
        /// 读 JSON 属性：优先精确匹配（Ordinal），再回退忽略大小写。
        /// 客户 JSON 常同时存在「端1T」与「端1t」，若一律 IgnoreCase 会先命中谁用谁，导致映射到小写键却读到大写键（或反过来读到 null）。
        /// </summary>
        private static bool TryGetPropertyIgnoreCase(JsonElement obj, string name, out JsonElement value)
        {
            if (obj.ValueKind != JsonValueKind.Object)
            {
                value = default;
                return false;
            }

            // 1) 精确匹配优先
            if (obj.TryGetProperty(name, out value))
                return true;

            // 2) 再忽略大小写（仅当无精确名时）
            foreach (var p in obj.EnumerateObject())
            {
                if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = p.Value;
                    return true;
                }
            }
            value = default;
            return false;
        }

        private static string? NormalizeText(JsonElement? el)
        {
            if (el is null) return null;
            var e = el.Value;
            return e.ValueKind switch
            {
                JsonValueKind.Null or JsonValueKind.Undefined => null,
                JsonValueKind.String => e.GetString(),
                JsonValueKind.Number => e.ToString(),
                JsonValueKind.True => "true",
                JsonValueKind.False => "false",
                JsonValueKind.Object or JsonValueKind.Array => e.GetRawText(),
                _ => e.ToString()
            };
        }

        private static bool TryParseLong(string? s, out long v)
        {
            v = 0;
            return !string.IsNullOrWhiteSpace(s)
                && long.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out v);
        }

        private static decimal ParseDecimal(string? s, decimal fallback)
        {
            if (string.IsNullOrWhiteSpace(s)) return fallback;
            return decimal.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out var v) ? v : fallback;
        }

        private static DateTime? ParseDate(string? s)
        {
            if (string.IsNullOrWhiteSpace(s)) return null;
            if (DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var v)) return v;
            if (DateTime.TryParse(s, out v)) return v;
            return null;
        }

        private static bool ParseBool(string? s, bool fallback)
        {
            if (string.IsNullOrWhiteSpace(s)) return fallback;
            if (bool.TryParse(s, out var b)) return b;
            if (s == "1" || string.Equals(s, "yes", StringComparison.OrdinalIgnoreCase)) return true;
            if (s == "0" || string.Equals(s, "no", StringComparison.OrdinalIgnoreCase)) return false;
            return fallback;
        }
    }
}
