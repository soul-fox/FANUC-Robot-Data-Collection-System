using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using FanucDataCollector.Controllers.Models;
using FanucDataCollector.Data;
using FanucDataCollector.Data.Entities;
using FanucDataCollector.Services.Events.Actions;
using FanucDataCollector.Services.ProductMatch;
using FanucDataCollector.Services.Sheets;
using FanucDataCollector.Services.Upstream;
using FanucDataCollector.Services.WorkOrder;
using FanucDataCollector.Services.Write;
using Microsoft.EntityFrameworkCore;

namespace FanucDataCollector.Services.WorkIntake
{
    public class WorkIntakeService : IWorkIntakeService
    {
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<WorkIntakeService> _logger;

        public WorkIntakeService(IServiceScopeFactory scopeFactory, ILogger<WorkIntakeService> logger)
        {
            _scopeFactory = scopeFactory;
            _logger = logger;
        }

        public async Task<List<WorkIntakeProfile>> ListAsync(bool? enable, string? channelType, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            var q = db.WorkIntakeProfiles.AsNoTracking().AsQueryable();
            if (enable.HasValue) q = q.Where(p => p.Enable == enable.Value);
            if (!string.IsNullOrWhiteSpace(channelType))
                q = q.Where(p => p.ChannelType == channelType.Trim());
            return await q.OrderByDescending(p => p.Id).ToListAsync(ct);
        }

        public async Task<WorkIntakeProfile?> GetAsync(long id, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            return await db.WorkIntakeProfiles.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id, ct);
        }

        public async Task<WorkIntakeProfile> CreateAsync(UpsertWorkIntakeProfileRequest req, CancellationToken ct = default)
        {
            Validate(req);
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            await EnsureRefsAsync(db, req, ct);
            var entity = MapNew(req);
            db.WorkIntakeProfiles.Add(entity);
            await db.SaveChangesAsync(ct);
            return entity;
        }

        public async Task<WorkIntakeProfile> UpdateAsync(long id, UpsertWorkIntakeProfileRequest req, CancellationToken ct = default)
        {
            Validate(req);
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            var entity = await db.WorkIntakeProfiles.FirstOrDefaultAsync(p => p.Id == id, ct)
                ?? throw new ArgumentException("工单入口不存在");
            await EnsureRefsAsync(db, req, ct);
            Apply(entity, req);
            entity.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
            return entity;
        }

        public async Task DeleteAsync(long id, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            var entity = await db.WorkIntakeProfiles.FirstOrDefaultAsync(p => p.Id == id, ct)
                ?? throw new ArgumentException("工单入口不存在");
            db.WorkIntakeProfiles.Remove(entity);
            await db.SaveChangesAsync(ct);
        }

        public async Task<WorkIntakeProfile?> FindDeviceSignalProfileAsync(
            long? signalConfigId, string? deviceName, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            var q = db.WorkIntakeProfiles.AsNoTracking()
                .Where(p => p.Enable && p.ChannelType == "DeviceSignal");

            if (signalConfigId.HasValue && signalConfigId.Value > 0)
            {
                var bySignal = await q.Where(p => p.SignalConfigId == signalConfigId.Value)
                    .OrderByDescending(p => p.Id)
                    .FirstOrDefaultAsync(ct);
                if (bySignal != null) return bySignal;
            }

            if (!string.IsNullOrWhiteSpace(deviceName))
            {
                var name = deviceName.Trim();
                return await q.Where(p => p.DeviceName == name)
                    .OrderByDescending(p => p.Id)
                    .FirstOrDefaultAsync(ct);
            }

            return null;
        }

        public async Task<string?> ResolveDeviceScopeAsync(WorkIntakeProfile profile, CancellationToken ct = default)
        {
            if (!string.IsNullOrWhiteSpace(profile.DeviceName))
                return profile.DeviceName.Trim();

            if (!profile.StationId.HasValue || profile.StationId.Value <= 0)
                return null;

            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            var station = await db.Stations.AsNoTracking()
                .FirstOrDefaultAsync(s => s.Id == profile.StationId.Value, ct);
            if (station?.DeviceConfigId == null) return null;

            var device = await db.DeviceConfigs.AsNoTracking()
                .FirstOrDefaultAsync(d => d.Id == station.DeviceConfigId.Value, ct);
            return string.IsNullOrWhiteSpace(device?.DeviceName) ? null : device!.DeviceName.Trim();
        }

        public async Task<WorkIntakeResolveResult> ResolveAsync(WorkIntakeResolveRequest req, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            var matchSvc = scope.ServiceProvider.GetRequiredService<IProductMatchService>();
            var workOrders = scope.ServiceProvider.GetRequiredService<IWorkOrderManagementService>();

            var profile = await db.WorkIntakeProfiles.AsNoTracking()
                .FirstOrDefaultAsync(p => p.Id == req.IntakeProfileId, ct)
                ?? throw new ArgumentException("工单入口不存在");

            if (!profile.Enable)
                return Fail(profile.Id, null, "工单入口已禁用");

            var deviceScope = await ResolveDeviceScopeAsync(profile, ct);
            if (string.IsNullOrWhiteSpace(deviceScope))
                return Fail(profile.Id, null, "入口未配置有效设备范围（deviceName 或 station 关联设备）");

            var traceMode = global::FanucDataCollector.Services.TraceModes.Normalize(profile.TraceMode);

            // 工单追溯模式：不匹配/创建产品，用工单属性下工艺
            if (global::FanucDataCollector.Services.TraceModes.IsWorkOrder(traceMode))
            {
                var resultWo = new WorkIntakeResolveResult
                {
                    Success = true,
                    IntakeProfileId = profile.Id,
                    DeviceScope = deviceScope,
                    WorkOrderId = req.WorkOrderId,
                    TraceMode = global::FanucDataCollector.Services.TraceModes.WorkOrder,
                    Message = "工单追溯模式：跳过产品匹配"
                };

                var shouldDownloadWo = req.Download ?? profile.DownloadOnMatch;
                if (!shouldDownloadWo)
                {
                    resultWo.Message += "；未下发工艺（配置关闭）";
                    return resultWo;
                }

                Dictionary<string, string> attrsWo;
                if (req.Attributes is { Count: > 0 })
                    attrsWo = new Dictionary<string, string>(req.Attributes, StringComparer.OrdinalIgnoreCase);
                else if (req.WorkOrderId is > 0)
                    attrsWo = await workOrders.GetAttributesAsync(req.WorkOrderId.Value, ct);
                else
                    attrsWo = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

                if (attrsWo.Count == 0)
                {
                    resultWo.Success = false;
                    resultWo.ProcessSheetDownloaded = false;
                    resultWo.DownloadStatus = "NoAttributes";
                    resultWo.Message = "工单追溯模式：无可用工单属性，无法匹配工艺参数表";
                    return resultWo;
                }

                var sheetWo = await TryDownloadProcessSheetAsync(
                    scope, deviceScope!, attrsWo,
                    req.Operator ?? "work_intake",
                    $"Intake#{profile.Id} / {deviceScope} workOrder#{req.WorkOrderId}",
                    ct);
                if (sheetWo != null && sheetWo.Success)
                {
                    resultWo.ProcessSheetId = sheetWo.Match.SheetId;
                    resultWo.ProcessSheetRowId = sheetWo.Match.RowId;
                    resultWo.ProcessSheetDownloaded = true;
                    resultWo.DownloadStatus = "ProcessSheetOk";
                    resultWo.Message = $"工单追溯模式；工艺参数表下发成功 Sheet#{sheetWo.Match.SheetId} Row#{sheetWo.Match.RowId}";
                    return resultWo;
                }

                resultWo.ProcessSheetDownloaded = false;
                resultWo.DownloadStatus = "ProcessSheetMiss";
                resultWo.Message = $"工单追溯模式；{sheetWo?.Message ?? "未匹配工艺参数表"}";
                return resultWo;
            }

            // —— 产品追溯模式（原逻辑）——
            if (!profile.ProductMatchProfileId.HasValue || profile.ProductMatchProfileId.Value <= 0)
                return Fail(profile.Id, deviceScope, "入口未关联产品匹配方案");

            var match = await matchSvc.MatchAsync(profile.ProductMatchProfileId.Value, new ProductMatchContext
            {
                RawValue = req.RawValue,
                Fields = req.Fields ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
                Attributes = req.Attributes ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            }, ct);

            if (!match.Success || match.Product == null)
            {
                _logger.LogWarning(
                    "【工单入口】产品匹配失败 Intake={Id} Device={Device} Msg={Msg}",
                    profile.Id, deviceScope, match.Message);
                return new WorkIntakeResolveResult
                {
                    Success = false,
                    IntakeProfileId = profile.Id,
                    DeviceScope = deviceScope,
                    WorkOrderId = req.WorkOrderId,
                    TraceMode = global::FanucDataCollector.Services.TraceModes.Product,
                    Match = match,
                    Message = match.Message
                };
            }

            var result = new WorkIntakeResolveResult
            {
                Success = true,
                IntakeProfileId = profile.Id,
                DeviceScope = deviceScope,
                ProductId = match.Product.Id,
                ProductCode = match.Product.ProductCode,
                ProductTypeId = match.ProductTypeId ?? match.Product.ProductTypeId,
                WorkOrderId = req.WorkOrderId,
                TraceMode = global::FanucDataCollector.Services.TraceModes.Product,
                MatchedByRule = match.MatchedByRule,
                Match = match,
                Message = match.Message
            };

            var shouldDownload = req.Download ?? profile.DownloadOnMatch;
            if (!shouldDownload)
            {
                result.Message += "；未下发工艺（配置关闭）";
                return result;
            }

            Dictionary<string, string>? attrs = null;
            if (match.Product.AttributeValues != null && match.Product.AttributeValues.Count > 0)
            {
                attrs = match.Product.AttributeValues
                    .Where(v => v.AttributeDefinition != null)
                    .ToDictionary(v => v.AttributeDefinition!.AttributeKey, v => v.AttributeValue ?? "", StringComparer.OrdinalIgnoreCase);
            }
            else
            {
                var product = await db.Products.AsNoTracking()
                    .Include(p => p.AttributeValues).ThenInclude(v => v.AttributeDefinition)
                    .FirstOrDefaultAsync(p => p.Id == match.Product.Id, ct);
                if (product != null)
                {
                    attrs = product.AttributeValues
                        .Where(v => v.AttributeDefinition != null)
                        .ToDictionary(v => v.AttributeDefinition!.AttributeKey, v => v.AttributeValue ?? "", StringComparer.OrdinalIgnoreCase);
                }
            }

            // 主路径：工艺参数表
            var sheet = await TryDownloadProcessSheetAsync(
                scope, deviceScope!, attrs,
                req.Operator ?? "work_intake",
                $"Intake#{profile.Id} / {deviceScope} product#{result.ProductId}",
                ct);
            if (sheet != null && sheet.Success)
            {
                result.ProcessSheetId = sheet.Match.SheetId;
                result.ProcessSheetRowId = sheet.Match.RowId;
                result.ProcessSheetDownloaded = true;
                result.DownloadStatus = "ProcessSheetOk";
                result.Message = $"{match.Message}；工艺参数表下发成功 Sheet#{sheet.Match.SheetId} Row#{sheet.Match.RowId}";
                _logger.LogInformation(
                    "【工单入口】Resolve 工艺表下发 Intake={Id} Product={ProductId} Device={Device} Sheet={Sheet}",
                    profile.Id, result.ProductId, deviceScope, sheet.Match.SheetId);
                return result;
            }

            var sheetMsg = sheet?.Message ?? "未匹配工艺参数表";
            result.ProcessSheetDownloaded = false;
            result.DownloadStatus = "ProcessSheetMiss";
            result.Message = $"{match.Message}；{sheetMsg}";
            _logger.LogInformation(
                "【工单入口】Resolve 未命中工艺表 Intake={Id} Product={ProductId} Device={Device} Msg={Msg}",
                profile.Id, result.ProductId, deviceScope, sheetMsg);
            return result;
        }

        public async Task<WorkIntakeReceiveResult> ReceiveViaIntakeAsync(
            WorkIntakeReceiveRequest req, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            var mapping = scope.ServiceProvider.GetRequiredService<IWorkOrderImportMappingService>();
            var receive = scope.ServiceProvider.GetRequiredService<IWorkOrderReceiveService>();

            var profile = await db.WorkIntakeProfiles.AsNoTracking()
                .FirstOrDefaultAsync(p => p.Id == req.IntakeProfileId, ct)
                ?? throw new ArgumentException("工单入口不存在");

            if (!profile.Enable)
                return ReceiveFail(profile.Id, null, "工单入口已禁用");

            var deviceScope = await ResolveDeviceScopeAsync(profile, ct);
            if (string.IsNullOrWhiteSpace(deviceScope))
                return ReceiveFail(profile.Id, null, "入口未配置有效设备范围");

            WorkOrderReceiveRequest mapped;
            if (req.Standard != null)
            {
                mapped = req.Standard;
            }
            else if (req.Payload.HasValue && profile.ImportMappingId.HasValue && profile.ImportMappingId.Value > 0)
            {
                mapped = await mapping.MapAsync(profile.ImportMappingId.Value, req.Payload.Value, ct);
            }
            else if (req.Payload.HasValue)
            {
                mapped = JsonSerializer.Deserialize<WorkOrderReceiveRequest>(
                    req.Payload.Value.GetRawText(),
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                    ?? throw new ArgumentException("无法解析为标准收单契约，请配置导入映射");
            }
            else
            {
                throw new ArgumentException("请提供 payload 或 standard");
            }

            // 入口边界覆盖：未指定时用工位/产线
            if (!mapped.ProductionLineId.HasValue && profile.ProductionLineId.HasValue)
                mapped.ProductionLineId = profile.ProductionLineId;
            if (!mapped.StationId.HasValue && profile.StationId.HasValue)
                mapped.StationId = profile.StationId;

            if (req.AutoStart.HasValue) mapped.AutoStart = req.AutoStart.Value;
            if (!string.IsNullOrWhiteSpace(req.FailureStrategy)) mapped.FailureStrategy = req.FailureStrategy!;
            if (!string.IsNullOrWhiteSpace(req.Operator)) mapped.Operator = req.Operator;
            if (req.UpdateIfExists.HasValue) mapped.UpdateIfExists = req.UpdateIfExists.Value;

            // 先收单，不下发；后续统一按设备范围下发，避免旧全量写
            var wantDownload = req.AutoDownloadRecipe ?? profile.DownloadOnMatch;
            var wantStart = mapped.AutoStart;
            mapped.AutoDownloadRecipe = false;
            mapped.AutoStart = false;

            var receiveResult = await receive.ReceiveAsync(mapped, ct);
            var messages = new List<string> { receiveResult.Message };
            WorkIntakeResolveResult? resolveResult = null;
            long? downloadTaskId = receiveResult.RecipeTaskId;

            if (!receiveResult.Success || !receiveResult.WorkOrderId.HasValue)
            {
                return new WorkIntakeReceiveResult
                {
                    Success = false,
                    IntakeProfileId = profile.Id,
                    DeviceScope = deviceScope,
                    Mapped = mapped,
                    Receive = receiveResult,
                    Message = string.Join("; ", messages)
                };
            }

            var woId = receiveResult.WorkOrderId.Value;
            var traceMode = global::FanucDataCollector.Services.TraceModes.Normalize(profile.TraceMode);

            // 工单追溯模式：不走产品匹配/创建，直接用工单属性下工艺（若开启）
            if (global::FanucDataCollector.Services.TraceModes.IsWorkOrder(traceMode))
            {
                if (wantDownload && !wantStart)
                {
                    var (sheetOk, _, dlMsg) = await ScopedDownloadPreferSheetAsync(
                        scope, woId, deviceScope!, mapped, ct);
                    if (sheetOk)
                        messages.Add(dlMsg ?? "工单追溯模式：已按工单属性下发工艺参数表");
                    else if (!string.IsNullOrWhiteSpace(dlMsg))
                        messages.Add(dlMsg);
                    else
                        messages.Add("工单追溯模式：未匹配工艺参数表");
                }
                else
                {
                    messages.Add("工单追溯模式：跳过产品匹配");
                }

                if (wantStart)
                {
                    var execution = scope.ServiceProvider.GetRequiredService<IWorkExecutionService>();
                    var start = await execution.StartAsync(woId, new WorkStartRequest
                    {
                        DownloadRecipe = wantDownload,
                        DeviceScope = deviceScope,
                        TemplateRecipeId = profile.RecipeMatchProfileId,
                        FailureStrategy = mapped.FailureStrategy,
                        Operator = mapped.Operator ?? "work_intake",
                        Reason = $"intake receive {mapped.OrderNo} (WorkOrder trace)",
                        TriggerSource = $"work_intake:{profile.Id}"
                    }, ct);
                    downloadTaskId = start.RecipeDownloadTask?.Id ?? downloadTaskId;
                    messages.Add(start.Message);
                }

                return new WorkIntakeReceiveResult
                {
                    Success = true,
                    IntakeProfileId = profile.Id,
                    DeviceScope = deviceScope,
                    Mapped = mapped,
                    Receive = receiveResult,
                    DownloadTaskId = downloadTaskId,
                    Message = string.Join("; ", messages)
                };
            }

            // 有产品匹配方案：用 rawValue/orderNo 匹配，并可下发
            if (profile.ProductMatchProfileId.HasValue && profile.ProductMatchProfileId.Value > 0)
            {
                var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["orderNo"] = mapped.OrderNo ?? "",
                    ["externalId"] = mapped.ExternalId ?? ""
                };
                if (mapped.ProductTypeId.HasValue)
                    fields["productTypeId"] = mapped.ProductTypeId.Value.ToString();
                if (mapped.Attributes != null)
                {
                    foreach (var kv in mapped.Attributes)
                        fields[kv.Key] = kv.Value ?? "";
                }

                resolveResult = await ResolveAsync(new WorkIntakeResolveRequest
                {
                    IntakeProfileId = profile.Id,
                    RawValue = string.IsNullOrWhiteSpace(req.RawValue) ? mapped.OrderNo : req.RawValue,
                    Fields = fields,
                    Attributes = mapped.Attributes,
                    Download = wantDownload && !wantStart,
                    TriggerSource = $"work_intake_receive:{profile.Id}",
                    Operator = mapped.Operator ?? "work_intake",
                    FailureStrategy = mapped.FailureStrategy,
                    WorkOrderId = woId
                }, ct);
                messages.Add(resolveResult.Message);
                downloadTaskId = resolveResult.DownloadTaskId ?? downloadTaskId;

                // 匹配到产品类型则回写工单（便于后续开工）
                if (resolveResult.Success && resolveResult.ProductTypeId.HasValue)
                {
                    var wo = await db.WorkOrders.FirstOrDefaultAsync(w => w.Id == woId, ct);
                    if (wo != null && (!wo.ProductTypeId.HasValue || wo.ProductTypeId <= 0))
                    {
                        wo.ProductTypeId = resolveResult.ProductTypeId;
                        await db.SaveChangesAsync(ct);
                    }
                }
                else if (!resolveResult.Success && wantDownload && !wantStart)
                {
                    // 匹配失败但映射已带产品类型/属性：仍可按设备范围下发
                    var (sheetOk, _, dlMsg) = await ScopedDownloadPreferSheetAsync(
                        scope, woId, deviceScope!, mapped, ct);
                    if (sheetOk)
                    {
                        messages.Add(dlMsg ?? "匹配未命中产品方案，已按映射属性下发工艺参数表");
                    }
                    else if (!string.IsNullOrWhiteSpace(dlMsg))
                    {
                        messages.Add(dlMsg);
                    }
                }
            }
            else if (wantDownload && !wantStart)
            {
                var (sheetOk, _, dlMsg) = await ScopedDownloadPreferSheetAsync(
                    scope, woId, deviceScope!, mapped, ct);
                if (!string.IsNullOrWhiteSpace(dlMsg))
                    messages.Add(dlMsg);
                else if (sheetOk)
                    messages.Add("工艺参数表下发成功");
            }

            if (wantStart)
            {
                var execution = scope.ServiceProvider.GetRequiredService<IWorkExecutionService>();
                var start = await execution.StartAsync(woId, new WorkStartRequest
                {
                    DownloadRecipe = wantDownload,
                    DeviceScope = deviceScope,
                    TemplateRecipeId = profile.RecipeMatchProfileId,
                    FailureStrategy = mapped.FailureStrategy,
                    Operator = mapped.Operator ?? "work_intake",
                    Reason = $"intake receive {mapped.OrderNo}",
                    TriggerSource = $"work_intake:{profile.Id}"
                }, ct);
                downloadTaskId = start.RecipeDownloadTask?.Id ?? downloadTaskId;
                messages.Add(start.Message);
            }

            _logger.LogInformation(
                "【工单入口】ReceiveViaIntake Intake={Id} Wo={Wo} Device={Device} Download={Task}",
                profile.Id, woId, deviceScope, downloadTaskId);

            return new WorkIntakeReceiveResult
            {
                Success = true,
                IntakeProfileId = profile.Id,
                DeviceScope = deviceScope,
                Mapped = mapped,
                Receive = receiveResult,
                Resolve = resolveResult,
                DownloadTaskId = downloadTaskId,
                Message = string.Join("; ", messages)
            };
        }

        public async Task<WorkIntakeReceiveResult> ReceiveFromDeviceSignalsAsync(
            WorkIntakeReceiveFromSignalsRequest req, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            var sp = scope.ServiceProvider;

            var profile = await db.WorkIntakeProfiles.AsNoTracking()
                .FirstOrDefaultAsync(p => p.Id == req.IntakeProfileId, ct)
                ?? throw new ArgumentException("工单入口不存在");

            if (!profile.Enable)
                return ReceiveFail(profile.Id, null, "工单入口已禁用");

            if (!string.Equals(profile.ChannelType, "DeviceSignal", StringComparison.OrdinalIgnoreCase))
                return ReceiveFail(profile.Id, null, "仅 DeviceSignal 通道支持从信号收单");

            var mappingCfg = WorkIntakeSignalMappingParser.Parse(profile.SignalMappingJson);
            if (!WorkIntakeSignalMappingParser.HasUsableMappings(mappingCfg))
                return ReceiveFail(profile.Id, null, "入口未配置可用的信号映射（工单类型 + 属性/字段↔信号）");

            var deviceScope = await ResolveDeviceScopeAsync(profile, ct);
            if (string.IsNullOrWhiteSpace(deviceScope))
                return ReceiveFail(profile.Id, null, "入口未配置有效设备范围");

            if (!await db.WorkOrderTypes.AnyAsync(t => t.Id == mappingCfg!.WorkOrderTypeId, ct))
                return ReceiveFail(profile.Id, deviceScope, $"工单类型#{mappingCfg.WorkOrderTypeId} 不存在");

            var attrs = new Dictionary<string, string>(StringComparer.Ordinal);
            string? orderNo = null;
            string? externalId = null;
            decimal plannedQty = mappingCfg.DefaultPlannedQty is > 0 ? mappingCfg.DefaultPlannedQty.Value : 1m;
            long? productTypeId = null;

            foreach (var m in mappingCfg.Mappings.Where(x =>
                         !string.IsNullOrWhiteSpace(x.SourceKey) && x.SignalConfigId > 0))
            {
                string text;
                try
                {
                    text = await DeviceSignalTextReader.ReadAsync(sp, deviceScope!, m.SignalConfigId, ct);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex,
                        "【工单入口】读信号失败 Intake={Id} Signal=#{Signal} Key={Key}",
                        profile.Id, m.SignalConfigId, m.SourceKey);
                    return ReceiveFail(profile.Id, deviceScope,
                        $"读取信号#{m.SignalConfigId}（{m.SourceKey}）失败: {ex.Message}");
                }

                var sourceType = (m.SourceType ?? "Attribute").Trim();
                var key = m.SourceKey.Trim();
                if (string.Equals(sourceType, "Field", StringComparison.OrdinalIgnoreCase))
                {
                    switch (key.ToLowerInvariant())
                    {
                        case "orderno":
                            orderNo = text;
                            break;
                        case "externalid":
                            externalId = text;
                            break;
                        case "plannedqty":
                            if (decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var pq)
                                || decimal.TryParse(text, NumberStyles.Number, CultureInfo.CurrentCulture, out pq))
                                plannedQty = pq;
                            break;
                        case "producttypeid":
                            if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var pt))
                                productTypeId = pt;
                            break;
                        default:
                            attrs[key] = text ?? "";
                            break;
                    }
                }
                else
                {
                    attrs[key] = text ?? "";
                }
            }

            // 禁止把「生成信号」布尔值（True/1）当工单号；可按入口配置的前缀/时间戳自动生成
            var businessOrderNo = (orderNo ?? "").Trim();
            var autoGenerated = false;
            if (IsDegenerateDeviceSignalOrderNo(businessOrderNo))
            {
                businessOrderNo = BuildConfiguredOrderNo(mappingCfg, profile.Id, deviceScope!);
                autoGenerated = true;
                _logger.LogInformation(
                    "【工单入口】信号收单未映射有效 orderNo（或读到布尔触发值），已按入口规则生成单号 Intake={Id} Device={Device} OrderNo={OrderNo}",
                    profile.Id, deviceScope, businessOrderNo);
            }

            // order_no 全局唯一：默认附加 @设备名；业务号保留在 ExternalId / 属性 bizOrderNo
            var appendDevice = mappingCfg.OrderNoAppendDevice;
            var uniqueOrderNo = appendDevice
                ? $"{businessOrderNo}@{deviceScope}"
                : businessOrderNo;
            if (string.IsNullOrWhiteSpace(externalId))
                externalId = businessOrderNo;

            if (!attrs.ContainsKey("bizOrderNo"))
                attrs["bizOrderNo"] = businessOrderNo;
            if (autoGenerated)
                attrs["orderNoAutoGenerated"] = "1";

            var standard = new WorkOrderReceiveRequest
            {
                SourceSystem = "DeviceSignal",
                OrderNo = uniqueOrderNo,
                ExternalId = externalId,
                WorkOrderTypeId = mappingCfg.WorkOrderTypeId,
                PlannedQty = plannedQty <= 0 ? 1 : plannedQty,
                ProductTypeId = productTypeId,
                ProductionLineId = profile.ProductionLineId,
                StationId = profile.StationId,
                Attributes = attrs.Count > 0 ? attrs : null,
                AutoDownloadRecipe = false,
                AutoStart = false,
                DeviceScope = deviceScope,
                FailureStrategy = string.IsNullOrWhiteSpace(req.FailureStrategy) ? "AlarmOnly" : req.FailureStrategy,
                Operator = req.Operator ?? "device_signal",
                UpdateIfExists = true
            };

            var receiveResult = await ReceiveViaIntakeAsync(new WorkIntakeReceiveRequest
            {
                IntakeProfileId = profile.Id,
                Standard = standard,
                AutoDownloadRecipe = req.AutoDownloadRecipe,
                AutoStart = req.AutoStart,
                FailureStrategy = standard.FailureStrategy,
                Operator = standard.Operator,
                RawValue = businessOrderNo
            }, ct);

            var messages = new List<string> { receiveResult.Message };
            var doWriteBack = req.TriggerWriteBack ?? mappingCfg.TriggerWriteBackEnable;
            if (doWriteBack
                && receiveResult.Success
                && profile.SignalConfigId is > 0)
            {
                var wbValue = string.IsNullOrWhiteSpace(mappingCfg.TriggerWriteBackValue)
                    ? "0"
                    : mappingCfg.TriggerWriteBackValue!.Trim();
                try
                {
                    await WriteSignalValueAsync(
                        sp, deviceScope!, profile.SignalConfigId.Value, wbValue,
                        standard.Operator ?? "device_signal", ct);
                    messages.Add($"生成信号#{profile.SignalConfigId} 已反写为 {wbValue}");
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex,
                        "【工单入口】生成信号反写失败 Intake={Id} Signal=#{Signal}",
                        profile.Id, profile.SignalConfigId);
                    messages.Add($"生成信号反写失败: {ex.Message}");
                    if (string.Equals(req.FailureStrategy, "Interlock", StringComparison.OrdinalIgnoreCase))
                    {
                        return new WorkIntakeReceiveResult
                        {
                            Success = false,
                            IntakeProfileId = profile.Id,
                            DeviceScope = deviceScope,
                            Mapped = receiveResult.Mapped,
                            Receive = receiveResult.Receive,
                            Resolve = receiveResult.Resolve,
                            DownloadTaskId = receiveResult.DownloadTaskId,
                            Message = string.Join("; ", messages)
                        };
                    }
                }
            }

            return new WorkIntakeReceiveResult
            {
                Success = receiveResult.Success,
                IntakeProfileId = profile.Id,
                DeviceScope = deviceScope,
                Mapped = receiveResult.Mapped ?? standard,
                Receive = receiveResult.Receive,
                Resolve = receiveResult.Resolve,
                DownloadTaskId = receiveResult.DownloadTaskId,
                Message = string.Join("; ", messages)
            };
        }

        private static async Task WriteSignalValueAsync(
            IServiceProvider sp,
            string deviceName,
            long signalConfigId,
            string raw,
            string @operator,
            CancellationToken ct)
        {
            var db = sp.GetRequiredService<DeviceCollectionDbContext>();
            var write = sp.GetRequiredService<IRobotWriteService>();
            var device = await db.DeviceConfigs.AsNoTracking()
                .FirstOrDefaultAsync(d => d.DeviceName == deviceName, ct)
                ?? throw new InvalidOperationException($"设备不存在: {deviceName}");

            var type = (device.DeviceType ?? "FANUC").Trim().ToUpperInvariant();
            RobotWriteItemRequest item;
            if (type is "" or "FANUC")
            {
                var signal = await db.SignalFanucConfigs.AsNoTracking()
                    .FirstOrDefaultAsync(s => s.Id == signalConfigId && s.DeviceConfigId == device.Id, ct)
                    ?? throw new InvalidOperationException($"FANUC 信号#{signalConfigId} 不属于设备 {deviceName}");
                item = new RobotWriteItemRequest
                {
                    AddressType = signal.AddressType,
                    Address = signal.Address,
                    DataType = signal.DataType,
                    ClientTag = $"intake-wb:{signal.SignalName}"
                };
            }
            else if (type is "SIEMENS_S7" or "SIEMENS" or "S7")
            {
                var signal = await db.SignalSiemensConfigs.AsNoTracking()
                    .FirstOrDefaultAsync(s => s.Id == signalConfigId && s.DeviceConfigId == device.Id, ct)
                    ?? throw new InvalidOperationException($"西门子信号#{signalConfigId} 不属于设备 {deviceName}");
                item = new RobotWriteItemRequest
                {
                    AddressType = signal.AddressType,
                    Address = signal.StartByte,
                    DbNumber = signal.DbNumber,
                    StartByte = signal.StartByte,
                    Bit = signal.Bit,
                    DataType = signal.DataType,
                    AddressRaw = signal.AddressRaw,
                    ClientTag = $"intake-wb:{signal.SignalName}"
                };
            }
            else
            {
                throw new InvalidOperationException($"设备类型 {type} 暂不支持反写");
            }

            if (!TryApplyWriteValue(item, raw, out var err))
                throw new InvalidOperationException(err);

            var result = await write.WriteBatchAsync(deviceName, new RobotWriteBatchRequest
            {
                Commands = new List<RobotWriteItemRequest> { item },
                Operator = @operator,
                Reason = $"work_intake writeback signal#{signalConfigId}"
            }, ct);

            if (!result.Success || result.Failed > 0)
                throw new InvalidOperationException($"写入失败 Ok={result.Succeeded} Fail={result.Failed}");
        }

        /// <summary>
        /// 生成信号边沿值（True/False/0/1）不能当业务单号；空串也不行。
        /// </summary>
        private static bool IsDegenerateDeviceSignalOrderNo(string? orderNo)
        {
            if (string.IsNullOrWhiteSpace(orderNo)) return true;
            var s = orderNo.Trim();
            return s is "0" or "1"
                   || string.Equals(s, "true", StringComparison.OrdinalIgnoreCase)
                   || string.Equals(s, "false", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// 按入口配置拼自动单号：前缀 + 可选时间戳；都没有时回退 DS-{profileId}-{ticks}。
        /// </summary>
        private static string BuildConfiguredOrderNo(
            WorkIntakeSignalMappingConfig cfg, long profileId, string deviceScope)
        {
            var parts = new List<string>();
            var prefix = (cfg.OrderNoPrefix ?? "").Trim();
            if (!string.IsNullOrEmpty(prefix))
                parts.Add(SanitizeOrderNoToken(prefix).Trim('_'));

            if (cfg.OrderNoUseTimestamp)
                parts.Add(DateTime.Now.ToString("yyyyMMddHHmmssfff"));

            if (parts.Count == 0)
            {
                // 未开时间戳且无前缀：仍需唯一，用入口+短时序
                parts.Add("DS");
                parts.Add(profileId.ToString(CultureInfo.InvariantCulture));
                parts.Add(DateTime.UtcNow.Ticks.ToString(CultureInfo.InvariantCulture));
            }
            else if (!cfg.OrderNoUseTimestamp)
            {
                // 仅前缀时多设备同秒可能撞号，补入口 Id + 短随机
                parts.Add(profileId.ToString(CultureInfo.InvariantCulture));
                parts.Add(Guid.NewGuid().ToString("N")[..6]);
            }

            var joined = string.Join("-", parts.Where(p => !string.IsNullOrWhiteSpace(p)));
            return string.IsNullOrWhiteSpace(joined)
                ? $"DS-{profileId}-{SanitizeOrderNoToken(deviceScope)}"
                : joined;
        }

        private static string SanitizeOrderNoToken(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "dev";
            var chars = raw.Trim().Select(c =>
                char.IsLetterOrDigit(c) || c is '_' or '-' ? c : '_').ToArray();
            var s = new string(chars);
            return s.Length <= 40 ? s : s[..40];
        }

        private static bool TryApplyWriteValue(RobotWriteItemRequest item, string raw, out string error)
        {
            error = string.Empty;
            var value = (raw ?? "").Trim();
            var dt = (item.DataType ?? string.Empty).Trim();
            var addr = (item.AddressType ?? string.Empty).Trim().ToUpperInvariant();
            var isBool = string.Equals(dt, "Bool", StringComparison.OrdinalIgnoreCase)
                         || addr is "DI" or "DO" or "UO";

            if (isBool)
            {
                if (bool.TryParse(value, out var b))
                {
                    item.BoolValue = b;
                    return true;
                }
                if (value is "1" or "0")
                {
                    item.BoolValue = value == "1";
                    return true;
                }
                error = $"布尔反写值无效: {value}";
                return false;
            }

            if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var num)
                && !double.TryParse(value, NumberStyles.Float, CultureInfo.CurrentCulture, out num))
            {
                // 文本型 S7
                if (string.Equals(dt, "String", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(dt, "WString", StringComparison.OrdinalIgnoreCase))
                {
                    item.TextValue = value;
                    return true;
                }
                error = $"数值反写值无效: {value}";
                return false;
            }

            item.Value = num;
            return true;
        }

        public async Task<WorkIntakePullResult> PullOnceAsync(
            long intakeProfileId,
            WorkIntakePullOverride? overrides = null,
            CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            var httpFactory = scope.ServiceProvider.GetRequiredService<IHttpClientFactory>();

            var profile = await db.WorkIntakeProfiles.AsNoTracking()
                .FirstOrDefaultAsync(p => p.Id == intakeProfileId, ct)
                ?? throw new ArgumentException("工单入口不存在");

            if (!string.Equals(profile.ChannelType, "PullApi", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("仅 PullApi 通道支持拉取");
            if (!profile.Enable)
                throw new ArgumentException("工单入口已禁用");

            var pull = WorkIntakePullConfigParser.Parse(profile.PullConfigJson)
                ?? throw new ArgumentException("未配置 pullConfigJson");
            if (string.IsNullOrWhiteSpace(pull.BaseUrl))
                throw new ArgumentException("pullConfig.baseUrl 不能为空");

            // 运行时覆盖（不写回配置）
            if (overrides != null)
            {
                if (!string.IsNullOrWhiteSpace(overrides.Path))
                    pull.Path = overrides.Path.Trim();
                if (!string.IsNullOrWhiteSpace(overrides.Method))
                    pull.Method = overrides.Method.Trim();
                if (overrides.Query != null && overrides.Query.Count > 0)
                {
                    pull.Query ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var kv in overrides.Query)
                    {
                        if (string.IsNullOrWhiteSpace(kv.Key)) continue;
                        pull.Query[kv.Key.Trim()] = kv.Value ?? "";
                    }
                }
                if (overrides.Body != null && overrides.Body.Count > 0)
                {
                    pull.Body ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var kv in overrides.Body)
                    {
                        if (string.IsNullOrWhiteSpace(kv.Key)) continue;
                        pull.Body[kv.Key.Trim()] = kv.Value ?? "";
                    }
                }
            }

            var method = NormalizePullMethod(pull.Method);
            var client = httpFactory.CreateClient("WorkIntakePull");
            // GET：参数在 URL Query；POST：参数进 JSON Body，URL 仅 base+path
            var url = method == "POST" ? BuildPullUrlBase(pull) : BuildPullUrl(pull);
            using var request = new HttpRequestMessage(new HttpMethod(method), url);
            ApplyPullAuth(request, pull);
            if (pull.Headers != null)
            {
                foreach (var h in pull.Headers)
                {
                    if (!string.IsNullOrWhiteSpace(h.Key))
                        request.Headers.TryAddWithoutValidation(h.Key, h.Value ?? "");
                }
            }

            if (method == "POST")
            {
                var bodyMap = MergePullBodyFields(pull);
                var json = JsonSerializer.Serialize(bodyMap);
                request.Content = new StringContent(json, Encoding.UTF8, "application/json");
                _logger.LogInformation("【工单入口】Pull POST Intake={Id} Url={Url} BodyKeys={Keys}",
                    profile.Id, url, string.Join(",", bodyMap.Keys));
            }
            else
            {
            _logger.LogInformation("【工单入口】Pull 开始 Intake={Id} Url={Url}", profile.Id, url);
            }

            using var response = await client.SendAsync(request, ct);
            var body = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode)
            {
                return new WorkIntakePullResult
                {
                    Success = false,
                    IntakeProfileId = profile.Id,
                    Message = $"上游 HTTP {(int)response.StatusCode}: {Truncate(body, 300)}"
                };
            }

            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "null" : body);
            var items = ExtractItems(doc.RootElement, pull.ItemsJsonPath);
            var results = new List<WorkIntakeReceiveResult>();
            var ok = 0;
            var fail = 0;
            foreach (var item in items)
            {
                try
                {
                    var one = await ReceiveViaIntakeAsync(new WorkIntakeReceiveRequest
                    {
                        IntakeProfileId = profile.Id,
                        Payload = item.Clone(),
                        Operator = "pull_adapter",
                        AutoDownloadRecipe = profile.DownloadOnMatch
                    }, ct);
                    results.Add(one);
                    if (one.Success) ok++;
                    else fail++;
                }
                catch (Exception ex)
                {
                    fail++;
                    results.Add(new WorkIntakeReceiveResult
                    {
                        Success = false,
                        IntakeProfileId = profile.Id,
                        Message = ex.Message
                    });
                }
            }

            var message = $"拉取 {items.Count} 条，成功 {ok}，失败 {fail}";
            if (fail == 0 && profile.ClearUnstartedOnReceive)
            {
                var keepIds = results
                    .Where(r => r.Success && r.Receive?.WorkOrderId is > 0)
                    .Select(r => r.Receive!.WorkOrderId!.Value)
                    .Distinct()
                    .ToList();
                var cleared = await ClearUnstartedIfConfiguredAsync(profile.Id, keepIds, "pull_adapter", ct);
                if (cleared > 0)
                    message += $"；已作废未开工 {cleared} 条";
            }

            return new WorkIntakePullResult
            {
                Success = fail == 0,
                IntakeProfileId = profile.Id,
                Fetched = items.Count,
                Succeeded = ok,
                Failed = fail,
                Results = results,
                Message = message
            };
        }

        public async Task<int> ClearUnstartedIfConfiguredAsync(
            long intakeProfileId,
            IReadOnlyCollection<long> keepWorkOrderIds,
            string? @operator,
            CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            var profile = await db.WorkIntakeProfiles.AsNoTracking()
                .FirstOrDefaultAsync(p => p.Id == intakeProfileId, ct);
            if (profile == null || !profile.ClearUnstartedOnReceive)
                return 0;

            var cleanup = scope.ServiceProvider.GetRequiredService<IWorkOrderQueueCleanupService>();
            return await cleanup.CancelUnstartedAsync(
                profile.ProductionLineId,
                profile.StationId,
                keepWorkOrderIds,
                @operator,
                $"intake:{intakeProfileId}",
                ct);
        }

        private static async Task<ProcessSheetDownloadResult?> TryDownloadProcessSheetAsync(
            IServiceScope scope,
            string deviceName,
            Dictionary<string, string>? attrs,
            string? @operator,
            string? reason,
            CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(deviceName) || attrs == null || attrs.Count == 0)
                return null;

            var sheets = scope.ServiceProvider.GetRequiredService<IProcessSheetService>();
            return await sheets.DownloadAsync(new ProcessSheetMatchRequest
            {
                DeviceName = deviceName,
                Attributes = attrs,
                Operator = @operator ?? "work_intake",
                Reason = reason,
                AllowUnconfiguredAddresses = false
            }, ct);
        }

        /// <summary>按设备范围匹配并下发工艺参数表</summary>
        private static async Task<(bool SheetOk, long? RecipeTaskId, string? Message)> ScopedDownloadPreferSheetAsync(
            IServiceScope scope,
            long workOrderId,
            string deviceScope,
            WorkOrderReceiveRequest mapped,
            CancellationToken ct)
        {
            var workOrders = scope.ServiceProvider.GetRequiredService<IWorkOrderManagementService>();
            var attrs = mapped.Attributes ?? await workOrders.GetAttributesAsync(workOrderId, ct);

            var sheet = await TryDownloadProcessSheetAsync(
                scope, deviceScope, attrs,
                mapped.Operator ?? "work_intake",
                $"intake receive {mapped.OrderNo}",
                ct);
            if (sheet != null && sheet.Success)
            {
                return (true, null, $"工艺参数表下发成功 Sheet#{sheet.Match.SheetId} Row#{sheet.Match.RowId}");
            }

            var sheetMsg = sheet?.Message ?? "未匹配工艺参数表";
            return (false, null, sheetMsg);
        }

        private static string NormalizePullMethod(string? method)
        {
            var m = (method ?? "GET").Trim().ToUpperInvariant();
            return m is "POST" ? "POST" : "GET";
        }

        /// <summary>仅 baseUrl + path（POST 用；参数放 Body）</summary>
        private static string BuildPullUrlBase(WorkIntakePullConfig pull)
        {
            var baseUrl = pull.BaseUrl.Trim().TrimEnd('/');
            var path = string.IsNullOrWhiteSpace(pull.Path) ? "" : (pull.Path!.StartsWith('/') ? pull.Path : "/" + pull.Path);
            return baseUrl + path;
        }

        private static string BuildPullUrl(WorkIntakePullConfig pull)
        {
            var url = BuildPullUrlBase(pull);
            if (pull.Query == null || pull.Query.Count == 0) return url;
            var qs = string.Join("&", pull.Query
                .Where(kv => !string.IsNullOrWhiteSpace(kv.Key))
                .Select(kv => $"{Uri.EscapeDataString(kv.Key)}={Uri.EscapeDataString(kv.Value ?? "")}"));
            return string.IsNullOrEmpty(qs) ? url : url + (url.Contains('?') ? "&" : "?") + qs;
        }

        /// <summary>POST Body：静态 Body + Query（含 pull-now 覆盖），Body 同名覆盖 Query</summary>
        private static Dictionary<string, string> MergePullBodyFields(WorkIntakePullConfig pull)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            void Merge(Dictionary<string, string>? src)
            {
                if (src == null) return;
                foreach (var kv in src)
                {
                    if (string.IsNullOrWhiteSpace(kv.Key)) continue;
                    map[kv.Key.Trim()] = kv.Value ?? "";
                }
            }
            Merge(pull.Query);
            Merge(pull.Body);
            return map;
        }

        private static void ApplyPullAuth(HttpRequestMessage request, WorkIntakePullConfig pull)
        {
            var type = (pull.AuthType ?? "None").Trim();
            if (string.Equals(type, "Bearer", StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(pull.AuthValue))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", pull.AuthValue.Trim());
                return;
            }
            if (string.Equals(type, "Basic", StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(pull.AuthValue))
            {
                var token = Convert.ToBase64String(Encoding.UTF8.GetBytes(pull.AuthValue.Trim()));
                request.Headers.Authorization = new AuthenticationHeaderValue("Basic", token);
                return;
            }
            if (string.Equals(type, "Header", StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(pull.AuthHeader))
            {
                request.Headers.TryAddWithoutValidation(pull.AuthHeader!, pull.AuthValue ?? "");
            }
        }

        private static List<JsonElement> ExtractItems(JsonElement root, string? path)
        {
            var node = root;
            if (!string.IsNullOrWhiteSpace(path))
            {
                foreach (var part in path.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    if (node.ValueKind != JsonValueKind.Object || !node.TryGetProperty(part, out node))
                        return new List<JsonElement>();
                }
            }
            else
            {
                if (node.ValueKind == JsonValueKind.Object)
                {
                    if (node.TryGetProperty("data", out var data)) node = data;
                    else if (node.TryGetProperty("items", out var items)) node = items;
                    else if (node.TryGetProperty("Data", out var data2)) node = data2;
                    else if (node.TryGetProperty("Items", out var items2)) node = items2;
                }
            }

            if (node.ValueKind == JsonValueKind.Array)
                return node.EnumerateArray().Select(x => x.Clone()).ToList();
            if (node.ValueKind is JsonValueKind.Object or JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False)
                return new List<JsonElement> { node.Clone() };
            return new List<JsonElement>();
        }

        private static string Truncate(string s, int max) =>
            s.Length <= max ? s : s[..max] + "...";

        private static WorkIntakeReceiveResult ReceiveFail(long id, string? device, string msg) => new()
        {
            Success = false,
            IntakeProfileId = id,
            DeviceScope = device,
            Message = msg
        };

        private static WorkIntakeResolveResult Fail(long id, string? device, string msg) => new()
        {
            Success = false,
            IntakeProfileId = id,
            DeviceScope = device,
            Message = msg
        };

        private static void Validate(UpsertWorkIntakeProfileRequest req)
        {
            if (string.IsNullOrWhiteSpace(req.Name))
                throw new ArgumentException("名称不能为空");
            var channel = NormalizeChannel(req.ChannelType);
            req.ChannelType = channel;
            var hasDevice = !string.IsNullOrWhiteSpace(req.DeviceName);
            var hasStation = req.StationId.HasValue && req.StationId.Value > 0;
            if (!hasDevice && !hasStation)
                throw new ArgumentException("设备名 deviceName 与工位 stationId 至少填写其一");

            // DeviceSignal + 信号映射：可不配导入映射；但要生成信号 + 工单类型 + 映射行
            var signalMapping = req.SignalMapping
                ?? WorkIntakeSignalMappingParser.Parse(req.SignalMappingJson);
            if (channel == "DeviceSignal" && WorkIntakeSignalMappingParser.HasUsableMappings(signalMapping))
            {
                if (!(req.SignalConfigId is > 0))
                    throw new ArgumentException("设备信号收单请配置「生成信号」(signalConfigId)，用于触发与反写");
                req.ImportMappingId = null; // 明确不需要导入映射
            }
        }

        private static async Task EnsureRefsAsync(DeviceCollectionDbContext db, UpsertWorkIntakeProfileRequest req, CancellationToken ct)
        {
            if (req.ProductMatchProfileId.HasValue && req.ProductMatchProfileId.Value > 0)
            {
                if (!await db.ProductMatchProfiles.AnyAsync(p => p.Id == req.ProductMatchProfileId.Value, ct))
                    throw new ArgumentException("产品匹配方案不存在");
            }
            if (req.RecipeMatchProfileId.HasValue && req.RecipeMatchProfileId.Value > 0)
            {
                var template = await db.ProcessRecipes.AsNoTracking()
                    .FirstOrDefaultAsync(r => r.Id == req.RecipeMatchProfileId.Value, ct)
                    ?? throw new ArgumentException("工艺模板不存在");
                if (!string.Equals(template.RecipeKind, "Template", StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException("工艺匹配方案须绑定 Template（参数模板），不能绑取值方案 Specific");
            }
            if (req.ImportMappingId.HasValue && req.ImportMappingId.Value > 0)
            {
                if (!await db.WorkOrderImportProfiles.AnyAsync(p => p.Id == req.ImportMappingId.Value, ct))
                    throw new ArgumentException("导入映射不存在");
            }
            if (req.StationId.HasValue && req.StationId.Value > 0)
            {
                if (!await db.Stations.AnyAsync(s => s.Id == req.StationId.Value, ct))
                    throw new ArgumentException("工位不存在");
            }
            if (req.ProductionLineId.HasValue && req.ProductionLineId.Value > 0)
            {
                if (!await db.ProductionLines.AnyAsync(l => l.Id == req.ProductionLineId.Value, ct))
                    throw new ArgumentException("产线不存在");
            }
        }

        private static WorkIntakeProfile MapNew(UpsertWorkIntakeProfileRequest req)
        {
            var e = new WorkIntakeProfile { CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
            Apply(e, req);
            return e;
        }

        private static void Apply(WorkIntakeProfile e, UpsertWorkIntakeProfileRequest req)
        {
            e.Name = req.Name.Trim();
            e.ChannelType = NormalizeChannel(req.ChannelType);
            e.ProductionLineId = req.ProductionLineId;
            e.DeviceName = string.IsNullOrWhiteSpace(req.DeviceName) ? null : req.DeviceName.Trim();
            e.StationId = req.StationId;
            e.Enable = req.Enable;
            e.ImportMappingId = req.ImportMappingId;
            e.SignalConfigId = req.SignalConfigId;
            if (req.SignalMapping != null)
                e.SignalMappingJson = WorkIntakeSignalMappingParser.Serialize(req.SignalMapping);
            else
                e.SignalMappingJson = req.SignalMappingJson;
            e.ProductMatchProfileId = req.ProductMatchProfileId;
            e.RecipeMatchProfileId = req.RecipeMatchProfileId;
            if (req.PullConfig != null)
                e.PullConfigJson = WorkIntakePullConfigParser.Serialize(req.PullConfig);
            else
                e.PullConfigJson = req.PullConfigJson;
            e.DownloadOnMatch = req.DownloadOnMatch;
            e.ClearUnstartedOnReceive = req.ClearUnstartedOnReceive;
            e.TraceMode = global::FanucDataCollector.Services.TraceModes.Normalize(req.TraceMode);
            e.Description = req.Description;
            e.UpdatedAt = DateTime.UtcNow;
        }

        private static string NormalizeChannel(string? v)
        {
            var s = (v ?? "DeviceSignal").Trim();
            return s switch
            {
                "PushApi" or "PullApi" or "FileImport" or "DeviceSignal" => s,
                _ => throw new ArgumentException("channelType 仅支持 PushApi/PullApi/FileImport/DeviceSignal")
            };
        }
    }
}
