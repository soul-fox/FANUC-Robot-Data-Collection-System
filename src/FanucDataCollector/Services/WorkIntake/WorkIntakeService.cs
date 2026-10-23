using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using FanucDataCollector.Data;
using FanucDataCollector.Data.Entities;
using FanucDataCollector.Services.ProductMatch;
using FanucDataCollector.Services.Sheets;
using FanucDataCollector.Services.Upstream;
using FanucDataCollector.Services.WorkOrder;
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
                if (overrides.Query != null && overrides.Query.Count > 0)
                {
                    pull.Query ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var kv in overrides.Query)
                    {
                        if (string.IsNullOrWhiteSpace(kv.Key)) continue;
                        pull.Query[kv.Key.Trim()] = kv.Value ?? "";
                    }
                }
            }

            var client = httpFactory.CreateClient("WorkIntakePull");
            var url = BuildPullUrl(pull);
            using var request = new HttpRequestMessage(
                new HttpMethod(string.IsNullOrWhiteSpace(pull.Method) ? "GET" : pull.Method.Trim().ToUpperInvariant()),
                url);
            ApplyPullAuth(request, pull);
            if (pull.Headers != null)
            {
                foreach (var h in pull.Headers)
                {
                    if (!string.IsNullOrWhiteSpace(h.Key))
                        request.Headers.TryAddWithoutValidation(h.Key, h.Value ?? "");
                }
            }

            _logger.LogInformation("【工单入口】Pull 开始 Intake={Id} Url={Url}", profile.Id, url);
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

            return new WorkIntakePullResult
            {
                Success = fail == 0,
                IntakeProfileId = profile.Id,
                Fetched = items.Count,
                Succeeded = ok,
                Failed = fail,
                Results = results,
                Message = $"拉取 {items.Count} 条，成功 {ok}，失败 {fail}"
            };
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

        private static string BuildPullUrl(WorkIntakePullConfig pull)
        {
            var baseUrl = pull.BaseUrl.Trim().TrimEnd('/');
            var path = string.IsNullOrWhiteSpace(pull.Path) ? "" : (pull.Path!.StartsWith('/') ? pull.Path : "/" + pull.Path);
            var url = baseUrl + path;
            if (pull.Query == null || pull.Query.Count == 0) return url;
            var qs = string.Join("&", pull.Query
                .Where(kv => !string.IsNullOrWhiteSpace(kv.Key))
                .Select(kv => $"{Uri.EscapeDataString(kv.Key)}={Uri.EscapeDataString(kv.Value ?? "")}"));
            return string.IsNullOrEmpty(qs) ? url : url + (url.Contains('?') ? "&" : "?") + qs;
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
            e.ProductMatchProfileId = req.ProductMatchProfileId;
            e.RecipeMatchProfileId = req.RecipeMatchProfileId;
            if (req.PullConfig != null)
                e.PullConfigJson = WorkIntakePullConfigParser.Serialize(req.PullConfig);
            else
                e.PullConfigJson = req.PullConfigJson;
            e.DownloadOnMatch = req.DownloadOnMatch;
            e.TraceMode = global::FanucDataCollector.Services.TraceModes.Normalize(req.TraceMode);
            e.Description = req.Description;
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
