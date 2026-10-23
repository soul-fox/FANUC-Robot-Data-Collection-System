using FanucDataCollector.Controllers.Models;
using FanucDataCollector.Data;
using FanucDataCollector.Data.Entities;
using FanucDataCollector.Options;
using FanucDataCollector.Options.Fanuc;
using FanucDataCollector.Services.Write;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace FanucDataCollector.Services.Recipe
{
    public class RecipeDownloadService : IRecipeDownloadService
    {
        private static readonly HashSet<string> NumericTypes = new(StringComparer.OrdinalIgnoreCase)
            { "R", "GI", "GO" };
        private static readonly HashSet<string> BoolTypes = new(StringComparer.OrdinalIgnoreCase)
            { "DI", "DO", "UO" };
        private static readonly HashSet<string> SiemensAreas = new(StringComparer.OrdinalIgnoreCase)
            { "DB", "I", "Q", "M" };
        private static readonly HashSet<string> SiemensNumericDataTypes = new(StringComparer.OrdinalIgnoreCase)
            { "Int", "DInt", "Real" };

        private readonly IServiceScopeFactory _scopeFactory;
        private readonly IRobotWriteService _writeService;
        private readonly ModulesOptions _modules;
        private readonly ILogger<RecipeDownloadService> _logger;

        public RecipeDownloadService(
            IServiceScopeFactory scopeFactory,
            IRobotWriteService writeService,
            IOptions<ModulesOptions> modules,
            ILogger<RecipeDownloadService> logger)
        {
            _scopeFactory = scopeFactory;
            _writeService = writeService;
            _modules = modules.Value;
            _logger = logger;
        }

        private DeviceCollectionDbContext Db(IServiceScope scope) =>
            scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();

        public async Task<RecipeMatchResult> MatchAsync(
            long productTypeId,
            IDictionary<string, string>? attributes,
            long? templateRecipeId = null,
            CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = Db(scope);
            var attrs = NormalizeAttributes(attributes);

            var recipes = await db.ProcessRecipes.AsNoTracking()
                .Include(r => r.MatchConditions)
                .Where(r => r.Enable && r.ProductTypeId == productTypeId)
                .ToListAsync(ct);

            if (templateRecipeId.HasValue && templateRecipeId.Value > 0)
            {
                var tid = templateRecipeId.Value;
                recipes = recipes
                    .Where(r =>
                        (string.Equals(r.RecipeKind, "Specific", StringComparison.OrdinalIgnoreCase)
                         && r.ParentRecipeId == tid)
                        || r.Id == tid)
                    .ToList();
            }

            // 特定配方（取值方案）：须满足全部匹配条件；模板作为回退
            var specificMatched = recipes
                .Where(r => string.Equals(r.RecipeKind, "Specific", StringComparison.OrdinalIgnoreCase))
                .Where(r => r.MatchConditions.Count == 0 || MatchesAll(r.MatchConditions, attrs))
                .OrderByDescending(r => r.MatchConditions.Count > 0 ? 1 : 0) // 有条件的更优先
                .ThenByDescending(r => r.Priority)
                .ThenByDescending(r => r.Version)
                .ThenByDescending(r => r.Id)
                .ToList();

            var templateMatched = recipes
                .Where(r => !string.Equals(r.RecipeKind, "Specific", StringComparison.OrdinalIgnoreCase))
                .Where(r => r.MatchConditions.Count == 0 || MatchesAll(r.MatchConditions, attrs))
                .OrderByDescending(r => r.Priority)
                .ThenByDescending(r => r.Version)
                .ThenByDescending(r => r.Id)
                .ToList();

            // 优先特定，其次通用
            var matched = specificMatched.Concat(templateMatched).ToList();
            var best = matched.FirstOrDefault();
            var scopeHint = templateRecipeId.HasValue && templateRecipeId.Value > 0
                ? $"（模板#{templateRecipeId}）"
                : "";

            return new RecipeMatchResult
            {
                Recipe = best,
                Candidates = matched,
                Message = best == null
                    ? $"未匹配到启用的工艺配方{scopeHint}（取值方案或模板）"
                    : $"匹配到{(string.Equals(best.RecipeKind, "Specific", StringComparison.OrdinalIgnoreCase) ? "取值方案" : "模板")} {best.Name} (v{best.Version}, priority={best.Priority}){scopeHint}"
            };
        }

        public async Task<RecipePreviewResult> PreviewAsync(RecipeDownloadRequest req, CancellationToken ct = default)
        {
            var recipe = await ResolveRecipeAsync(req, ct);
            var commands = await BuildPreviewCommandsAsync(recipe.Id, ct);
            EnforceDeviceScopePolicy(req, commands, preview: true);
            commands = ApplyDeviceScope(commands, req.DeviceScope);
            return new RecipePreviewResult
            {
                RecipeId = recipe.Id,
                RecipeName = recipe.Name,
                Commands = commands
            };
        }

        public async Task<RecipeDownloadTask> DownloadAsync(RecipeDownloadRequest req, CancellationToken ct = default)
        {
            var recipe = await ResolveRecipeAsync(req, ct);
            var commands = await BuildPreviewCommandsAsync(recipe.Id, ct);
            EnforceDeviceScopePolicy(req, commands, preview: false);
            commands = ApplyDeviceScope(commands, req.DeviceScope);
            if (commands.Count == 0)
            {
                var scopeHint = string.IsNullOrWhiteSpace(req.DeviceScope)
                    ? "配方无参数项"
                    : $"设备范围 [{req.DeviceScope.Trim()}] 下无参数项";
                throw new InvalidOperationException($"{scopeHint}，无法下发");
            }

            var strategy = NormalizeStrategy(req.FailureStrategy);
            var deviceScope = string.IsNullOrWhiteSpace(req.DeviceScope) ? null : req.DeviceScope.Trim();

            using var scope = _scopeFactory.CreateScope();
            var db = Db(scope);

            var task = new RecipeDownloadTask
            {
                RecipeId = recipe.Id,
                TriggerSource = string.IsNullOrWhiteSpace(req.TriggerSource) ? "manual" : req.TriggerSource.Trim(),
                WorkOrderId = req.WorkOrderId,
                ProductTypeId = recipe.ProductTypeId,
                DeviceScope = deviceScope,
                Status = "Running",
                FailureStrategy = strategy,
                Operator = req.Operator,
                Reason = req.Reason,
                CreatedAt = DateTime.UtcNow
            };
            db.RecipeDownloadTasks.Add(task);
            await db.SaveChangesAsync(ct);

            var itemEntities = new List<RecipeDownloadTaskItem>();
            foreach (var cmd in commands)
            {
                itemEntities.Add(new RecipeDownloadTaskItem
                {
                    TaskId = task.Id,
                    SignalConfigId = cmd.SignalConfigId ?? 0,
                    DeviceName = cmd.DeviceName,
                    DeviceType = cmd.DeviceType,
                    AddressType = cmd.AddressType,
                    Address = cmd.Address,
                    IntendedValue = cmd.ValueText,
                    Success = false,
                    Message = cmd.Resolvable ? null : cmd.Message,
                    ErrorCode = cmd.Resolvable ? null : ErrorCodes.InvalidParameter,
                    ClientTag = cmd.SignalConfigId.HasValue
                        ? $"recipe:{recipe.Id}:sig:{cmd.SignalConfigId}"
                        : $"recipe:{recipe.Id}:custom:{cmd.DeviceName}:{cmd.AddressType}:{cmd.Address}",
                    CreatedAt = DateTime.UtcNow
                });
            }
            db.RecipeDownloadTaskItems.AddRange(itemEntities);
            await db.SaveChangesAsync(ct);

            // 预览命令上的 FromSignalConfig 映射到是否允许未配置地址
            var allowUnconfiguredByDevice = commands
                .Where(c => c.Resolvable)
                .GroupBy(c => c.DeviceName, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Any(c => !c.FromSignalConfig), StringComparer.OrdinalIgnoreCase);

            // 先标记不可解析项
            var unresolved = itemEntities.Where(i => !string.IsNullOrEmpty(i.ErrorCode)).ToList();
            if (unresolved.Count > 0 && string.Equals(strategy, "Interlock", StringComparison.OrdinalIgnoreCase))
            {
                task.Status = "Failed";
                task.Message = $"存在 {unresolved.Count} 条不可解析参数，互锁策略已中止下发";
                task.CompletedAt = DateTime.UtcNow;
                await db.SaveChangesAsync(ct);
                return await GetTaskAsync(task.Id, ct) ?? task;
            }

            var byDevice = itemEntities
                .Where(i => string.IsNullOrEmpty(i.ErrorCode))
                .GroupBy(i => i.DeviceName, StringComparer.OrdinalIgnoreCase);

            foreach (var group in byDevice)
            {
                var deviceName = group.Key;
                var writeItems = new List<RobotWriteItemRequest>();
                var mapped = new List<(RecipeDownloadTaskItem item, RobotWriteItemRequest req)>();

                foreach (var item in group)
                {
                    if (!TryBuildWriteItem(item, out var writeReq, out var err))
                    {
                        item.Success = false;
                        item.Message = err;
                        item.ErrorCode = ErrorCodes.InvalidParameter;
                        if (string.Equals(strategy, "Interlock", StringComparison.OrdinalIgnoreCase))
                        {
                            task.Status = "Failed";
                            task.Message = $"设备 {deviceName} 参数解析失败（互锁）: {err}";
                            task.CompletedAt = DateTime.UtcNow;
                            await db.SaveChangesAsync(ct);
                            return await GetTaskAsync(task.Id, ct) ?? task;
                        }
                        continue;
                    }
                    writeItems.Add(writeReq);
                    mapped.Add((item, writeReq));
                }

                if (writeItems.Count == 0) continue;

                allowUnconfiguredByDevice.TryGetValue(deviceName, out var allowUnconfigured);

                try
                {
                    var result = await _writeService.WriteBatchAsync(deviceName, new RobotWriteBatchRequest
                    {
                        Commands = writeItems,
                        AllowUnconfiguredAddresses = allowUnconfigured,
                        Operator = req.Operator,
                        Reason = req.Reason ?? $"RecipeDownload#{task.Id}"
                    }, ct);

                    for (var i = 0; i < mapped.Count; i++)
                    {
                        var (item, _) = mapped[i];
                        var r = i < result.Results.Count ? result.Results[i] : null;
                        item.Success = r?.Success == true;
                        item.Message = r?.Message;
                        item.ErrorCode = r?.ErrorCode;
                    }

                    if (!result.Success && string.Equals(strategy, "Interlock", StringComparison.OrdinalIgnoreCase))
                    {
                        task.Status = "Failed";
                        task.Message = $"设备 {deviceName} 写入失败（互锁）";
                        task.CompletedAt = DateTime.UtcNow;
                        await db.SaveChangesAsync(ct);
                        return await GetTaskAsync(task.Id, ct) ?? task;
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "工艺下发写设备失败 Device={Device} Task={TaskId}", deviceName, task.Id);
                    foreach (var (item, _) in mapped)
                    {
                        item.Success = false;
                        item.Message = ex.Message;
                        item.ErrorCode = ex is RobotWriteException rwe ? rwe.ErrorCode : ErrorCodes.WriteFailed;
                    }
                    if (string.Equals(strategy, "Interlock", StringComparison.OrdinalIgnoreCase))
                    {
                        task.Status = "Failed";
                        task.Message = $"设备 {deviceName} 写入异常（互锁）: {ex.Message}";
                        task.CompletedAt = DateTime.UtcNow;
                        await db.SaveChangesAsync(ct);
                        return await GetTaskAsync(task.Id, ct) ?? task;
                    }
                }
            }

            await db.SaveChangesAsync(ct);

            var allItems = await db.RecipeDownloadTaskItems.Where(i => i.TaskId == task.Id).ToListAsync(ct);
            var ok = allItems.Count(i => i.Success);
            var fail = allItems.Count - ok;
            task.CompletedAt = DateTime.UtcNow;
            if (fail == 0)
            {
                task.Status = "Succeeded";
                task.Message = $"全部成功（{ok}）";
            }
            else if (ok == 0)
            {
                task.Status = "Failed";
                task.Message = $"全部失败（{fail}）";
            }
            else
            {
                task.Status = "PartialFailed";
                task.Message = $"部分失败：成功 {ok}，失败 {fail}";
            }
            await db.SaveChangesAsync(ct);
            return await GetTaskAsync(task.Id, ct) ?? task;
        }

        public async Task<RecipeDownloadTask?> GetTaskAsync(long taskId, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = Db(scope);
            return await db.RecipeDownloadTasks.AsNoTracking()
                .Include(t => t.Items.OrderBy(i => i.Id))
                .FirstOrDefaultAsync(t => t.Id == taskId, ct);
        }

        public async Task<(int total, List<RecipeDownloadTask> items)> ListTasksAsync(
            long? workOrderId, long? recipeId, int limit, int offset, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = Db(scope);
            var q = db.RecipeDownloadTasks.AsNoTracking().AsQueryable();
            if (workOrderId.HasValue) q = q.Where(t => t.WorkOrderId == workOrderId.Value);
            if (recipeId.HasValue) q = q.Where(t => t.RecipeId == recipeId.Value);
            var total = await q.CountAsync(ct);
            limit = Math.Clamp(limit, 1, 200);
            offset = Math.Max(0, offset);
            var items = await q.OrderByDescending(t => t.Id)
                .Skip(offset).Take(limit)
                .ToListAsync(ct);
            return (total, items);
        }

        public async Task<RecipeDownloadTask> RetryAsync(long taskId, string? @operator, string? reason, CancellationToken ct = default)
        {
            var old = await GetTaskAsync(taskId, ct) ?? throw new KeyNotFoundException("下发任务不存在");
            if (old.RecipeId == null)
                throw new InvalidOperationException("原任务无配方 ID，无法重试");

            // 旧任务未存 DeviceScope 时，从明细设备推断（单设备则回填，多设备保持全量并走策略）
            var deviceScope = old.DeviceScope;
            if (string.IsNullOrWhiteSpace(deviceScope) && old.Items != null)
            {
                var devices = old.Items
                    .Select(i => i.DeviceName)
                    .Where(n => !string.IsNullOrWhiteSpace(n))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
                if (devices.Count == 1)
                    deviceScope = devices[0];
            }

            return await DownloadAsync(new RecipeDownloadRequest
            {
                RecipeId = old.RecipeId,
                WorkOrderId = old.WorkOrderId,
                ProductTypeId = old.ProductTypeId,
                DeviceScope = deviceScope,
                // 原任务有范围则重试必须保持；无范围则尊重全局 Require 开关
                RequireDeviceScope = !string.IsNullOrWhiteSpace(deviceScope) ? true : null,
                TriggerSource = "retry",
                FailureStrategy = old.FailureStrategy,
                Operator = @operator ?? old.Operator,
                Reason = reason ?? $"Retry of task #{taskId}"
            }, ct);
        }

        private async Task<ProcessRecipe> ResolveRecipeAsync(RecipeDownloadRequest req, CancellationToken ct)
        {
            if (req.RecipeId.HasValue && req.RecipeId.Value > 0)
            {
                using var scope = _scopeFactory.CreateScope();
                var db = Db(scope);
                var recipe = await db.ProcessRecipes.AsNoTracking()
                    .FirstOrDefaultAsync(r => r.Id == req.RecipeId.Value, ct)
                    ?? throw new KeyNotFoundException("配方不存在");
                if (!recipe.Enable)
                    throw new InvalidOperationException("配方未启用");
                return recipe;
            }

            if (!req.ProductTypeId.HasValue || req.ProductTypeId.Value <= 0)
                throw new InvalidOperationException("请指定 recipeId 或 productTypeId");

            var match = await MatchAsync(req.ProductTypeId.Value, req.Attributes, req.TemplateRecipeId, ct);
            return match.Recipe ?? throw new InvalidOperationException(match.Message ?? "未匹配到配方");
        }

        private void EnforceDeviceScopePolicy(
            RecipeDownloadRequest req,
            List<RecipePreviewCommand> commands,
            bool preview)
        {
            var require = req.RequireDeviceScope ?? _modules.RecipeRequireDeviceScope;
            var hasScope = !string.IsNullOrWhiteSpace(req.DeviceScope);
            if (require && !hasScope)
            {
                throw new InvalidOperationException(
                    "已启用「强制设备范围」，禁止全量下发。请指定 deviceScope，或经工单入口/触发动作携带设备范围。");
            }

            var deviceCount = commands
                .Select(c => c.DeviceName)
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count();

            if (!hasScope && deviceCount > 1)
            {
                _logger.LogWarning(
                    "【工艺下发】未指定 DeviceScope，将{Action} {Count} 台设备（旧全量行为）。建议配置入口设备范围或 Modules.RecipeRequireDeviceScope=true",
                    preview ? "预览" : "写入", deviceCount);
            }
        }

        private async Task<List<RecipePreviewCommand>> BuildPreviewCommandsAsync(long recipeId, CancellationToken ct)
        {
            using var scope = _scopeFactory.CreateScope();
            var mgmt = scope.ServiceProvider.GetRequiredService<IRecipeManagementService>();
            var db = Db(scope);

            var effective = await mgmt.ListEffectiveParametersAsync(recipeId, ct);
            // 转为虚拟参数行再解析设备
            var parameters = effective.Select(e => new RecipeParameter
            {
                Id = e.Id ?? 0,
                RecipeId = recipeId,
                SourceParameterId = e.SourceParameterId ?? e.TemplateParameterId,
                SignalConfigId = e.SignalConfigId,
                DeviceName = e.DeviceName,
                AddressType = e.AddressType,
                Address = e.Address,
                SignalLabel = e.SignalLabel,
                ValueText = e.ValueText,
                SortOrder = e.SortOrder
            }).ToList();

            var signalIds = parameters
                .Where(p => p.SignalConfigId.HasValue && p.SignalConfigId.Value > 0)
                .Select(p => p.SignalConfigId!.Value)
                .Distinct()
                .ToList();
            var fanucSignals = signalIds.Count == 0
                ? new Dictionary<long, FanucSignalConfig>()
                : await db.SignalFanucConfigs.AsNoTracking()
                    .Where(s => signalIds.Contains(s.Id))
                    .ToDictionaryAsync(s => s.Id, ct);

            var remainingIds = signalIds.Where(id => !fanucSignals.ContainsKey(id)).ToList();
            var siemensSignals = remainingIds.Count == 0
                ? new Dictionary<long, Options.Siemens.SiemensSignalConfig>()
                : await db.SignalSiemensConfigs.AsNoTracking()
                    .Where(s => remainingIds.Contains(s.Id))
                    .ToDictionaryAsync(s => s.Id, ct);

            var deviceIds = fanucSignals.Values.Select(s => s.DeviceConfigId)
                .Concat(siemensSignals.Values.Select(s => s.DeviceConfigId))
                .Distinct()
                .ToList();
            var devicesById = deviceIds.Count == 0
                ? new Dictionary<long, Options.DeviceConfigDto>()
                : await db.DeviceConfigs.AsNoTracking()
                    .Where(d => deviceIds.Contains(d.Id))
                    .ToDictionaryAsync(d => d.Id, ct);

            var customDeviceNames = parameters
                .Where(p => !p.SignalConfigId.HasValue || p.SignalConfigId.Value <= 0)
                .Select(p => p.DeviceName)
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            var devicesByName = customDeviceNames.Count == 0
                ? new Dictionary<string, Options.DeviceConfigDto>(StringComparer.OrdinalIgnoreCase)
                : (await db.DeviceConfigs.AsNoTracking()
                    .Where(d => customDeviceNames.Contains(d.DeviceName))
                    .ToListAsync(ct))
                  .GroupBy(d => d.DeviceName, StringComparer.OrdinalIgnoreCase)
                  .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var list = new List<RecipePreviewCommand>();
            foreach (var p in parameters)
            {
                if (p.SignalConfigId.HasValue && p.SignalConfigId.Value > 0)
                {
                    if (fanucSignals.TryGetValue(p.SignalConfigId.Value, out var sig))
                    {
                        if (!devicesById.TryGetValue(sig.DeviceConfigId, out var device))
                        {
                            list.Add(new RecipePreviewCommand
                            {
                                SignalConfigId = p.SignalConfigId,
                                SignalName = p.SignalLabel ?? sig.SignalName,
                                AddressType = sig.AddressType,
                                Address = sig.Address,
                                ValueText = p.ValueText,
                                FromSignalConfig = true,
                                Resolvable = false,
                                Message = "信号关联设备不存在"
                            });
                            continue;
                        }

                        var ok = IsSupportedAddressType(sig.AddressType, device.DeviceType, null);
                        list.Add(new RecipePreviewCommand
                        {
                            SignalConfigId = p.SignalConfigId,
                            SignalName = p.SignalLabel ?? sig.SignalName,
                            DeviceName = device.DeviceName,
                            DeviceType = device.DeviceType,
                            AddressType = sig.AddressType,
                            Address = sig.Address,
                            ValueText = p.ValueText,
                            FromSignalConfig = true,
                            Resolvable = ok,
                            Message = ok ? null : $"地址类型 {sig.AddressType} 暂不支持工艺下发"
                        });
                        continue;
                    }

                    if (siemensSignals.TryGetValue(p.SignalConfigId.Value, out var s7))
                    {
                        if (!devicesById.TryGetValue(s7.DeviceConfigId, out var device))
                        {
                            list.Add(new RecipePreviewCommand
                            {
                                SignalConfigId = p.SignalConfigId,
                                SignalName = p.SignalLabel ?? s7.SignalName,
                                AddressType = s7.AddressType,
                                Address = s7.StartByte,
                                ValueText = p.ValueText,
                                FromSignalConfig = true,
                                Resolvable = false,
                                Message = "信号关联设备不存在"
                            });
                            continue;
                        }

                        var ok = IsSupportedAddressType(s7.AddressType, device.DeviceType, s7.DataType);
                        list.Add(new RecipePreviewCommand
                        {
                            SignalConfigId = p.SignalConfigId,
                            SignalName = p.SignalLabel ?? s7.SignalName,
                            DeviceName = device.DeviceName,
                            DeviceType = device.DeviceType,
                            AddressType = s7.AddressType,
                            Address = s7.StartByte,
                            DbNumber = s7.DbNumber,
                            StartByte = s7.StartByte,
                            Bit = s7.Bit,
                            DataType = s7.DataType,
                            AddressRaw = DeviceSignalMapper.BuildSiemensAddressRaw(s7),
                            ValueText = p.ValueText,
                            FromSignalConfig = true,
                            Resolvable = ok,
                            Message = ok ? null : $"西门子地址 {s7.AddressType}/{s7.DataType} 暂不支持工艺下发"
                        });
                        continue;
                    }

                    list.Add(new RecipePreviewCommand
                    {
                        SignalConfigId = p.SignalConfigId,
                        ValueText = p.ValueText,
                        FromSignalConfig = true,
                        Resolvable = false,
                        Message = "信号配置不存在"
                    });
                    continue;
                }

                var deviceName = p.DeviceName?.Trim() ?? string.Empty;
                var addressType = p.AddressType?.Trim() ?? string.Empty;
                var address = p.Address ?? 0;
                if (string.IsNullOrEmpty(deviceName) || string.IsNullOrEmpty(addressType))
                {
                    list.Add(new RecipePreviewCommand
                    {
                        SignalName = p.SignalLabel ?? "自定义",
                        DeviceName = deviceName,
                        AddressType = addressType,
                        Address = address,
                        ValueText = p.ValueText,
                        FromSignalConfig = false,
                        Resolvable = false,
                        Message = "自定义参数缺少设备名/地址类型"
                    });
                    continue;
                }

                if (!devicesByName.TryGetValue(deviceName, out var customDevice))
                {
                    list.Add(new RecipePreviewCommand
                    {
                        SignalName = p.SignalLabel ?? "自定义",
                        DeviceName = deviceName,
                        AddressType = addressType,
                        Address = address,
                        ValueText = p.ValueText,
                        FromSignalConfig = false,
                        Resolvable = false,
                        Message = $"设备 {deviceName} 不存在"
                    });
                    continue;
                }

                var customOk = IsSupportedAddressType(addressType, customDevice.DeviceType, null);
                if (string.Equals(customDevice.DeviceType, "SIEMENS_S7", StringComparison.OrdinalIgnoreCase))
                {
                    if (address < 0) customOk = false;
                }
                else if (address <= 0)
                {
                    customOk = false;
                }

                list.Add(new RecipePreviewCommand
                {
                    SignalName = p.SignalLabel ?? $"{addressType}[{address}]",
                    DeviceName = customDevice.DeviceName,
                    DeviceType = customDevice.DeviceType,
                    AddressType = addressType.ToUpperInvariant(),
                    Address = address,
                    StartByte = address,
                    ValueText = p.ValueText,
                    FromSignalConfig = false,
                    Resolvable = customOk,
                    Message = customOk ? null : $"地址类型 {addressType} 暂不支持工艺下发"
                });
            }

            return list;
        }

        private static bool MatchesAll(IEnumerable<RecipeMatchCondition> conditions, IDictionary<string, string> attrs)
        {
            foreach (var c in conditions.OrderBy(x => x.DisplayOrder))
            {
                attrs.TryGetValue(c.AttributeKey, out var actual);
                actual ??= string.Empty;
                var expected = c.AttributeValue ?? string.Empty;
                var op = (c.Operator ?? "eq").Trim().ToLowerInvariant();

                var pass = op switch
                {
                    "ne" => !string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase),
                    "in" => expected.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .Any(v => string.Equals(v, actual, StringComparison.OrdinalIgnoreCase)),
                    _ => string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase)
                };
                if (!pass) return false;
            }
            return true;
        }

        private static Dictionary<string, string> NormalizeAttributes(IDictionary<string, string>? attributes)
        {
            var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (attributes == null) return dict;
            foreach (var kv in attributes)
            {
                if (string.IsNullOrWhiteSpace(kv.Key)) continue;
                dict[kv.Key.Trim()] = kv.Value?.Trim() ?? string.Empty;
            }
            return dict;
        }

        private static string NormalizeStrategy(string? strategy) =>
            string.Equals(strategy, "Interlock", StringComparison.OrdinalIgnoreCase) ? "Interlock" : "AlarmOnly";

        /// <summary>按设备名过滤预览/下发命令；空 scope 表示不过滤。</summary>
        private static List<RecipePreviewCommand> ApplyDeviceScope(List<RecipePreviewCommand> commands, string? deviceScope)
        {
            if (string.IsNullOrWhiteSpace(deviceScope)) return commands;
            var scope = deviceScope.Trim();
            return commands
                .Where(c => string.Equals(c.DeviceName, scope, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        private static bool IsSupportedAddressType(string addressType, string? deviceType = null, string? dataType = null)
        {
            if (string.Equals(deviceType, "SIEMENS_S7", StringComparison.OrdinalIgnoreCase)
                || SiemensAreas.Contains(addressType))
            {
                if (!SiemensAreas.Contains(addressType)) return false;
                if (string.IsNullOrWhiteSpace(dataType)) return true;
                return string.Equals(dataType, "Bool", StringComparison.OrdinalIgnoreCase)
                       || SiemensNumericDataTypes.Contains(dataType);
            }

            return NumericTypes.Contains(addressType) || BoolTypes.Contains(addressType);
        }

        private static bool TryBuildWriteItem(RecipeDownloadTaskItem item, out RobotWriteItemRequest req, out string error)
        {
            req = new RobotWriteItemRequest
            {
                AddressType = item.AddressType,
                Address = item.Address,
                ClientTag = item.ClientTag
            };
            error = string.Empty;
            var value = item.IntendedValue?.Trim() ?? string.Empty;
            var isSiemens = string.Equals(item.DeviceType, "SIEMENS_S7", StringComparison.OrdinalIgnoreCase)
                            || SiemensAreas.Contains(item.AddressType);

            if (isSiemens)
            {
                req.StartByte = item.Address;
                req.Address = item.Address;
                // 无 DataType 时按值推断；绑定信号时写入服务会用白名单补全
                if (bool.TryParse(value, out var b) || value is "1" or "0")
                {
                    req.DataType = "Bool";
                    req.BoolValue = value is "1" || (bool.TryParse(value, out var bb) && bb);
                    return true;
                }
                if (!double.TryParse(value, out var num))
                {
                    error = $"西门子数值解析失败: {value}";
                    return false;
                }
                req.DataType = "Real";
                req.Value = num;
                return true;
            }

            if (NumericTypes.Contains(item.AddressType))
            {
                if (!double.TryParse(value, out var num))
                {
                    error = $"数值解析失败: {value}";
                    return false;
                }
                req.Value = num;
                return true;
            }

            if (BoolTypes.Contains(item.AddressType))
            {
                if (bool.TryParse(value, out var b))
                {
                    req.BoolValue = b;
                    return true;
                }
                if (value is "1" or "0")
                {
                    req.BoolValue = value == "1";
                    return true;
                }
                error = $"布尔解析失败: {value}";
                return false;
            }

            error = $"不支持的地址类型: {item.AddressType}";
            return false;
        }
    }
}
