using System.Globalization;
using FanucDataCollector.Controllers.Models;
using FanucDataCollector.Data;
using FanucDataCollector.Data.Entities;
using FanucDataCollector.Options.Fanuc;
using FanucDataCollector.Options.Siemens;
using FanucDataCollector.Services.Caching;
using FanucDataCollector.Services.Fanuc;
using FanucDataCollector.Services.Sheets;
using FanucDataCollector.Services.Siemens;
using FanucDataCollector.Services.Write;
using Microsoft.EntityFrameworkCore;

namespace FanucDataCollector.Services.Sheets
{
    public class ProcessSheetService : IProcessSheetService
    {
        private readonly DeviceCollectionDbContext _db;
        private readonly IRobotWriteService _writeService;
        private readonly FanucRobotManager _fanucManager;
        private readonly SiemensPlcManager _siemensManager;
        private readonly IProcessDataMatchCache _matchCache;
        private readonly ILogger<ProcessSheetService> _logger;

        public ProcessSheetService(
            DeviceCollectionDbContext db,
            IRobotWriteService writeService,
            FanucRobotManager fanucManager,
            SiemensPlcManager siemensManager,
            IProcessDataMatchCache matchCache,
            ILogger<ProcessSheetService> logger)
        {
            _db = db;
            _writeService = writeService;
            _fanucManager = fanucManager;
            _siemensManager = siemensManager;
            _matchCache = matchCache;
            _logger = logger;
        }

        public async Task<List<ProcessSheetSummaryDto>> ListByDeviceAsync(string deviceName, CancellationToken ct = default)
        {
            var name = deviceName?.Trim() ?? string.Empty;
            var sheets = await _db.ProcessSheets.AsNoTracking()
                .Where(s => s.DeviceName == name)
                .OrderByDescending(s => s.Priority)
                .ThenBy(s => s.Name)
                .Select(s => new ProcessSheetSummaryDto
                {
                    Id = s.Id,
                    DeviceName = s.DeviceName,
                    Name = s.Name,
                    Enable = s.Enable,
                    Priority = s.Priority,
                    Description = s.Description,
                    ColumnCount = 0,
                    RowCount = 0,
                    UpdatedAt = s.UpdatedAt
                })
                .ToListAsync(ct);

            if (sheets.Count == 0)
                return sheets;

            // 一次 GROUP BY 聚合，避免对每张表做相关 COUNT 子查询（大数据下列表会明显变慢）
            var ids = sheets.Select(s => s.Id).ToList();
            var colCounts = await _db.ProcessSheetColumns.AsNoTracking()
                .Where(c => ids.Contains(c.SheetId))
                .GroupBy(c => c.SheetId)
                .Select(g => new { Id = g.Key, Cnt = g.Count() })
                .ToDictionaryAsync(x => x.Id, x => x.Cnt, ct);
            var rowCounts = await _db.ProcessSheetRows.AsNoTracking()
                .Where(r => ids.Contains(r.SheetId))
                .GroupBy(r => r.SheetId)
                .Select(g => new { Id = g.Key, Cnt = g.Count() })
                .ToDictionaryAsync(x => x.Id, x => x.Cnt, ct);

            foreach (var s in sheets)
            {
                if (colCounts.TryGetValue(s.Id, out var cc)) s.ColumnCount = cc;
                if (rowCounts.TryGetValue(s.Id, out var rc)) s.RowCount = rc;
            }

            return sheets;
        }

        public Task<ProcessSheetDetailDto?> GetAsync(long id, CancellationToken ct = default)
            => GetAsync(id, includeRows: false, ct);

        public async Task<ProcessSheetDetailDto?> GetAsync(long id, bool includeRows, CancellationToken ct = default)
        {
            var sheet = await LoadSheetTrackedAsync(id, asNoTracking: true, includeRows, ct);
            return sheet == null ? null : ToDetail(sheet);
        }

        public async Task<ProcessSheetDetailDto> CreateAsync(ProcessSheetCreateRequest req, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(req.DeviceName))
                throw new InvalidOperationException("请选择设备");
            if (string.IsNullOrWhiteSpace(req.Name))
                throw new InvalidOperationException("请填写表名称");

            var deviceName = req.DeviceName.Trim();
            var exists = await _db.DeviceConfigs.AsNoTracking()
                .AnyAsync(d => d.DeviceName == deviceName, ct);
            if (!exists)
                throw new InvalidOperationException($"设备 {deviceName} 不存在");

            var entity = new ProcessSheet
            {
                DeviceName = deviceName,
                Name = req.Name.Trim(),
                Enable = req.Enable,
                Priority = req.Priority,
                Description = string.IsNullOrWhiteSpace(req.Description) ? null : req.Description.Trim(),
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            };
            _db.ProcessSheets.Add(entity);
            await _db.SaveChangesAsync(ct);
            return ToDetail(entity);
        }

        public async Task<ProcessSheetDetailDto> CloneAsync(long id, ProcessSheetCloneRequest? req = null, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            var writeCt = CancellationToken.None;
            _db.Database.SetCommandTimeout(TimeSpan.FromMinutes(5));

            var includeRows = req?.IncludeRows ?? true;
            var source = await LoadSheetTrackedAsync(id, asNoTracking: true, includeRows, writeCt)
                ?? throw new InvalidOperationException("工艺参数表不存在");

            var targetDevice = string.IsNullOrWhiteSpace(req?.DeviceName)
                ? source.DeviceName
                : req!.DeviceName!.Trim();
            if (!await _db.DeviceConfigs.AsNoTracking().AnyAsync(d => d.DeviceName == targetDevice, writeCt))
                throw new InvalidOperationException($"设备 {targetDevice} 不存在");

            var sameDevice = string.Equals(targetDevice, source.DeviceName, StringComparison.Ordinal);
            var preferredName = string.IsNullOrWhiteSpace(req?.Name)
                ? $"{source.Name} 副本"
                : req!.Name!.Trim();
            var newName = await AllocateProcessSheetCloneNameAsync(targetDevice, preferredName, writeCt);

            // MySqlRetryingExecutionStrategy 不支持直接 BeginTransaction，需包在执行策略内
            var strategy = _db.Database.CreateExecutionStrategy();
            return await strategy.ExecuteAsync(async () =>
            {
                await using var tx = await _db.Database.BeginTransactionAsync(writeCt);

                var clone = new ProcessSheet
                {
                    DeviceName = targetDevice,
                    Name = newName,
                    Enable = source.Enable,
                    Priority = source.Priority,
                    Description = source.Description,
                    CreatedAt = DateTime.UtcNow,
                    UpdatedAt = DateTime.UtcNow
                };
                _db.ProcessSheets.Add(clone);
                await _db.SaveChangesAsync(writeCt);

                var colMap = new Dictionary<long, long>();
                var pendingCols = new List<(long OldId, ProcessSheetColumn Entity)>();
                foreach (var c in (source.Columns ?? Enumerable.Empty<ProcessSheetColumn>())
                             .OrderBy(x => x.SortOrder).ThenBy(x => x.Id))
                {
                    var nc = new ProcessSheetColumn
                    {
                        SheetId = clone.Id,
                        ParamName = c.ParamName,
                        SignalConfigId = sameDevice ? c.SignalConfigId : null,
                        AddressType = c.AddressType,
                        Address = c.Address,
                        DbNumber = c.DbNumber,
                        StartByte = c.StartByte,
                        Bit = c.Bit,
                        DataType = c.DataType,
                        AddressRaw = c.AddressRaw,
                        SortOrder = c.SortOrder,
                        ColumnKind = c.ColumnKind,
                        ValueSource = NormalizeValueSource(c.ValueSource),
                        LookupTableId = c.LookupTableId,
                        LookupColumnKey = string.IsNullOrWhiteSpace(c.LookupColumnKey) ? null : c.LookupColumnKey.Trim(),
                        ValueSwitchSignalId = sameDevice ? c.ValueSwitchSignalId : null,
                        ValueSwitchMap = sameDevice ? c.ValueSwitchMap : null,
                        Enable = c.Enable,
                        CreatedAt = DateTime.UtcNow
                    };
                    _db.ProcessSheetColumns.Add(nc);
                    pendingCols.Add((c.Id, nc));
                }
                if (pendingCols.Count > 0)
                {
                    await _db.SaveChangesAsync(writeCt);
                    foreach (var (oldId, entity) in pendingCols)
                        colMap[oldId] = entity.Id;
                }

                var condColMap = new Dictionary<long, long>();
                var pendingCondCols = new List<(long OldId, ProcessSheetConditionColumn Entity)>();
                foreach (var c in (source.ConditionColumns ?? Enumerable.Empty<ProcessSheetConditionColumn>())
                             .OrderBy(x => x.SortOrder).ThenBy(x => x.Id))
                {
                    var nc = new ProcessSheetConditionColumn
                    {
                        SheetId = clone.Id,
                        Name = c.Name,
                        SourceType = c.SourceType,
                        AttributeKey = c.AttributeKey,
                        SignalConfigId = sameDevice ? c.SignalConfigId : null,
                        LookupTableId = c.LookupTableId,
                        SourceSwitchSignalId = sameDevice ? c.SourceSwitchSignalId : null,
                        SourceKeyMap = sameDevice ? c.SourceKeyMap : null,
                        SortOrder = c.SortOrder,
                        Enable = c.Enable,
                        CreatedAt = DateTime.UtcNow
                    };
                    _db.ProcessSheetConditionColumns.Add(nc);
                    pendingCondCols.Add((c.Id, nc));
                }
                if (pendingCondCols.Count > 0)
                {
                    await _db.SaveChangesAsync(writeCt);
                    foreach (var (oldId, entity) in pendingCondCols)
                        condColMap[oldId] = entity.Id;
                }

                if (includeRows && source.Rows != null && source.Rows.Count > 0)
                {
                    const int batchSize = 80;
                    var rows = source.Rows.OrderBy(r => r.SortOrder).ThenBy(r => r.Id).ToList();
                    for (var i = 0; i < rows.Count; i++)
                    {
                        var r = rows[i];
                        var nr = new ProcessSheetRow
                        {
                            SheetId = clone.Id,
                            Enable = r.Enable,
                            SortOrder = r.SortOrder,
                            Remark = r.Remark,
                            CreatedAt = DateTime.UtcNow
                        };
                        _db.ProcessSheetRows.Add(nr);
                        await _db.SaveChangesAsync(writeCt);

                        var conds = (r.Conditions ?? Enumerable.Empty<ProcessSheetRowCondition>())
                            .OrderBy(c => c.DisplayOrder).ThenBy(c => c.Id);
                        foreach (var cond in conds)
                        {
                            long? newCondColId = null;
                            if (cond.ConditionColumnId is > 0
                                && condColMap.TryGetValue(cond.ConditionColumnId.Value, out var mappedCondColId))
                                newCondColId = mappedCondColId;
                            _db.ProcessSheetRowConditions.Add(new ProcessSheetRowCondition
                            {
                                RowId = nr.Id,
                                ConditionColumnId = newCondColId,
                                SourceType = cond.SourceType,
                                AttributeKey = cond.AttributeKey,
                                SignalConfigId = sameDevice ? cond.SignalConfigId : null,
                                SourceSwitchSignalId = sameDevice ? cond.SourceSwitchSignalId : null,
                                SourceKeyMap = sameDevice ? cond.SourceKeyMap : null,
                                AttributeValue = cond.AttributeValue,
                                DisplayOrder = cond.DisplayOrder
                            });
                        }

                        foreach (var cell in r.Cells ?? Enumerable.Empty<ProcessSheetCell>())
                        {
                            if (!colMap.TryGetValue(cell.ColumnId, out var newColId)) continue;
                            _db.ProcessSheetCells.Add(new ProcessSheetCell
                            {
                                RowId = nr.Id,
                                ColumnId = newColId,
                                ValueText = cell.ValueText ?? string.Empty
                            });
                        }

                        if ((i + 1) % batchSize == 0)
                            await _db.SaveChangesAsync(writeCt);
                    }
                    await _db.SaveChangesAsync(writeCt);
                }

                await tx.CommitAsync(writeCt);
                _logger.LogInformation(
                    "已复制工艺参数表 SourceId={SourceId} → CloneId={CloneId} Device={Device} Name={Name} IncludeRows={IncludeRows}",
                    id, clone.Id, targetDevice, newName, includeRows);
                return (await GetAsync(clone.Id, includeRows: false, writeCt))!;
            });
        }

        public async Task<ProcessSheetDetailDto> UpdateMetaAsync(long id, ProcessSheetMetaRequest req, CancellationToken ct = default)
        {
            var entity = await _db.ProcessSheets.FirstOrDefaultAsync(s => s.Id == id, ct)
                ?? throw new InvalidOperationException("工艺参数表不存在");
            if (string.IsNullOrWhiteSpace(req.Name))
                throw new InvalidOperationException("请填写表名称");

            entity.Name = req.Name.Trim();
            entity.Enable = req.Enable;
            entity.Priority = req.Priority;
            entity.Description = string.IsNullOrWhiteSpace(req.Description) ? null : req.Description.Trim();
            entity.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            InvalidateProcessCache(entity.DeviceName, id);
            return (await GetAsync(id, includeRows: false, ct))!;
        }

        public async Task DeleteAsync(long id, CancellationToken ct = default)
        {
            var entity = await _db.ProcessSheets.FirstOrDefaultAsync(s => s.Id == id, ct);
            if (entity == null) return;
            var device = entity.DeviceName;
            _db.ProcessSheets.Remove(entity);
            await _db.SaveChangesAsync(ct);
            InvalidateProcessCache(device, id);
        }

        public async Task<int> DeleteManyAsync(IReadOnlyList<long> ids, CancellationToken ct = default)
        {
            var idList = ids.Where(x => x > 0).Distinct().ToList();
            if (idList.Count == 0) return 0;
            var entities = await _db.ProcessSheets.Where(s => idList.Contains(s.Id)).ToListAsync(ct);
            if (entities.Count == 0) return 0;
            var devices = entities.Select(e => e.DeviceName).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            _db.ProcessSheets.RemoveRange(entities);
            await _db.SaveChangesAsync(ct);
            foreach (var d in devices) _matchCache.InvalidateProcessSheets(d);
            return entities.Count;
        }

        public async Task<int> ClearAllRowsAsync(long id, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            var writeCt = CancellationToken.None;
            _db.Database.SetCommandTimeout(TimeSpan.FromMinutes(5));

            var sheet = await _db.ProcessSheets.FirstOrDefaultAsync(s => s.Id == id, writeCt)
                ?? throw new InvalidOperationException("工艺参数表不存在");

            var deleted = await _db.ProcessSheetRows.CountAsync(r => r.SheetId == id, writeCt);
            if (deleted == 0) return 0;

            var strategy = _db.Database.CreateExecutionStrategy();
            await strategy.ExecuteAsync(async () =>
            {
            await using var tx = await _db.Database.BeginTransactionAsync(writeCt);
            await _db.ProcessSheetCells.Where(c => c.Row!.SheetId == id).ExecuteDeleteAsync(writeCt);
            await _db.ProcessSheetRowConditions.Where(c => c.Row!.SheetId == id).ExecuteDeleteAsync(writeCt);
            await _db.ProcessSheetRows.Where(r => r.SheetId == id).ExecuteDeleteAsync(writeCt);
                sheet.UpdatedAt = DateTime.UtcNow;
                await _db.SaveChangesAsync(writeCt);
                await tx.CommitAsync(writeCt);
            });
            InvalidateProcessCache(sheet.DeviceName, id);
            return deleted;
        }

        public async Task<int> DeleteRowsAsync(long id, IReadOnlyList<long> rowIds, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            var ids = (rowIds ?? Array.Empty<long>()).Where(x => x > 0).Distinct().ToList();
            if (ids.Count == 0) return 0;

            var writeCt = CancellationToken.None;
            _db.Database.SetCommandTimeout(TimeSpan.FromMinutes(5));

            var sheet = await _db.ProcessSheets.FirstOrDefaultAsync(s => s.Id == id, writeCt)
                ?? throw new InvalidOperationException("工艺参数表不存在");

            var deleted = await _db.ProcessSheetRows.CountAsync(r => r.SheetId == id && ids.Contains(r.Id), writeCt);
            if (deleted == 0) return 0;

            var strategy = _db.Database.CreateExecutionStrategy();
            await strategy.ExecuteAsync(async () =>
            {
                await using var tx = await _db.Database.BeginTransactionAsync(writeCt);
                await _db.ProcessSheetCells
                    .Where(c => c.Row!.SheetId == id && ids.Contains(c.RowId))
                    .ExecuteDeleteAsync(writeCt);
                await _db.ProcessSheetRowConditions
                    .Where(c => c.Row!.SheetId == id && ids.Contains(c.RowId))
                    .ExecuteDeleteAsync(writeCt);
                await _db.ProcessSheetRows
                    .Where(r => r.SheetId == id && ids.Contains(r.Id))
                    .ExecuteDeleteAsync(writeCt);
                sheet.UpdatedAt = DateTime.UtcNow;
                await _db.SaveChangesAsync(writeCt);
                await tx.CommitAsync(writeCt);
            });
            InvalidateProcessCache(sheet.DeviceName, id);
            return deleted;
        }

        private void InvalidateProcessCache(string? deviceName, long sheetId)
        {
            _matchCache.InvalidateProcessSheet(sheetId);
            if (!string.IsNullOrWhiteSpace(deviceName))
                _matchCache.InvalidateProcessSheets(deviceName);
        }

        public async Task<ProcessSheetDetailDto> SaveGridAsync(long id, ProcessSheetGridRequest req, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            var writeCt = CancellationToken.None;
            _db.Database.SetCommandTimeout(TimeSpan.FromMinutes(5));

            if (!await _db.ProcessSheets.AsNoTracking().AnyAsync(s => s.Id == id, writeCt))
                throw new InvalidOperationException("工艺参数表不存在");

            var strategy = _db.Database.CreateExecutionStrategy();
            return await strategy.ExecuteAsync(async () =>
            {
            var sheet = await _db.ProcessSheets.FirstAsync(s => s.Id == id, writeCt);
            await using var tx = await _db.Database.BeginTransactionAsync(writeCt);

            // —— 参数列：按 Id/名称 upsert，保留稳定 Id ——
            var existingCols = await _db.ProcessSheetColumns.Where(c => c.SheetId == id).ToListAsync(writeCt);
            var colById = existingCols.ToDictionary(c => c.Id);
            var colByName = new Dictionary<string, ProcessSheetColumn>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in existingCols)
                colByName[c.ParamName] = c;

            var colKeyToEntity = new Dictionary<string, ProcessSheetColumn>(StringComparer.OrdinalIgnoreCase);
            var keptCols = new HashSet<ProcessSheetColumn>();
            var columns = (req.Columns ?? new List<ProcessSheetColumnDto>()).OrderBy(c => c.SortOrder).ToList();
            for (var i = 0; i < columns.Count; i++)
            {
                var c = columns[i];
                if (string.IsNullOrWhiteSpace(c.ParamName))
                    throw new InvalidOperationException($"第 {i + 1} 列缺少参数名称");
                var kind = ProcessColumnKinds.Normalize(c.ColumnKind);
                var name = c.ParamName.Trim();

                ProcessSheetColumn? entity = null;
                if (c.Id is > 0 && colById.TryGetValue(c.Id.Value, out var byIdHit))
                    entity = byIdHit;
                else if (colByName.TryGetValue(name, out var byNameHit))
                    entity = byNameHit;

                if (entity == null)
                {
                    entity = new ProcessSheetColumn
                {
                    SheetId = sheet.Id,
                    CreatedAt = DateTime.UtcNow
                };
                _db.ProcessSheetColumns.Add(entity);
                }

                entity.ParamName = name;
                entity.SignalConfigId = c.SignalConfigId;
                entity.AddressType = string.IsNullOrWhiteSpace(c.AddressType)
                    ? (ProcessColumnKinds.IsDisplay(kind) ? "VIEW" : "")
                    : c.AddressType.Trim().ToUpperInvariant();
                entity.Address = c.Address;
                entity.DbNumber = c.DbNumber;
                entity.StartByte = c.StartByte;
                entity.Bit = c.Bit;
                entity.DataType = string.IsNullOrWhiteSpace(c.DataType) ? null : c.DataType.Trim();
                entity.AddressRaw = string.IsNullOrWhiteSpace(c.AddressRaw) ? null : c.AddressRaw.Trim();
                await ApplyWriteColumnFromSignalAsync(entity, c.SignalConfigId, writeCt);
                entity.SortOrder = c.SortOrder != 0 ? c.SortOrder : i;
                entity.ColumnKind = kind;
                entity.ValueSource = NormalizeValueSource(c.ValueSource);
                entity.LookupTableId = c.LookupTableId;
                entity.LookupColumnKey = string.IsNullOrWhiteSpace(c.LookupColumnKey) ? null : c.LookupColumnKey.Trim();
                ApplyColumnValueSwitch(entity, c);
                entity.Enable = c.Enable;

                colByName[entity.ParamName] = entity;
                keptCols.Add(entity);
                var key = !string.IsNullOrWhiteSpace(c.ClientKey)
                    ? c.ClientKey!
                    : (c.Id?.ToString() ?? entity.Id.ToString());
                colKeyToEntity[key] = entity;
            }

            var orphanCols = existingCols.Where(c => !keptCols.Contains(c)).ToList();
            if (orphanCols.Count > 0)
            {
                var orphanColIds = orphanCols.Select(c => c.Id).ToList();
                await _db.ProcessSheetCells
                    .Where(cell => orphanColIds.Contains(cell.ColumnId))
                    .ExecuteDeleteAsync(writeCt);
                _db.ProcessSheetColumns.RemoveRange(orphanCols);
            }

            // —— 条件列：按 Id/名称 upsert ——
            var condColKeyToEntity = await UpsertConditionColumnsAsync(id, req.ConditionColumns, writeCt);
            await _db.SaveChangesAsync(writeCt);

            foreach (var kv in colKeyToEntity.ToList())
            {
                if (kv.Value.Id > 0)
                    colKeyToEntity[kv.Value.Id.ToString()] = kv.Value;
            }
            foreach (var kv in condColKeyToEntity.ToList())
                condColKeyToEntity[kv.Value.Id.ToString()] = kv.Value;

            var orderedCondCols = condColKeyToEntity.Values
                .Distinct()
                .OrderBy(c => c.SortOrder).ThenBy(c => c.Id)
                .ToList();

            // —— 数据行：按 Id upsert，保留稳定行 Id ——
            var existingRows = await _db.ProcessSheetRows.Where(r => r.SheetId == id).ToListAsync(writeCt);
            var rowById = existingRows.ToDictionary(r => r.Id);
            var keptRows = new HashSet<ProcessSheetRow>();
            var rowsReq = (req.Rows ?? new List<ProcessSheetRowDto>()).OrderBy(r => r.SortOrder).ToList();
            const int batchSize = 80;

            for (var ri = 0; ri < rowsReq.Count; ri++)
            {
                var r = rowsReq[ri];
                ProcessSheetRow rowEntity;
                if (r.Id is > 0 && rowById.TryGetValue(r.Id.Value, out var existingRow))
                {
                    rowEntity = existingRow;
                    await _db.ProcessSheetRowConditions.Where(c => c.RowId == rowEntity.Id).ExecuteDeleteAsync(writeCt);
                    await _db.ProcessSheetCells.Where(c => c.RowId == rowEntity.Id).ExecuteDeleteAsync(writeCt);
                }
                else
                {
                    rowEntity = new ProcessSheetRow
                {
                    SheetId = sheet.Id,
                    CreatedAt = DateTime.UtcNow
                };
                    _db.ProcessSheetRows.Add(rowEntity);
                }

                keptRows.Add(rowEntity);
                rowEntity.Enable = r.Enable;
                rowEntity.SortOrder = r.SortOrder != 0 ? r.SortOrder : ri;
                rowEntity.Remark = string.IsNullOrWhiteSpace(r.Remark) ? null : r.Remark.Trim();

                foreach (var cond in ResolveRowConditions(r, condColKeyToEntity, orderedCondCols))
                    rowEntity.Conditions.Add(cond);

                var seenColIds = new HashSet<long>();
                foreach (var kv in r.Cells ?? new Dictionary<string, string>())
                {
                    if (!colKeyToEntity.TryGetValue(kv.Key, out var col))
                        col = colKeyToEntity.Values.FirstOrDefault(x => x.Id.ToString() == kv.Key);
                    if (col == null) continue;
                    // 同一列可能被 clientKey/id/paramName 重复提交，按列去重
                    if (col.Id > 0 && !seenColIds.Add(col.Id)) continue;
                    // 空值按 0 落库，避免前端未填时单元格丢失
                    var text = string.IsNullOrWhiteSpace(kv.Value) ? "0" : kv.Value.Trim();
                    rowEntity.Cells.Add(new ProcessSheetCell
                    {
                        Column = col,
                        ValueText = text
                    });
                }

                if ((ri + 1) % batchSize == 0)
                    await _db.SaveChangesAsync(writeCt);
            }

            await _db.SaveChangesAsync(writeCt);

            var orphanRows = existingRows.Where(r => !keptRows.Contains(r)).ToList();
            if (orphanRows.Count > 0)
            {
                var orphanIds = orphanRows.Select(r => r.Id).ToList();
                await _db.ProcessSheetCells.Where(c => orphanIds.Contains(c.RowId)).ExecuteDeleteAsync(writeCt);
                await _db.ProcessSheetRowConditions.Where(c => orphanIds.Contains(c.RowId)).ExecuteDeleteAsync(writeCt);
                await _db.ProcessSheetRows.Where(r => orphanIds.Contains(r.Id)).ExecuteDeleteAsync(writeCt);
            }

            sheet.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(writeCt);
            await tx.CommitAsync(writeCt);
            InvalidateProcessCache(sheet.DeviceName, id);
            return (await GetAsync(id, includeRows: false, writeCt))!;
            });
        }

        /// <summary>条件列按 Id/名称更新；保留稳定 Id（供 SaveGrid / 结构保存共用）。</summary>
        private async Task<Dictionary<string, ProcessSheetConditionColumn>> UpsertConditionColumnsAsync(
            long sheetId,
            IReadOnlyList<ProcessSheetConditionColumnDto>? columns,
            CancellationToken ct)
        {
            var existingCond = await _db.ProcessSheetConditionColumns.Where(c => c.SheetId == sheetId).ToListAsync(ct);
            var condById = existingCond.ToDictionary(c => c.Id);
            var condByName = new Dictionary<string, ProcessSheetConditionColumn>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in existingCond)
                condByName[c.Name] = c;

            var map = new Dictionary<string, ProcessSheetConditionColumn>(StringComparer.OrdinalIgnoreCase);
            var kept = new HashSet<ProcessSheetConditionColumn>();
            var list = (columns ?? Array.Empty<ProcessSheetConditionColumnDto>()).OrderBy(c => c.SortOrder).ToList();
            for (var i = 0; i < list.Count; i++)
            {
                var c = list[i];
                var sourceType = NormalizeSourceType(c.SourceType);
                var attrKey = ResolveConditionAttributeKey(sourceType, c.AttributeKey, c.SignalConfigId);
                var name = !string.IsNullOrWhiteSpace(c.Name) ? c.Name.Trim()
                    : (!string.IsNullOrEmpty(attrKey) ? attrKey : string.Empty);
                if (string.IsNullOrEmpty(name)) continue;
                if (string.IsNullOrEmpty(attrKey)) attrKey = name;

                ProcessSheetConditionColumn? entity = null;
                if (c.Id is > 0 && condById.TryGetValue(c.Id.Value, out var byIdHit))
                    entity = byIdHit;
                else if (condByName.TryGetValue(name, out var byNameHit))
                    entity = byNameHit;

                if (entity == null)
                {
                    entity = new ProcessSheetConditionColumn
                    {
                        SheetId = sheetId,
                        CreatedAt = DateTime.UtcNow
                    };
                    _db.ProcessSheetConditionColumns.Add(entity);
                }

                entity.Name = name;
                entity.SourceType = sourceType;
                entity.AttributeKey = attrKey;
                entity.SignalConfigId = sourceType == "Signal" ? c.SignalConfigId : null;
                entity.LookupTableId = c.LookupTableId;
                entity.SourceSwitchSignalId = ConditionSourceSwitch.NormalizeSignalId(sourceType, c.SourceSwitchSignalId);
                entity.SourceKeyMap = ConditionSourceSwitch.Serialize(sourceType, c.SourceSwitchSignalId, c.SourceKeyRules);
                entity.SortOrder = c.SortOrder != 0 ? c.SortOrder : i;
                entity.Enable = c.Enable;

                condByName[entity.Name] = entity;
                kept.Add(entity);
                var key = !string.IsNullOrWhiteSpace(c.ClientKey)
                    ? c.ClientKey!
                    : (c.Id?.ToString() ?? $"cond-col-{i}");
                map[key] = entity;
            }

            var orphans = existingCond.Where(c => !kept.Contains(c)).ToList();
            if (orphans.Count > 0)
            {
                var orphanCondIds = orphans.Select(c => c.Id).ToList();
                await _db.ProcessSheetRowConditions
                    .Where(rc => rc.ConditionColumnId != null && orphanCondIds.Contains(rc.ConditionColumnId.Value))
                    .ExecuteDeleteAsync(ct);
                _db.ProcessSheetConditionColumns.RemoveRange(orphans);
            }

            return map;
        }

        public async Task<ProcessSheetDetailDto> AppendGridAsync(long id, ProcessSheetGridRequest req, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            var writeCt = CancellationToken.None;
            _db.Database.SetCommandTimeout(TimeSpan.FromMinutes(5));

            var sheet = await _db.ProcessSheets.FirstOrDefaultAsync(s => s.Id == id, writeCt)
                ?? throw new InvalidOperationException("工艺参数表不存在");

            var existingCols = await _db.ProcessSheetColumns
                .Where(c => c.SheetId == id)
                .OrderBy(c => c.SortOrder)
                .ToListAsync(writeCt);
            var byName = new Dictionary<string, ProcessSheetColumn>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in existingCols)
                byName[c.ParamName] = c;

            var colKeyToEntity = new Dictionary<string, ProcessSheetColumn>(StringComparer.OrdinalIgnoreCase);
            var colOrder = existingCols.Count == 0 ? 0 : existingCols.Max(c => c.SortOrder) + 1;
            var columns = (req.Columns ?? new List<ProcessSheetColumnDto>()).OrderBy(c => c.SortOrder).ToList();
            for (var i = 0; i < columns.Count; i++)
            {
                var c = columns[i];
                if (string.IsNullOrWhiteSpace(c.ParamName)) continue;
                var name = c.ParamName.Trim();
                var key = !string.IsNullOrWhiteSpace(c.ClientKey) ? c.ClientKey! : (c.Id?.ToString() ?? $"col-{i}");
                if (byName.TryGetValue(name, out var exist))
                {
                    // 导入把列标为 Display 时，升级已有同名列（避免误当下发）
                    if (ProcessColumnKinds.IsDisplay(c.ColumnKind)
                        && !ProcessColumnKinds.IsDisplay(exist.ColumnKind))
                    {
                        exist.ColumnKind = ProcessColumnKinds.Display;
                        if (string.IsNullOrWhiteSpace(exist.AddressType))
                            exist.AddressType = "VIEW";
                    }
                    exist.ValueSource = NormalizeValueSource(c.ValueSource);
                    exist.LookupTableId = c.LookupTableId;
                    exist.LookupColumnKey = string.IsNullOrWhiteSpace(c.LookupColumnKey) ? null : c.LookupColumnKey.Trim();
                    ApplyColumnValueSwitch(exist, c);
                    colKeyToEntity[key] = exist;
                    colKeyToEntity[exist.Id.ToString()] = exist;
                    colKeyToEntity[exist.ParamName] = exist;
                    continue;
                }
                var kind = ProcessColumnKinds.Normalize(c.ColumnKind);
                // 写入列允许暂不配信号/地址

                var entity = new ProcessSheetColumn
                {
                    SheetId = sheet.Id,
                    ParamName = name,
                    SignalConfigId = c.SignalConfigId,
                    AddressType = string.IsNullOrWhiteSpace(c.AddressType)
                        ? (ProcessColumnKinds.IsDisplay(kind) ? "VIEW" : "")
                        : c.AddressType.Trim().ToUpperInvariant(),
                    Address = c.Address,
                    DbNumber = c.DbNumber,
                    StartByte = c.StartByte,
                    Bit = c.Bit,
                    DataType = string.IsNullOrWhiteSpace(c.DataType) ? null : c.DataType.Trim(),
                    AddressRaw = string.IsNullOrWhiteSpace(c.AddressRaw) ? null : c.AddressRaw.Trim(),
                    SortOrder = c.SortOrder != 0 ? c.SortOrder : colOrder,
                    ColumnKind = kind,
                    ValueSource = NormalizeValueSource(c.ValueSource),
                    LookupTableId = c.LookupTableId,
                    LookupColumnKey = string.IsNullOrWhiteSpace(c.LookupColumnKey) ? null : c.LookupColumnKey.Trim(),
                    Enable = c.Enable,
                    CreatedAt = DateTime.UtcNow
                };
                ApplyColumnValueSwitch(entity, c);
                _db.ProcessSheetColumns.Add(entity);
                byName[name] = entity;
                colKeyToEntity[key] = entity;
                existingCols.Add(entity);
                colOrder++;
            }

            var existingCondCols = await _db.ProcessSheetConditionColumns
                .Where(c => c.SheetId == id)
                .OrderBy(c => c.SortOrder)
                .ToListAsync(writeCt);
            var condByName = new Dictionary<string, ProcessSheetConditionColumn>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in existingCondCols)
                condByName[c.Name] = c;

            var condColKeyToEntity = new Dictionary<string, ProcessSheetConditionColumn>(StringComparer.OrdinalIgnoreCase);
            var condColOrder = existingCondCols.Count == 0 ? 0 : existingCondCols.Max(c => c.SortOrder) + 1;
            var reqCondCols = (req.ConditionColumns ?? new List<ProcessSheetConditionColumnDto>())
                .OrderBy(c => c.SortOrder).ToList();
            for (var i = 0; i < reqCondCols.Count; i++)
            {
                var c = reqCondCols[i];
                var sourceType = NormalizeSourceType(c.SourceType);
                var attrKey = ResolveConditionAttributeKey(sourceType, c.AttributeKey, c.SignalConfigId);
                var name = !string.IsNullOrWhiteSpace(c.Name) ? c.Name.Trim()
                    : (!string.IsNullOrEmpty(attrKey) ? attrKey : string.Empty);
                if (string.IsNullOrEmpty(name)) continue;
                if (string.IsNullOrEmpty(attrKey)) attrKey = name;

                var key = !string.IsNullOrWhiteSpace(c.ClientKey) ? c.ClientKey! : (c.Id?.ToString() ?? $"cond-col-{i}");
                if (condByName.TryGetValue(name, out var exist))
                {
                    exist.SourceType = sourceType;
                    exist.AttributeKey = attrKey;
                    exist.SignalConfigId = sourceType == "Signal" ? c.SignalConfigId : null;
                    exist.LookupTableId = c.LookupTableId;
                    exist.SourceSwitchSignalId = ConditionSourceSwitch.NormalizeSignalId(sourceType, c.SourceSwitchSignalId);
                    exist.SourceKeyMap = ConditionSourceSwitch.Serialize(sourceType, c.SourceSwitchSignalId, c.SourceKeyRules);
                    exist.Enable = c.Enable;
                    if (c.SortOrder != 0) exist.SortOrder = c.SortOrder;
                    condColKeyToEntity[key] = exist;
                    condColKeyToEntity[exist.Id.ToString()] = exist;
                    continue;
                }

                var entity = new ProcessSheetConditionColumn
                {
                    SheetId = sheet.Id,
                    Name = name,
                    SourceType = sourceType,
                    AttributeKey = attrKey,
                    SignalConfigId = sourceType == "Signal" ? c.SignalConfigId : null,
                    LookupTableId = c.LookupTableId,
                    SourceSwitchSignalId = ConditionSourceSwitch.NormalizeSignalId(sourceType, c.SourceSwitchSignalId),
                    SourceKeyMap = ConditionSourceSwitch.Serialize(sourceType, c.SourceSwitchSignalId, c.SourceKeyRules),
                    SortOrder = c.SortOrder != 0 ? c.SortOrder : condColOrder,
                    Enable = c.Enable,
                    CreatedAt = DateTime.UtcNow
                };
                _db.ProcessSheetConditionColumns.Add(entity);
                condByName[name] = entity;
                condColKeyToEntity[key] = entity;
                existingCondCols.Add(entity);
                condColOrder++;
            }

            await _db.SaveChangesAsync(writeCt);

            foreach (var c in columns)
            {
                if (string.IsNullOrWhiteSpace(c.ParamName)) continue;
                if (!byName.TryGetValue(c.ParamName.Trim(), out var col)) continue;
                if (!string.IsNullOrWhiteSpace(c.ClientKey)) colKeyToEntity[c.ClientKey!] = col;
                if (c.Id is > 0) colKeyToEntity[c.Id.Value.ToString()] = col;
                colKeyToEntity[col.Id.ToString()] = col;
                // 兼容前端按 ParamName 提交单元格
                colKeyToEntity[col.ParamName] = col;
            }

            foreach (var c in reqCondCols)
            {
                var name = !string.IsNullOrWhiteSpace(c.Name) ? c.Name.Trim() : (c.AttributeKey ?? string.Empty).Trim();
                if (string.IsNullOrEmpty(name) || !condByName.TryGetValue(name, out var col)) continue;
                if (!string.IsNullOrWhiteSpace(c.ClientKey)) condColKeyToEntity[c.ClientKey!] = col;
                if (c.Id is > 0) condColKeyToEntity[c.Id.Value.ToString()] = col;
                condColKeyToEntity[col.Id.ToString()] = col;
            }

            // 从行条件自动补建条件列（导入兼容）
            var rowsReq = (req.Rows ?? new List<ProcessSheetRowDto>()).OrderBy(r => r.SortOrder).ToList();
            foreach (var r in rowsReq)
            {
                foreach (var cond in r.Conditions ?? new List<ProcessSheetConditionDto>())
                {
                    var sourceType = NormalizeSourceType(cond.SourceType);
                    var attrKey = (cond.AttributeKey ?? string.Empty).Trim();
                    if (sourceType == "Signal" && string.IsNullOrEmpty(attrKey) && cond.SignalConfigId is > 0)
                        attrKey = $"signal:{cond.SignalConfigId}";
                    var nameHint = !string.IsNullOrWhiteSpace(cond.ConditionColumnClientKey)
                        ? cond.ConditionColumnClientKey!.Trim()
                        : attrKey;
                    if (string.IsNullOrEmpty(nameHint) && string.IsNullOrEmpty(attrKey)) continue;

                    ProcessSheetConditionColumn? matched = null;
                    if (cond.ConditionColumnId is > 0
                        && condColKeyToEntity.TryGetValue(cond.ConditionColumnId.Value.ToString(), out var byId))
                        matched = byId;
                    else if (!string.IsNullOrWhiteSpace(cond.ConditionColumnClientKey)
                             && condColKeyToEntity.TryGetValue(cond.ConditionColumnClientKey!, out var byClient))
                        matched = byClient;
                    else if (!string.IsNullOrEmpty(attrKey) && condByName.TryGetValue(attrKey, out var byAttrName))
                        matched = byAttrName;
                    else if (!string.IsNullOrEmpty(nameHint) && condByName.TryGetValue(nameHint, out var byHint))
                        matched = byHint;
                    else
                    {
                        matched = existingCondCols.FirstOrDefault(c =>
                            string.Equals(ConditionColumnMetaSignature(c),
                                ConditionColumnMetaSignature(sourceType, attrKey, cond.SignalConfigId,
                                    ConditionSourceSwitch.NormalizeSignalId(sourceType, cond.SourceSwitchSignalId),
                                    ConditionSourceSwitch.Serialize(sourceType, cond.SourceSwitchSignalId, cond.SourceKeyRules)),
                                StringComparison.OrdinalIgnoreCase));
                    }

                    if (matched != null)
                    {
                        if (!string.IsNullOrWhiteSpace(cond.ConditionColumnClientKey))
                            condColKeyToEntity[cond.ConditionColumnClientKey!] = matched;
                        if (matched.Id > 0) condColKeyToEntity[matched.Id.ToString()] = matched;
                        continue;
                    }

                    var newName = !string.IsNullOrEmpty(attrKey) ? attrKey
                        : (!string.IsNullOrEmpty(nameHint) ? nameHint : $"cond-{condColOrder}");
                    if (condByName.ContainsKey(newName)) continue;
                    var created = new ProcessSheetConditionColumn
                    {
                        SheetId = sheet.Id,
                        Name = newName,
                        SourceType = sourceType,
                        AttributeKey = string.IsNullOrEmpty(attrKey) ? newName : attrKey,
                        SignalConfigId = sourceType == "Signal" ? cond.SignalConfigId : null,
                        SourceSwitchSignalId = ConditionSourceSwitch.NormalizeSignalId(sourceType, cond.SourceSwitchSignalId),
                        SourceKeyMap = ConditionSourceSwitch.Serialize(sourceType, cond.SourceSwitchSignalId, cond.SourceKeyRules),
                        SortOrder = condColOrder++,
                        Enable = true,
                        CreatedAt = DateTime.UtcNow
                    };
                    _db.ProcessSheetConditionColumns.Add(created);
                    condByName[created.Name] = created;
                    existingCondCols.Add(created);
                    if (!string.IsNullOrWhiteSpace(cond.ConditionColumnClientKey))
                        condColKeyToEntity[cond.ConditionColumnClientKey!] = created;
                    condColKeyToEntity[created.Name] = created;
                }
            }
            await _db.SaveChangesAsync(writeCt);

            foreach (var c in existingCondCols)
            {
                condColKeyToEntity[c.Id.ToString()] = c;
                condColKeyToEntity[c.Name] = c;
            }
            var orderedCondCols = existingCondCols.OrderBy(c => c.SortOrder).ThenBy(c => c.Id).ToList();

            var startOrder = await _db.ProcessSheetRows.AsNoTracking()
                .Where(r => r.SheetId == id)
                .Select(r => (int?)r.SortOrder)
                .MaxAsync(writeCt) ?? -1;
            var rowOrder = startOrder + 1;
            const int batchSize = 80;
            for (var ri = 0; ri < rowsReq.Count; ri++)
            {
                var r = rowsReq[ri];
                var rowEntity = new ProcessSheetRow
                {
                    SheetId = sheet.Id,
                    Enable = r.Enable,
                    SortOrder = r.SortOrder != 0 ? r.SortOrder : rowOrder + ri,
                    Remark = string.IsNullOrWhiteSpace(r.Remark) ? null : r.Remark.Trim(),
                    CreatedAt = DateTime.UtcNow
                };

                foreach (var cond in ResolveRowConditions(r, condColKeyToEntity, orderedCondCols))
                    rowEntity.Conditions.Add(cond);

                var seenColIds = new HashSet<long>();
                foreach (var kv in r.Cells ?? new Dictionary<string, string>())
                {
                    if (!colKeyToEntity.TryGetValue(kv.Key, out var col))
                        col = colKeyToEntity.Values.FirstOrDefault(x => x.Id.ToString() == kv.Key);
                    if (col == null) continue;
                    // 同一列可能被 clientKey/id/paramName 重复提交，按列去重
                    if (col.Id > 0 && !seenColIds.Add(col.Id)) continue;
                    // 空值按 0 落库，避免前端未填时单元格丢失
                    var text = string.IsNullOrWhiteSpace(kv.Value) ? "0" : kv.Value.Trim();
                    rowEntity.Cells.Add(new ProcessSheetCell { Column = col, ValueText = text });
                }

                _db.ProcessSheetRows.Add(rowEntity);
                if ((ri + 1) % batchSize == 0)
                    await _db.SaveChangesAsync(writeCt);
            }

            sheet.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(writeCt);
            InvalidateProcessCache(sheet.DeviceName, id);
            return (await GetAsync(id, includeRows: false, writeCt))!;
        }

        public async Task UpdateRowAsync(long sheetId, long rowId, ProcessSheetRowDto req, CancellationToken ct = default)
        {
            var row = await _db.ProcessSheetRows
                .FirstOrDefaultAsync(r => r.Id == rowId && r.SheetId == sheetId, ct)
                ?? throw new InvalidOperationException("工艺行不存在或不属于该表");

            row.Enable = req.Enable;
            row.Remark = string.IsNullOrWhiteSpace(req.Remark) ? null : req.Remark.Trim();

            await _db.ProcessSheetRowConditions.Where(c => c.RowId == rowId).ExecuteDeleteAsync(ct);
            await _db.ProcessSheetCells.Where(c => c.RowId == rowId).ExecuteDeleteAsync(ct);

            var condCols = await _db.ProcessSheetConditionColumns
                .Where(c => c.SheetId == sheetId)
                .OrderBy(c => c.SortOrder).ThenBy(c => c.Id)
                .ToListAsync(ct);
            var condColKeyToEntity = new Dictionary<string, ProcessSheetConditionColumn>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in condCols)
            {
                condColKeyToEntity[c.Id.ToString()] = c;
                condColKeyToEntity[c.Name] = c;
            }

            var conditions = ResolveRowConditions(req, condColKeyToEntity, condCols);
            for (var i = 0; i < conditions.Count; i++)
            {
                conditions[i].RowId = rowId;
                conditions[i].DisplayOrder = i;
                _db.ProcessSheetRowConditions.Add(conditions[i]);
            }

            var cols = await _db.ProcessSheetColumns.AsNoTracking()
                .Where(c => c.SheetId == sheetId)
                .ToDictionaryAsync(c => c.Id, ct);
            foreach (var kv in req.Cells ?? new Dictionary<string, string>())
            {
                if (!long.TryParse(kv.Key, out var colId) || !cols.ContainsKey(colId))
                    continue;
                var text = kv.Value?.Trim() ?? string.Empty;
                if (text.Length == 0) continue;
                _db.ProcessSheetCells.Add(new ProcessSheetCell
                {
                    RowId = rowId,
                    ColumnId = colId,
                    ValueText = text
                });
            }

            var sheet = await _db.ProcessSheets.FirstAsync(s => s.Id == sheetId, ct);
            sheet.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            // 单行保存必须失效匹配快照，否则会继续用旧期望值（如期望仍显示 2，库内已是 1）
            InvalidateProcessCache(sheet.DeviceName, sheetId);
        }

        public async Task<ConditionUniquenessResult> CheckConditionUniqueAsync(
            long sheetId, ProcessSheetConditionUniqueRequest req, CancellationToken ct = default)
        {
            var exists = await _db.ProcessSheets.AsNoTracking().AnyAsync(s => s.Id == sheetId, ct);
            if (!exists) throw new InvalidOperationException("工艺参数表不存在");

            var incoming = SignatureOf(BuildSheetConditions(req.Conditions));
            if (string.IsNullOrEmpty(incoming))
            {
                return new ConditionUniquenessResult
                {
                    Unique = false,
                    MatchCount = 0,
                    Message = "请先填写有效匹配条件。条件为空时无法区分工艺，不能另存为新行。"
                };
            }

            var all = await (
                from c in _db.ProcessSheetRowConditions.AsNoTracking()
                join r in _db.ProcessSheetRows.AsNoTracking() on c.RowId equals r.Id
                where r.SheetId == sheetId && (req.ExcludeRowId == null || r.Id != req.ExcludeRowId)
                select new { c.RowId, c.SourceType, c.AttributeKey, c.SignalConfigId, c.AttributeValue, c.SourceSwitchSignalId, c.SourceKeyMap }
            ).ToListAsync(ct);

            var matchCount = all
                .GroupBy(x => x.RowId)
                .Count(g => SignatureOf(g.Select(x => new ProcessSheetRowCondition
                {
                    SourceType = x.SourceType,
                    AttributeKey = x.AttributeKey,
                    SignalConfigId = x.SignalConfigId,
                    SourceSwitchSignalId = x.SourceSwitchSignalId,
                    SourceKeyMap = x.SourceKeyMap,
                    AttributeValue = x.AttributeValue
                })) == incoming);

            return matchCount == 0
                ? new ConditionUniquenessResult
                {
                    Unique = true,
                    MatchCount = 0,
                    Message = "匹配条件在本表中唯一，可以另存为新行。"
                }
                : new ConditionUniquenessResult
                {
                    Unique = false,
                    MatchCount = matchCount,
                    Message = $"当前匹配条件已命中 {matchCount} 条已有工艺，筛选结果不唯一，不能另存为新行。请调整条件使其能唯一区分。"
                };
        }

        private static List<ProcessSheetRowCondition> BuildSheetConditions(List<ProcessSheetConditionDto>? source)
        {
            var list = new List<ProcessSheetRowCondition>();
            var raw = source ?? new List<ProcessSheetConditionDto>();
            for (var ci = 0; ci < raw.Count; ci++)
            {
                var cond = raw[ci];
                    var sourceType = NormalizeSourceType(cond.SourceType);
                var key = ResolveConditionAttributeKey(sourceType, cond.AttributeKey, cond.SignalConfigId);
                    if (string.IsNullOrEmpty(key) && sourceType != "Signal")
                        continue;
                if (sourceType == "Signal" && cond.SignalConfigId is not > 0)
                    continue;
                list.Add(new ProcessSheetRowCondition
                    {
                    ConditionColumnId = cond.ConditionColumnId is > 0 ? cond.ConditionColumnId : null,
                        SourceType = sourceType,
                        AttributeKey = key,
                        SignalConfigId = sourceType == "Signal" ? cond.SignalConfigId : null,
                    SourceSwitchSignalId = ConditionSourceSwitch.NormalizeSignalId(sourceType, cond.SourceSwitchSignalId),
                    SourceKeyMap = ConditionSourceSwitch.Serialize(sourceType, cond.SourceSwitchSignalId, cond.SourceKeyRules),
                    AttributeValue = (cond.AttributeValue ?? string.Empty).Trim()
                });
            }
            return list;
        }

        private static string SignatureOf(IEnumerable<ProcessSheetRowCondition> conds)
        {
            var parts = conds
                .Select(c => $"{c.SourceType}|{(c.AttributeKey ?? "").Trim()}|{c.SignalConfigId}|{(c.AttributeValue ?? "").Trim()}{ConditionSourceSwitch.SignaturePart(c.SourceSwitchSignalId, c.SourceKeyMap)}")
                .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
                .ToList();
            return parts.Count == 0 ? string.Empty : string.Join("||", parts);
        }

        public async Task<ProcessSheetRowsPageDto> ListRowsAsync(long id, int skip, int take, CancellationToken ct = default)
            => await ListRowsAsync(id, skip, take, includeTotal: true, ct);

        public async Task<ProcessSheetRowDto?> GetRowAsync(long sheetId, long rowId, CancellationToken ct = default)
        {
            var row = await _db.ProcessSheetRows.AsNoTracking()
                .Where(r => r.SheetId == sheetId && r.Id == rowId)
                .Select(r => new { r.Id, r.Enable, r.SortOrder, r.Remark })
                .FirstOrDefaultAsync(ct);
            if (row == null) return null;

            var condCols = await _db.ProcessSheetConditionColumns.AsNoTracking()
                .Where(c => c.SheetId == sheetId)
                .Select(c => c.Id)
                .ToListAsync(ct);
            var condColIds = new HashSet<long>(condCols);

            var rowConds = await _db.ProcessSheetRowConditions.AsNoTracking()
                .Where(c => c.RowId == rowId)
                .OrderBy(c => c.DisplayOrder)
                .ToListAsync(ct);
            var cellsRaw = await _db.ProcessSheetCells.AsNoTracking()
                .Where(c => c.RowId == rowId)
                .Select(c => new { c.ColumnId, c.ValueText })
                .ToListAsync(ct);

            var cells = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var cell in cellsRaw)
                cells[cell.ColumnId.ToString()] = cell.ValueText ?? string.Empty;

            var conditionCells = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in rowConds)
            {
                if (c.ConditionColumnId is > 0 && condColIds.Contains(c.ConditionColumnId.Value))
                    conditionCells[c.ConditionColumnId.Value.ToString()] = c.AttributeValue ?? string.Empty;
            }

            return new ProcessSheetRowDto
            {
                Id = row.Id,
                Enable = row.Enable,
                SortOrder = row.SortOrder,
                Remark = row.Remark,
                ClientKey = row.Id.ToString(),
                Conditions = rowConds.Select(c => new ProcessSheetConditionDto
                {
                    ConditionColumnId = c.ConditionColumnId,
                    SourceType = string.IsNullOrWhiteSpace(c.SourceType) ? "ProductAttribute" : c.SourceType,
                    AttributeKey = c.AttributeKey,
                    SignalConfigId = c.SignalConfigId,
                    SourceSwitchSignalId = c.SourceSwitchSignalId,
                    SourceKeyRules = ConditionSourceSwitch.Deserialize(c.SourceKeyMap),
                    AttributeValue = c.AttributeValue
                }).ToList(),
                ConditionCells = conditionCells,
                Cells = cells
            };
        }

        public async Task<ProcessSheetRowsPageDto> ListRowsAsync(long id, int skip, int take, bool includeTotal, CancellationToken ct = default)
        {
            skip = Math.Max(0, skip);
            take = Math.Clamp(take <= 0 ? 30 : take, 1, 100);

            var condCols = await _db.ProcessSheetConditionColumns.AsNoTracking()
                .Where(c => c.SheetId == id)
                .OrderBy(c => c.SortOrder).ThenBy(c => c.Id)
                .ToListAsync(ct);
            var condColById = condCols.ToDictionary(c => c.Id);

            // 先取本页行头（无 Include），再按 RowId 批量取条件/单元格 —— 比 EF Include 大表快得多
            var rowMeta = await _db.ProcessSheetRows.AsNoTracking()
                .Where(r => r.SheetId == id)
                .OrderBy(r => r.SortOrder).ThenBy(r => r.Id)
                .Skip(skip).Take(take)
                .Select(r => new { r.Id, r.Enable, r.SortOrder, r.Remark })
                .ToListAsync(ct);

            var total = 0;
            if (includeTotal)
            {
                total = skip == 0 && rowMeta.Count < take
                    ? rowMeta.Count
                    : await _db.ProcessSheetRows.AsNoTracking().CountAsync(r => r.SheetId == id, ct);
            }

            var ids = rowMeta.Select(r => r.Id).ToList();
            var condMap = new Dictionary<long, List<ProcessSheetRowCondition>>();
            var cellMap = new Dictionary<long, List<(long ColumnId, string ValueText)>>();
            if (ids.Count > 0)
            {
                var conds = await _db.ProcessSheetRowConditions.AsNoTracking()
                    .Where(c => ids.Contains(c.RowId))
                    .OrderBy(c => c.DisplayOrder)
                    .ToListAsync(ct);
                foreach (var c in conds)
                {
                    if (!condMap.TryGetValue(c.RowId, out var list))
                        condMap[c.RowId] = list = new List<ProcessSheetRowCondition>();
                    list.Add(c);
                }

                var cells = await _db.ProcessSheetCells.AsNoTracking()
                    .Where(c => ids.Contains(c.RowId))
                    .Select(c => new { c.RowId, c.ColumnId, c.ValueText })
                    .ToListAsync(ct);
                foreach (var c in cells)
                {
                    if (!cellMap.TryGetValue(c.RowId, out var list))
                        cellMap[c.RowId] = list = new List<(long, string)>();
                    list.Add((c.ColumnId, c.ValueText));
                }
            }

            return new ProcessSheetRowsPageDto
            {
                SheetId = id,
                Total = total,
                Skip = skip,
                Take = take,
                Rows = rowMeta.Select(r =>
                {
                    var cells = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    if (cellMap.TryGetValue(r.Id, out var cellList))
                    {
                        foreach (var cell in cellList)
                            cells[cell.ColumnId.ToString()] = cell.ValueText;
                    }
                    var rowConds = condMap.TryGetValue(r.Id, out var cl) ? cl : new List<ProcessSheetRowCondition>();
                    var conditionCells = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var c in rowConds)
                    {
                        if (c.ConditionColumnId is > 0 && condColById.ContainsKey(c.ConditionColumnId.Value))
                            conditionCells[c.ConditionColumnId.Value.ToString()] = c.AttributeValue ?? string.Empty;
                    }
                    return new ProcessSheetRowDto
                    {
                        Id = r.Id,
                        Enable = r.Enable,
                        SortOrder = r.SortOrder,
                        Remark = r.Remark,
                        ClientKey = r.Id.ToString(),
                        Conditions = rowConds
                            .Select(c => new ProcessSheetConditionDto
                            {
                                ConditionColumnId = c.ConditionColumnId,
                                SourceType = string.IsNullOrWhiteSpace(c.SourceType) ? "ProductAttribute" : c.SourceType,
                                AttributeKey = c.AttributeKey,
                                SignalConfigId = c.SignalConfigId,
                                SourceSwitchSignalId = c.SourceSwitchSignalId,
                                SourceKeyRules = ConditionSourceSwitch.Deserialize(c.SourceKeyMap),
                                AttributeValue = c.AttributeValue
                            }).ToList(),
                        ConditionCells = conditionCells,
                        Cells = cells
                    };
                }).ToList()
            };
        }

        public async Task<ProcessSheetDetailDto> SaveColumnsAsync(long id, ProcessSheetGridRequest req, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            var writeCt = CancellationToken.None;
            _db.Database.SetCommandTimeout(TimeSpan.FromMinutes(2));

            var sheet = await _db.ProcessSheets.FirstOrDefaultAsync(s => s.Id == id, writeCt)
                ?? throw new InvalidOperationException("工艺参数表不存在");

            var existing = await _db.ProcessSheetColumns.Where(c => c.SheetId == id).ToListAsync(writeCt);
            var byId = existing.ToDictionary(c => c.Id);
            var byName = new Dictionary<string, ProcessSheetColumn>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in existing)
                byName[c.ParamName] = c;

            var keptCols = new HashSet<ProcessSheetColumn>();
            var order = 0;
            foreach (var c in (req.Columns ?? new()).OrderBy(x => x.SortOrder))
            {
                if (string.IsNullOrWhiteSpace(c.ParamName)) continue;
                var kind = ProcessColumnKinds.Normalize(c.ColumnKind);
                // 写入列允许暂不配信号/地址，先保存列定义

                ProcessSheetColumn? entity = null;
                if (c.Id is > 0 && byId.TryGetValue(c.Id.Value, out var byIdHit))
                    entity = byIdHit;
                else if (byName.TryGetValue(c.ParamName.Trim(), out var byNameHit))
                    entity = byNameHit;

                if (entity == null)
                {
                    entity = new ProcessSheetColumn
                    {
                        SheetId = sheet.Id,
                        CreatedAt = DateTime.UtcNow
                    };
                    _db.ProcessSheetColumns.Add(entity);
                }

                entity.ParamName = c.ParamName.Trim();
                entity.SignalConfigId = c.SignalConfigId;
                entity.AddressType = string.IsNullOrWhiteSpace(c.AddressType)
                    ? (ProcessColumnKinds.IsDisplay(kind) ? "VIEW" : "")
                    : c.AddressType.Trim().ToUpperInvariant();
                entity.Address = c.Address;
                entity.DbNumber = c.DbNumber;
                entity.StartByte = c.StartByte;
                entity.Bit = c.Bit;
                entity.DataType = string.IsNullOrWhiteSpace(c.DataType) ? null : c.DataType.Trim();
                entity.AddressRaw = string.IsNullOrWhiteSpace(c.AddressRaw) ? null : c.AddressRaw.Trim();
                // 切换写入信号后，若客户端仍带旧地址，以信号配置为准覆盖
                await ApplyWriteColumnFromSignalAsync(entity, c.SignalConfigId, writeCt);
                entity.SortOrder = c.SortOrder != 0 ? c.SortOrder : order;
                entity.ColumnKind = kind;
                entity.ValueSource = NormalizeValueSource(c.ValueSource);
                entity.LookupTableId = c.LookupTableId;
                entity.LookupColumnKey = string.IsNullOrWhiteSpace(c.LookupColumnKey) ? null : c.LookupColumnKey.Trim();
                ApplyColumnValueSwitch(entity, c);
                entity.Enable = c.Enable;
                byName[entity.ParamName] = entity;
                keptCols.Add(entity);
                order++;
            }

            // 请求中未出现的参数列视为已删除（与条件列 orphans 逻辑一致）
            var orphanCols = existing.Where(c => !keptCols.Contains(c)).ToList();
            if (orphanCols.Count > 0)
            {
                var orphanColIds = orphanCols.Select(c => c.Id).ToList();
                await _db.ProcessSheetCells
                    .Where(cell => orphanColIds.Contains(cell.ColumnId))
                    .ExecuteDeleteAsync(writeCt);
                _db.ProcessSheetColumns.RemoveRange(orphanCols);
            }

            if (req.ConditionColumns != null)
            {
                var existingCond = await _db.ProcessSheetConditionColumns.Where(c => c.SheetId == id).ToListAsync(writeCt);
                var condById = existingCond.ToDictionary(c => c.Id);
                var condByName = new Dictionary<string, ProcessSheetConditionColumn>(StringComparer.OrdinalIgnoreCase);
                foreach (var c in existingCond)
                    condByName[c.Name] = c;

                var kept = new HashSet<ProcessSheetConditionColumn>();
                var condOrder = 0;
                foreach (var c in req.ConditionColumns.OrderBy(x => x.SortOrder))
                {
                    var sourceType = NormalizeSourceType(c.SourceType);
                    var attrKey = ResolveConditionAttributeKey(sourceType, c.AttributeKey, c.SignalConfigId);
                    var name = !string.IsNullOrWhiteSpace(c.Name) ? c.Name.Trim()
                        : (!string.IsNullOrEmpty(attrKey) ? attrKey : string.Empty);
                    if (string.IsNullOrEmpty(name)) continue;
                    if (string.IsNullOrEmpty(attrKey)) attrKey = name;

                    ProcessSheetConditionColumn? entity = null;
                    if (c.Id is > 0 && condById.TryGetValue(c.Id.Value, out var byIdHit))
                        entity = byIdHit;
                    else if (condByName.TryGetValue(name, out var byNameHit))
                        entity = byNameHit;

                    if (entity == null)
                    {
                        entity = new ProcessSheetConditionColumn
                        {
                            SheetId = sheet.Id,
                            CreatedAt = DateTime.UtcNow
                        };
                        _db.ProcessSheetConditionColumns.Add(entity);
                    }

                    entity.Name = name;
                    entity.SourceType = sourceType;
                    entity.AttributeKey = attrKey;
                    entity.SignalConfigId = sourceType == "Signal" ? c.SignalConfigId : null;
                    entity.LookupTableId = c.LookupTableId;
                    entity.SourceSwitchSignalId = ConditionSourceSwitch.NormalizeSignalId(sourceType, c.SourceSwitchSignalId);
                    entity.SourceKeyMap = ConditionSourceSwitch.Serialize(sourceType, c.SourceSwitchSignalId, c.SourceKeyRules);
                    entity.SortOrder = c.SortOrder != 0 ? c.SortOrder : condOrder;
                    entity.Enable = c.Enable;
                    condByName[entity.Name] = entity;
                    kept.Add(entity);
                    condOrder++;
                }

                var orphans = existingCond.Where(c => !kept.Contains(c)).ToList();
                if (orphans.Count > 0)
                {
                    var orphanCondIds = orphans.Select(c => c.Id).ToList();
                    await _db.ProcessSheetRowConditions
                        .Where(rc => rc.ConditionColumnId != null && orphanCondIds.Contains(rc.ConditionColumnId.Value))
                        .ExecuteDeleteAsync(writeCt);
                    _db.ProcessSheetConditionColumns.RemoveRange(orphans);
                }
            }

            sheet.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(writeCt);
            InvalidateProcessCache(sheet.DeviceName, id);
            return (await GetAsync(id, includeRows: false, writeCt))!;
        }

        public async Task<ProcessSheetMatchResult> MatchAsync(ProcessSheetMatchRequest req, CancellationToken ct = default)
        {
            var deviceName = req.DeviceName?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(deviceName))
                return new ProcessSheetMatchResult { Matched = false, Message = "设备名不能为空" };

            var attrs = NormalizeAttributes(req.Attributes);

            ProcessSheetMatchSnapshot snap;
            if (_matchCache.TryGetProcessSheets(deviceName, out var cached) && cached != null)
            {
                snap = cached;
            }
            else
            {
                snap = await BuildProcessMatchSnapshotAsync(deviceName, ct);
                _matchCache.SetProcessSheets(deviceName, snap);
            }

            var sheets = snap.Sheets.AsEnumerable();
            if (req.SheetId is > 0)
                sheets = sheets.Where(s => s.Id == req.SheetId.Value);
            var sheetList = sheets.OrderByDescending(s => s.Priority).ThenBy(s => s.Name).ToList();

            if (sheetList.Count == 0)
            {
                return new ProcessSheetMatchResult
                {
                    Matched = false,
                    Message = req.SheetId is > 0
                        ? $"指定工艺表 #{req.SheetId} 不存在、未启用或不属于设备 {deviceName}"
                        : $"设备 {deviceName} 没有启用的工艺参数表"
                };
            }

            // 指定行 / 跨表取值下发：跳过属性匹配，直接组装写入项（手动试下发）
            if (req.SheetId is > 0
                && (req.RowId is > 0 || (req.ValueSourceSheetId is > 0 && req.ValueSourceRowId is > 0)))
            {
                var forcedSheet = snap.Sheets.FirstOrDefault(s => s.Id == req.SheetId.Value);
                if (forcedSheet == null)
                {
                    return new ProcessSheetMatchResult
                    {
                        Matched = false,
                        Message = $"指定工艺表 #{req.SheetId} 不存在、未启用或不属于设备 {deviceName}"
                    };
                }

                ProcessRowSnap valueRow;
                string forcedMsg;
                if (req.ValueSourceSheetId is > 0 && req.ValueSourceRowId is > 0)
                {
                    var srcSheet = snap.Sheets.FirstOrDefault(s => s.Id == req.ValueSourceSheetId.Value);
                    if (srcSheet == null)
                    {
                        return new ProcessSheetMatchResult
                        {
                            Matched = false,
                            Message = $"取值源工艺表 #{req.ValueSourceSheetId} 不存在、未启用或不属于设备 {deviceName}"
                        };
                    }

                    var srcRow = srcSheet.Rows.FirstOrDefault(r => r.Id == req.ValueSourceRowId.Value);
                    if (srcRow == null)
                    {
                        return new ProcessSheetMatchResult
                        {
                            Matched = false,
                            Message = $"工艺表「{srcSheet.Name}」中不存在行 #{req.ValueSourceRowId}"
                        };
                    }

                    valueRow = RemapRowCellsByParamName(forcedSheet, srcSheet, srcRow);
                    forcedMsg = srcSheet.Id == forcedSheet.Id
                        ? "已按指定行组装（未校验工单/产品条件）"
                        : $"已按源表「{srcSheet.Name}」行 #{srcRow.Id} 取值，写入表「{forcedSheet.Name}」地址（未校验工单/产品条件）";
                }
                else
                {
                    var forcedRow = forcedSheet.Rows.FirstOrDefault(r => r.Id == req.RowId!.Value);
                    if (forcedRow == null)
                    {
                        return new ProcessSheetMatchResult
                        {
                            Matched = false,
                            Message = $"工艺表「{forcedSheet.Name}」中不存在行 #{req.RowId}"
                        };
                    }

                    valueRow = forcedRow;
                    forcedMsg = "已按指定行组装（未校验工单/产品条件）";
                }

                var forcedSignals = await ReadProcessSignalValuesAsync(deviceName, new[] { forcedSheet }, includeDisabledRows: true, ct);
                return BuildMatchResultFromHit(
                    forcedSheet,
                    valueRow,
                    attrs,
                    forcedSignals,
                    forcedMsg);
            }

            // 从快照收集信号 ID（替代多次 SelectMany 查库）
            var signalValues = await ReadProcessSignalValuesAsync(deviceName, sheetList, includeDisabledRows: false, ct);

            ProcessSheetSnap? hitSheet = null;
            ProcessRowSnap? hitRow = null;
            var totalHits = 0;
            var scannedRows = 0;

            // 未命中时：1) 失配最少的参考行；2) 属性条件全过、仅信号挡住的行（避免误以为「按几个字段挑了一行」）
            ProcessSheetSnap? nearestSheet = null;
            ProcessRowSnap? nearestRow = null;
            List<ProcessSheetMatchMismatchDto>? nearestMismatches = null;

            ProcessSheetSnap? attrOkSheet = null;
            ProcessRowSnap? attrOkRow = null;
            List<ProcessSheetMatchMismatchDto>? attrOkSignalMismatches = null;

            // 属性全过 + 金物位置信号已对上（避免只亮出「位置期望=2」的 attrOk 行）
            ProcessSheetSnap? positionOkSheet = null;
            ProcessRowSnap? positionOkRow = null;
            List<ProcessSheetMatchMismatchDto>? positionOkSignalMismatches = null;

            ProcessSheetSnap? signalOkSheet = null;
            ProcessRowSnap? signalOkRow = null;
            List<ProcessSheetMatchMismatchDto>? signalOkAttrMismatches = null;

            ProcessSheetSnap? comparedSheet = null;
            ProcessRowSnap? comparedRow = null;
            List<ProcessSheetMatchMismatchDto>? comparedMismatches = null;
            var compareRowId = req.CompareRowId is > 0 ? req.CompareRowId.Value : 0L;

            foreach (var sheet in sheetList)
            {
                var condColMap = sheet.ConditionColumns.ToDictionary(
                    c => c.Id,
                    c => new ProcessSheetConditionColumn
                    {
                        Id = c.Id,
                        Name = c.Name,
                        SourceType = c.SourceType,
                        AttributeKey = c.AttributeKey,
                        SignalConfigId = c.SignalConfigId,
                        LookupTableId = c.LookupTableId,
                        SourceSwitchSignalId = c.SourceSwitchSignalId,
                        SourceKeyMap = c.SourceKeyMap,
                        Enable = c.Enable,
                        SortOrder = c.SortOrder
                    });

                foreach (var rowSnap in sheet.Rows.Where(r => r.Enable).OrderBy(r => r.SortOrder).ThenBy(r => r.Id))
                {
                    scannedRows++;
                    var rowEntity = new ProcessSheetRow
                    {
                        Id = rowSnap.Id,
                        Enable = rowSnap.Enable,
                        SortOrder = rowSnap.SortOrder,
                        Conditions = rowSnap.Conditions.Select(c => new ProcessSheetRowCondition
                        {
                            ConditionColumnId = c.ConditionColumnId,
                            SourceType = c.SourceType,
                            AttributeKey = c.AttributeKey,
                            AttributeValue = c.AttributeValue,
                            SignalConfigId = c.SignalConfigId,
                            SourceSwitchSignalId = c.SourceSwitchSignalId,
                            SourceKeyMap = c.SourceKeyMap,
                            DisplayOrder = c.DisplayOrder
                        }).ToList()
                    };
                    // 每一行都对「全部启用条件」做 AND 评估，不是先按少数字段挑行再比其它字段
                    var mismatches = EvaluateRowMismatches(rowEntity, attrs, signalValues, condColMap);
                    if (mismatches.Count == 0)
                    {
                    totalHits++;
                    if (hitSheet == null)
                    {
                        hitSheet = sheet;
                            hitRow = rowSnap;
                        }
                    }
                    else if (hitSheet == null)
                    {
                        if (nearestMismatches == null
                            || mismatches.Count < nearestMismatches.Count
                            || (mismatches.Count == nearestMismatches.Count
                                && (nearestRow == null
                                    || rowSnap.SortOrder < nearestRow.SortOrder
                                    || (rowSnap.SortOrder == nearestRow.SortOrder && rowSnap.Id < nearestRow.Id))))
                        {
                            nearestSheet = sheet;
                            nearestRow = rowSnap;
                            nearestMismatches = mismatches;
                        }

                        var signalOnly = mismatches.Where(IsSignalSourceMismatch).ToList();
                        var attrOnly = mismatches.Where(m => !IsSignalSourceMismatch(m)).ToList();
                        if (attrOnly.Count == 0 && signalOnly.Count > 0)
                        {
                            if (attrOkSignalMismatches == null
                                || signalOnly.Count < attrOkSignalMismatches.Count
                                || (signalOnly.Count == attrOkSignalMismatches.Count
                                    && (attrOkRow == null
                                        || rowSnap.SortOrder < attrOkRow.SortOrder
                                        || (rowSnap.SortOrder == attrOkRow.SortOrder && rowSnap.Id < attrOkRow.Id))))
                            {
                                attrOkSheet = sheet;
                                attrOkRow = rowSnap;
                                attrOkSignalMismatches = signalOnly;
                            }

                            // 金物位置已对上：失配列表里不再出现「金物位置」
                            var positionMatched = !signalOnly.Any(m =>
                                !string.IsNullOrEmpty(m.ColumnName)
                                && m.ColumnName.IndexOf("金物位置", StringComparison.Ordinal) >= 0);
                            if (positionMatched)
                            {
                                if (positionOkSignalMismatches == null
                                    || signalOnly.Count < positionOkSignalMismatches.Count
                                    || (signalOnly.Count == positionOkSignalMismatches.Count
                                        && (positionOkRow == null
                                            || rowSnap.SortOrder < positionOkRow.SortOrder
                                            || (rowSnap.SortOrder == positionOkRow.SortOrder
                                                && rowSnap.Id < positionOkRow.Id))))
                                {
                                    positionOkSheet = sheet;
                                    positionOkRow = rowSnap;
                                    positionOkSignalMismatches = signalOnly;
                                }
                            }
                        }
                        if (signalOnly.Count == 0 && attrOnly.Count > 0)
                        {
                            if (signalOkAttrMismatches == null
                                || attrOnly.Count < signalOkAttrMismatches.Count
                                || (attrOnly.Count == signalOkAttrMismatches.Count
                                    && (signalOkRow == null
                                        || rowSnap.SortOrder < signalOkRow.SortOrder
                                        || (rowSnap.SortOrder == signalOkRow.SortOrder && rowSnap.Id < signalOkRow.Id))))
                            {
                                signalOkSheet = sheet;
                                signalOkRow = rowSnap;
                                signalOkAttrMismatches = attrOnly;
                            }
                        }
                    }

                    if (compareRowId > 0 && rowSnap.Id == compareRowId)
                    {
                        comparedSheet = sheet;
                        comparedRow = rowSnap;
                        comparedMismatches = mismatches;
                    }
                }

                if (hitSheet != null) break;
            }

            if (hitSheet == null || hitRow == null)
            {
                var msg =
                    $"未匹配到工艺行（已扫描 {scannedRows} 行启用数据；每一行需全部条件一致，不是先按少数字段锁定一行）。";
                if (positionOkRow != null && positionOkSignalMismatches is { Count: > 0 })
                {
                    msg +=
                        $"发现「属性已对上且金物位置信号已对上」的行：表「{positionOkSheet?.Name}」排序#{positionOkRow.SortOrder}（行Id={positionOkRow.Id}），" +
                        $"仍被 {positionOkSignalMismatches.Count} 项其它信号挡住（常见为金物类型/H/d0/D/t/焊缝道数等；请逐项对照，勿只看位置）。";
                }
                else if (attrOkRow != null && attrOkSignalMismatches is { Count: > 0 })
                {
                    msg +=
                        $"发现「工单/属性条件已全部对上」的行：表「{attrOkSheet?.Name}」排序#{attrOkRow.SortOrder}（行Id={attrOkRow.Id}），" +
                        $"但仍被 {attrOkSignalMismatches.Count} 项设备信号条件挡住（信号读数与表行期望不一致；试匹配 JSON 不会替代信号读数）。";
                }
                else if (signalOkRow != null && signalOkAttrMismatches is { Count: > 0 })
                {
                    msg +=
                        $"发现「设备信号条件已全部对上」的行：表「{signalOkSheet?.Name}」排序#{signalOkRow.SortOrder}（行Id={signalOkRow.Id}），" +
                        $"但仍被 {signalOkAttrMismatches.Count} 项工单/属性条件挡住。";
                }
                else if (nearestMismatches is { Count: > 0 } && nearestSheet != null && nearestRow != null)
                {
                    msg +=
                        $"失配最少的参考行：表「{nearestSheet.Name}」排序#{nearestRow.SortOrder}（行Id={nearestRow.Id}），仍有 {nearestMismatches.Count} 项对不上。";
                }

                if (compareRowId > 0)
                {
                    if (comparedRow == null)
                        msg += $"请求对照行 Id={compareRowId} 未在启用行中找到。";
                    else if (comparedMismatches is { Count: 0 })
                        msg += $"对照行 Id={compareRowId} 在当前读数下条件已全部对上（若仍显示未命中请刷新缓存/重试）。";
                    else
                        msg +=
                            $"对照行 Id={comparedRow.Id}（排序#{comparedRow.SortOrder}）仍有 {comparedMismatches.Count} 项对不上，详见 comparedRowMismatches。";
                }

                // UnmatchedConditions：优先「位置已对上」→「属性全过」→「信号全过」→ 失配最少；
                // 若指定了 CompareRowId，优先展示该行失配
                List<ProcessSheetMatchMismatchDto> showMismatches;
                if (comparedMismatches is { Count: > 0 })
                    showMismatches = comparedMismatches;
                else if (positionOkSignalMismatches is { Count: > 0 })
                    showMismatches = positionOkSignalMismatches;
                else if (attrOkSignalMismatches is { Count: > 0 })
                    showMismatches = attrOkSignalMismatches;
                else if (signalOkAttrMismatches is { Count: > 0 })
                    showMismatches = signalOkAttrMismatches;
                else
                    showMismatches = nearestMismatches ?? new List<ProcessSheetMatchMismatchDto>();

                return new ProcessSheetMatchResult
                {
                    Matched = false,
                    // 指定表未命中时带回 SheetId，便于子前端按绑定表分桶标红
                    SheetId = req.SheetId is > 0 ? req.SheetId : nearestSheet?.Id,
                    SheetName = req.SheetId is > 0
                        ? sheetList.FirstOrDefault(s => s.Id == req.SheetId.Value)?.Name
                        : nearestSheet?.Name,
                    Message = msg,
                    UnmatchedConditions = showMismatches,
                    NearestSheetId = nearestSheet?.Id,
                    NearestSheetName = nearestSheet?.Name,
                    NearestRowId = nearestRow?.Id,
                    NearestRowSortOrder = nearestRow?.SortOrder,
                    AttrOkRowId = attrOkRow?.Id,
                    AttrOkRowSortOrder = attrOkRow?.SortOrder,
                    AttrOkSheetName = attrOkSheet?.Name,
                    AttrOkSignalMismatches = attrOkSignalMismatches ?? new List<ProcessSheetMatchMismatchDto>(),
                    SignalOkRowId = signalOkRow?.Id,
                    SignalOkRowSortOrder = signalOkRow?.SortOrder,
                    SignalOkSheetName = signalOkSheet?.Name,
                    SignalOkAttrMismatches = signalOkAttrMismatches ?? new List<ProcessSheetMatchMismatchDto>(),
                    PositionOkRowId = positionOkRow?.Id,
                    PositionOkRowSortOrder = positionOkRow?.SortOrder,
                    PositionOkSheetName = positionOkSheet?.Name,
                    PositionOkSignalMismatches = positionOkSignalMismatches ?? new List<ProcessSheetMatchMismatchDto>(),
                    ComparedRowId = comparedRow?.Id,
                    ComparedRowSortOrder = comparedRow?.SortOrder,
                    ComparedSheetName = comparedSheet?.Name,
                    ComparedRowMismatches = comparedMismatches ?? new List<ProcessSheetMatchMismatchDto>(),
                    ScannedRowCount = scannedRows
                };
            }

            if (totalHits > 1)
            {
                _logger.LogWarning(
                    "工艺参数表多行命中 Device={Device} Hits={Hits}，已取 Sheet={SheetId} Row={RowId}",
                    deviceName, totalHits, hitSheet.Id, hitRow.Id);
            }

            return BuildMatchResultFromHit(
                hitSheet,
                hitRow,
                attrs,
                signalValues,
                totalHits > 1 ? $"匹配成功（本表有 {totalHits} 行命中，已取排序最前一行）" : "匹配成功");
        }

        private async Task<Dictionary<long, string>> ReadProcessSignalValuesAsync(
            string deviceName,
            IEnumerable<ProcessSheetSnap> sheets,
            bool includeDisabledRows,
            CancellationToken ct)
        {
            var signalIdSet = new HashSet<long>();
            foreach (var s in sheets)
            {
                foreach (var c in s.ConditionColumns)
                {
                    if (c.SignalConfigId is > 0) signalIdSet.Add(c.SignalConfigId.Value);
                    if (c.SourceSwitchSignalId is > 0) signalIdSet.Add(c.SourceSwitchSignalId.Value);
                    ConditionSourceSwitch.CollectRuleSignalIds(c.SourceKeyMap, signalIdSet);
                }
                foreach (var col in s.Columns)
                {
                    if (col.ValueSwitchSignalId is > 0) signalIdSet.Add(col.ValueSwitchSignalId.Value);
                    ConditionSourceSwitch.CollectRuleSignalIds(col.ValueSwitchMap, signalIdSet);
                }
                foreach (var row in s.Rows.Where(r => includeDisabledRows || r.Enable))
                {
                    foreach (var cond in row.Conditions)
                    {
                        if (cond.SignalConfigId is > 0) signalIdSet.Add(cond.SignalConfigId.Value);
                        if (cond.SourceSwitchSignalId is > 0) signalIdSet.Add(cond.SourceSwitchSignalId.Value);
                        ConditionSourceSwitch.CollectRuleSignalIds(cond.SourceKeyMap, signalIdSet);
                    }
                }
            }

            var signalValues = new Dictionary<long, string>();
            foreach (var sid in signalIdSet)
            {
                try
                {
                    var v = await ReadSignalTextAsync(deviceName, sid, ct);
                    if (v != null) signalValues[sid] = v;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "读取工艺匹配信号 {SignalId} 失败", sid);
                }
            }
            return signalValues;
        }

        /// <summary>
        /// 将源行单元格按 ParamName 映射到目标表列 Id，用于跨表「同参数值、不同地址」下发。
        /// </summary>
        private static ProcessRowSnap RemapRowCellsByParamName(
            ProcessSheetSnap targetSheet,
            ProcessSheetSnap sourceSheet,
            ProcessRowSnap sourceRow)
        {
            var valueByParam = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var srcColById = sourceSheet.Columns.ToDictionary(c => c.Id);
            foreach (var kv in sourceRow.CellsByColumnId)
            {
                if (!srcColById.TryGetValue(kv.Key, out var col)) continue;
                var name = (col.ParamName ?? "").Trim();
                if (string.IsNullOrEmpty(name)) continue;
                if (ProcessColumnKinds.IsDisplay(col.ColumnKind)) continue;
                valueByParam[name] = kv.Value ?? "";
            }

            var cells = new Dictionary<long, string>();
            foreach (var col in targetSheet.Columns)
            {
                var name = (col.ParamName ?? "").Trim();
                if (string.IsNullOrEmpty(name)) continue;
                if (valueByParam.TryGetValue(name, out var v))
                    cells[col.Id] = v;
            }

            return new ProcessRowSnap
            {
                Id = sourceRow.Id,
                Enable = sourceRow.Enable,
                SortOrder = sourceRow.SortOrder,
                Conditions = sourceRow.Conditions,
                CellsByColumnId = cells
            };
        }

        private static ProcessSheetMatchResult BuildMatchResultFromHit(
            ProcessSheetSnap hitSheet,
            ProcessRowSnap hitRow,
            IReadOnlyDictionary<string, string> attrs,
            IReadOnlyDictionary<long, string> signalValues,
            string message)
        {
            var columns = hitSheet.Columns.OrderBy(c => c.SortOrder).ThenBy(c => c.Id).ToList();
            var items = new List<ProcessSheetWriteItemDto>();
            var displayItems = new List<ProcessSheetDisplayItemDto>();
            var conditionValues = BuildConditionValueMap(hitSheet, hitRow);
            foreach (var c in columns)
            {
                if (!c.Enable) continue;
                var cellValue = hitRow.CellsByColumnId.TryGetValue(c.Id, out var v) ? v : string.Empty;
                var colEntity = new ProcessSheetColumn
                {
                    Id = c.Id,
                    ParamName = c.ParamName,
                    ColumnKind = c.ColumnKind,
                    ValueSource = c.ValueSource,
                    LookupTableId = c.LookupTableId,
                    LookupColumnKey = c.LookupColumnKey,
                    SignalConfigId = c.SignalConfigId,
                    AddressType = c.AddressType ?? "",
                    Address = c.Address,
                    DbNumber = c.DbNumber,
                    StartByte = c.StartByte,
                    Bit = c.Bit,
                    DataType = c.DataType,
                    AddressRaw = c.AddressRaw,
                    ValueSwitchSignalId = c.ValueSwitchSignalId,
                    ValueSwitchMap = c.ValueSwitchMap,
                    Enable = c.Enable,
                    SortOrder = c.SortOrder
                };
                var value = ResolveColumnValue(colEntity, cellValue, attrs, signalValues, conditionValues);
                if (ProcessColumnKinds.IsDisplay(c.ColumnKind))
                {
                    displayItems.Add(new ProcessSheetDisplayItemDto
                    {
                        ParamName = c.ParamName,
                        ValueText = value,
                        SortOrder = c.SortOrder
                    });
                    continue;
                }
                items.Add(new ProcessSheetWriteItemDto
                {
                ParamName = c.ParamName,
                SignalConfigId = c.SignalConfigId,
                AddressType = c.AddressType,
                Address = c.Address ?? c.StartByte ?? 0,
                DbNumber = c.DbNumber,
                StartByte = c.StartByte,
                Bit = c.Bit,
                DataType = c.DataType,
                AddressRaw = c.AddressRaw,
                    ValueText = value
                });
            }

            return new ProcessSheetMatchResult
            {
                Matched = true,
                Message = message,
                SheetId = hitSheet.Id,
                SheetName = hitSheet.Name,
                RowId = hitRow.Id,
                RowSortOrder = hitRow.SortOrder,
                Conditions = hitRow.Conditions
                    .OrderBy(c => c.DisplayOrder)
                    .Select(c => new ProcessSheetConditionDto
                    {
                        ConditionColumnId = c.ConditionColumnId,
                        SourceType = string.IsNullOrWhiteSpace(c.SourceType) ? "ProductAttribute" : c.SourceType,
                        AttributeKey = c.AttributeKey,
                        SignalConfigId = c.SignalConfigId,
                        SourceSwitchSignalId = c.SourceSwitchSignalId,
                        SourceKeyRules = ConditionSourceSwitch.Deserialize(c.SourceKeyMap),
                        AttributeValue = c.AttributeValue
                    }).ToList(),
                Items = items,
                DisplayItems = displayItems
            };
        }

        private async Task<ProcessSheetMatchSnapshot> BuildProcessMatchSnapshotAsync(string deviceName, CancellationToken ct)
        {
            var sheets = await _db.ProcessSheets.AsNoTracking()
                .Where(s => s.DeviceName == deviceName && s.Enable)
                .OrderByDescending(s => s.Priority).ThenBy(s => s.Name)
                .Select(s => new { s.Id, s.Name, s.Priority })
                .ToListAsync(ct);

            var result = new ProcessSheetMatchSnapshot { DeviceName = deviceName, BuiltAtUtc = DateTime.UtcNow };
            if (sheets.Count == 0) return result;

            var sheetIds = sheets.Select(s => s.Id).ToList();
            var columns = await _db.ProcessSheetColumns.AsNoTracking()
                .Where(c => sheetIds.Contains(c.SheetId)).ToListAsync(ct);
            var condCols = await _db.ProcessSheetConditionColumns.AsNoTracking()
                .Where(c => sheetIds.Contains(c.SheetId)).ToListAsync(ct);
            var rows = await _db.ProcessSheetRows.AsNoTracking()
                .Where(r => sheetIds.Contains(r.SheetId))
                .Select(r => new { r.Id, r.SheetId, r.Enable, r.SortOrder })
                .ToListAsync(ct);
            var rowIds = rows.Select(r => r.Id).ToList();
            var conditions = rowIds.Count == 0
                ? new List<ProcessSheetRowCondition>()
                : await _db.ProcessSheetRowConditions.AsNoTracking()
                    .Where(c => rowIds.Contains(c.RowId)).ToListAsync(ct);
            var cells = rowIds.Count == 0
                ? new List<(long RowId, long ColumnId, string ValueText)>()
                : (await _db.ProcessSheetCells.AsNoTracking()
                    .Where(c => rowIds.Contains(c.RowId))
                    .Select(c => new { c.RowId, c.ColumnId, c.ValueText })
                    .ToListAsync(ct))
                .Select(c => (RowId: c.RowId, ColumnId: c.ColumnId, ValueText: c.ValueText ?? "")).ToList();

            var colsBySheet = columns.GroupBy(c => c.SheetId).ToDictionary(g => g.Key, g => g.ToList());
            var condColsBySheet = condCols.GroupBy(c => c.SheetId).ToDictionary(g => g.Key, g => g.ToList());
            var rowsBySheet = rows.GroupBy(r => r.SheetId).ToDictionary(g => g.Key, g => g.ToList());
            var condsByRow = conditions.GroupBy(c => c.RowId).ToDictionary(g => g.Key, g => g.ToList());
            var cellsByRow = new Dictionary<long, Dictionary<long, string>>();
            foreach (var c in cells)
            {
                if (!cellsByRow.TryGetValue(c.RowId, out var d))
                    cellsByRow[c.RowId] = d = new Dictionary<long, string>();
                d[c.ColumnId] = c.ValueText;
            }

            foreach (var s in sheets)
            {
                colsBySheet.TryGetValue(s.Id, out var scols);
                condColsBySheet.TryGetValue(s.Id, out var scconds);
                rowsBySheet.TryGetValue(s.Id, out var srows);
                result.Sheets.Add(new ProcessSheetSnap
                {
                    Id = s.Id,
                    Name = s.Name,
                    Priority = s.Priority,
                    Columns = (scols ?? new()).Select(c => new ProcessColumnSnap
                    {
                        Id = c.Id,
                        ParamName = c.ParamName,
                        ColumnKind = c.ColumnKind,
                        ValueSource = c.ValueSource,
                        LookupTableId = c.LookupTableId,
                        LookupColumnKey = c.LookupColumnKey,
                        SignalConfigId = c.SignalConfigId,
                        AddressType = c.AddressType,
                        Address = c.Address,
                        DbNumber = c.DbNumber,
                        StartByte = c.StartByte,
                        Bit = c.Bit,
                        DataType = c.DataType,
                        AddressRaw = c.AddressRaw,
                        ValueSwitchSignalId = c.ValueSwitchSignalId,
                        ValueSwitchMap = c.ValueSwitchMap,
                        Enable = c.Enable,
                        SortOrder = c.SortOrder
                    }).ToList(),
                    ConditionColumns = (scconds ?? new()).Select(c => new ProcessCondColSnap
                    {
                        Id = c.Id,
                        Name = c.Name,
                        SourceType = c.SourceType,
                        AttributeKey = c.AttributeKey,
                        SignalConfigId = c.SignalConfigId,
                        LookupTableId = c.LookupTableId,
                        SourceSwitchSignalId = c.SourceSwitchSignalId,
                        SourceKeyMap = c.SourceKeyMap,
                        Enable = c.Enable,
                        SortOrder = c.SortOrder
                    }).ToList(),
                    Rows = (srows ?? new()).Select(r =>
                    {
                        condsByRow.TryGetValue(r.Id, out var rc);
                        cellsByRow.TryGetValue(r.Id, out var cellsMap);
                        return new ProcessRowSnap
                        {
                            Id = r.Id,
                            Enable = r.Enable,
                            SortOrder = r.SortOrder,
                            Conditions = (rc ?? new()).Select(c => new ProcessCondSnap
                            {
                                ConditionColumnId = c.ConditionColumnId,
                                SourceType = c.SourceType,
                                AttributeKey = c.AttributeKey,
                                AttributeValue = c.AttributeValue,
                                SignalConfigId = c.SignalConfigId,
                                SourceSwitchSignalId = c.SourceSwitchSignalId,
                                SourceKeyMap = c.SourceKeyMap,
                                DisplayOrder = c.DisplayOrder
                            }).ToList(),
                            CellsByColumnId = cellsMap ?? new Dictionary<long, string>()
                        };
                    }).ToList()
                });
            }

            return result;
        }

        public async Task<ProcessSheetDownloadResult> DownloadAsync(ProcessSheetMatchRequest req, CancellationToken ct = default)
        {
            var match = await MatchAsync(req, ct);
            if (!match.Matched)
            {
                return new ProcessSheetDownloadResult
                {
                    Success = false,
                    Message = match.Message,
                    Match = match
                };
            }

            var commands = new List<RobotWriteItemRequest>();
            foreach (var item in match.Items)
            {
                if (!TryBuildWrite(item, out var write, out var err))
                {
                    return new ProcessSheetDownloadResult
                    {
                        Success = false,
                        Message = $"参数「{item.ParamName}」无法写入: {err}",
                        Match = match
                    };
                }
                commands.Add(write);
            }

            if (commands.Count == 0)
            {
                // 仅展示列命中：匹配成功但不下发
                if (match.DisplayItems.Count > 0)
                {
                    return new ProcessSheetDownloadResult
                    {
                        Success = true,
                        Message = "匹配成功（仅展示项，无写入地址）",
                        Match = match
                    };
                }
                return new ProcessSheetDownloadResult
                {
                    Success = false,
                    Message = "匹配行没有可写入参数",
                    Match = match
                };
            }

            try
            {
                var writeResult = await _writeService.WriteBatchAsync(req.DeviceName.Trim(), new RobotWriteBatchRequest
                {
                    Commands = commands,
                    AllowUnconfiguredAddresses = req.AllowUnconfiguredAddresses || match.Items.Any(i => i.SignalConfigId is null or <= 0),
                    Operator = req.Operator,
                    Reason = req.Reason ?? $"process-sheet:{match.SheetId}:row:{match.RowId}"
                }, ct);

                return new ProcessSheetDownloadResult
                {
                    Success = writeResult.Success,
                    Message = writeResult.Success ? "下发成功" : "部分或全部写入失败",
                    Match = match,
                    WriteResult = writeResult
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "工艺参数表下发失败 Device={Device}", req.DeviceName);
                return new ProcessSheetDownloadResult
                {
                    Success = false,
                    Message = ex.Message,
                    Match = match
                };
            }
        }

        private static bool TryBuildWrite(ProcessSheetWriteItemDto item, out RobotWriteItemRequest req, out string error)
        {
            req = new RobotWriteItemRequest
            {
                AddressType = item.AddressType,
                Address = item.Address,
                DbNumber = item.DbNumber,
                StartByte = item.StartByte ?? item.Address,
                Bit = item.Bit,
                DataType = item.DataType,
                AddressRaw = item.AddressRaw,
                ClientTag = item.ParamName
            };
            error = string.Empty;
            if (string.IsNullOrWhiteSpace(item.AddressType) && item.SignalConfigId is not > 0)
            {
                error = "尚未配置写入信号/地址，请先在工艺表列中补配";
                return false;
            }
            var value = item.ValueText?.Trim() ?? string.Empty;
            var dt = (item.DataType ?? string.Empty).Trim();
            var isBool = string.Equals(dt, "Bool", StringComparison.OrdinalIgnoreCase)
                         || string.Equals(dt, "BOOL", StringComparison.OrdinalIgnoreCase)
                         || item.AddressType is "DI" or "DO" or "UO";

            if (isBool)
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
                error = $"布尔值无效: {value}";
                return false;
            }

            if (!double.TryParse(value, out var num))
            {
                error = $"数值无效: {value}";
                return false;
            }
            req.Value = num;
            if (string.IsNullOrWhiteSpace(req.DataType)
                && item.AddressType is "DB" or "I" or "Q" or "M")
            {
                req.DataType = "Real";
            }
            return true;
        }

        private static bool RowMatches(
            ProcessSheetRow row,
            IReadOnlyDictionary<string, string> attrs,
            IReadOnlyDictionary<long, string> signalValues,
            IReadOnlyDictionary<long, ProcessSheetConditionColumn>? conditionColumns = null)
            => EvaluateRowMismatches(row, attrs, signalValues, conditionColumns).Count == 0;

        /// <summary>
        /// 评估一行：返回空列表表示命中；否则为未匹配条件明细（会评完全部条件，不只停在第一项）。
        /// </summary>
        private static List<ProcessSheetMatchMismatchDto> EvaluateRowMismatches(
            ProcessSheetRow row,
            IReadOnlyDictionary<string, string> attrs,
            IReadOnlyDictionary<long, string> signalValues,
            IReadOnlyDictionary<long, ProcessSheetConditionColumn>? conditionColumns = null)
        {
            var mismatches = new List<ProcessSheetMatchMismatchDto>();
            var conditions = row.Conditions?.ToList() ?? new List<ProcessSheetRowCondition>();
            if (conditions.Count == 0)
            {
                mismatches.Add(new ProcessSheetMatchMismatchDto
                {
                    ColumnName = "(整行)",
                    Reason = "无有效条件"
                });
                return mismatches;
            }

            var active = conditions
                .Where(c =>
                {
                    if (c.ConditionColumnId is not > 0 || conditionColumns == null)
                        return true;
                    if (!conditionColumns.TryGetValue(c.ConditionColumnId.Value, out var col))
                        return true;
                    return col.Enable;
                })
                .OrderBy(x => x.DisplayOrder)
                .ToList();
            if (active.Count == 0)
            {
                mismatches.Add(new ProcessSheetMatchMismatchDto
                {
                    ColumnName = "(整行)",
                    Reason = "无有效条件"
                });
                return mismatches;
            }

            var evaluated = 0;
            foreach (var c in active)
            {
                var colName = ResolveConditionColumnName(c, conditionColumns);

                // 条件列定义优先（行上可能缺 SourceKeyMap / 默认键）
                var fallbackType = NormalizeSourceType(c.SourceType);
                var fallbackKey = (c.AttributeKey ?? "").Trim();
                var fallbackSignalId = c.SignalConfigId;
                var switchId = c.SourceSwitchSignalId;
                var sourceKeyMap = c.SourceKeyMap;
                if (c.ConditionColumnId is > 0
                    && conditionColumns != null
                    && conditionColumns.TryGetValue(c.ConditionColumnId.Value, out var colMeta))
                {
                    fallbackType = NormalizeSourceType(colMeta.SourceType);
                    if (!string.IsNullOrWhiteSpace(colMeta.AttributeKey))
                        fallbackKey = colMeta.AttributeKey.Trim();
                    if (colMeta.SignalConfigId is > 0)
                        fallbackSignalId = colMeta.SignalConfigId;
                    if (colMeta.SourceSwitchSignalId is > 0)
                        switchId = colMeta.SourceSwitchSignalId;
                    if (!string.IsNullOrWhiteSpace(colMeta.SourceKeyMap))
                        sourceKeyMap = colMeta.SourceKeyMap;
                }

                string? driveValue = null;
                if (switchId is > 0 && signalValues.TryGetValue(switchId.Value, out var driveRaw))
                    driveValue = driveRaw;

                if (!ConditionSourceSwitch.TryResolveSource(
                        fallbackType,
                        fallbackKey,
                        fallbackSignalId,
                        switchId,
                        sourceKeyMap,
                        signalValues,
                        out var resolvedType,
                        out var attributeKey,
                        out var signalConfigId))
                {
                    mismatches.Add(MakeMismatch(
                        colName, fallbackType, fallbackKey, c.AttributeValue, null,
                        "来源无法解析（无默认键且切换规则未命中）",
                        switchId, driveValue, null));
                    continue;
                }

                var isSignal = string.Equals(resolvedType, "Signal", StringComparison.OrdinalIgnoreCase);
                if (isSignal && signalConfigId is not > 0)
                    continue;

                // 表侧期望为导入占位（空/0/9999…）→ 本条件不参与筛选
                if (MatchPlaceholder.IsIgnored(c.AttributeValue))
                    continue;

                string actual;
                string? missReason = null;
                if (isSignal)
                {
                    if (!signalValues.TryGetValue(signalConfigId!.Value, out actual!))
                    {
                        actual = string.Empty;
                        missReason = "信号未读到";
                    }
                    actual ??= string.Empty;
                }
                else
                {
                    if (!attrs.TryGetValue(attributeKey, out actual!))
                    {
                        var hit = attrs.FirstOrDefault(kv =>
                            string.Equals(kv.Key, attributeKey, StringComparison.OrdinalIgnoreCase));
                        if (string.IsNullOrEmpty(hit.Key))
                        {
                            actual = string.Empty;
                            missReason = "缺属性";
                        }
                        else actual = hit.Value;
                    }
                    actual ??= string.Empty;
                }

                // 实际值为 null/空：不得整列跳过；应与「导入占位符写成」行对齐
                // （期望侧若为占位已在上方跳过，故空实际值只会落在期望为真实值的行 → 判不等）
                evaluated++;
                var expected = c.AttributeValue ?? string.Empty;

                // 空/null 实际值：等价于匹配期望侧占位（防御：期望未标 ignore 时仍按占位族比对）
                if (MatchPlaceholder.IsEmptyOrNull(actual))
                {
                    if (MatchPlaceholder.IsIgnored(expected))
                        continue;
                    mismatches.Add(MakeMismatch(
                        colName, resolvedType, attributeKey, expected, actual,
                        missReason ?? "空值未匹配（期望非导入占位）",
                        switchId, driveValue, signalConfigId));
                    continue;
                }

                if (ValuesEqualForMatch(resolvedType, actual, expected))
                    continue;

                mismatches.Add(MakeMismatch(
                    colName, resolvedType, attributeKey, expected, actual,
                    missReason ?? "值不等",
                    switchId, driveValue, signalConfigId));
            }

            if (evaluated == 0 && mismatches.Count == 0)
            {
                mismatches.Add(new ProcessSheetMatchMismatchDto
                {
                    ColumnName = "(整行)",
                    Reason = "无有效条件"
                });
            }

            return mismatches;
        }

        private static string ResolveConditionColumnName(
            ProcessSheetRowCondition c,
            IReadOnlyDictionary<long, ProcessSheetConditionColumn>? conditionColumns)
        {
            if (c.ConditionColumnId is > 0
                && conditionColumns != null
                && conditionColumns.TryGetValue(c.ConditionColumnId.Value, out var col)
                && !string.IsNullOrWhiteSpace(col.Name))
                return col.Name.Trim();
            if (!string.IsNullOrWhiteSpace(c.AttributeKey))
                return c.AttributeKey.Trim();
            return "条件";
        }

        private static ProcessSheetMatchMismatchDto MakeMismatch(
            string columnName,
            string sourceType,
            string attributeKey,
            string? expected,
            string? actual,
            string reason,
            long? driveSignalId,
            string? driveValue,
            long? resolvedSignalConfigId)
            => new()
            {
                ColumnName = columnName,
                SourceType = sourceType,
                AttributeKey = attributeKey,
                Expected = expected,
                Actual = actual,
                Reason = reason,
                DriveSignalId = driveSignalId is > 0 ? driveSignalId : null,
                DriveValue = driveValue,
                ResolvedSignalConfigId = resolvedSignalConfigId is > 0 ? resolvedSignalConfigId : null
            };

        /// <summary>失配项是否来自设备信号（试匹配 JSON 无法替代）。</summary>
        private static bool IsSignalSourceMismatch(ProcessSheetMatchMismatchDto m)
            => string.Equals(m.SourceType, "Signal", StringComparison.OrdinalIgnoreCase);

        /// <summary>对齐分段库：去空白 + 工单区分大小写 + 数值等价（3/3.0）。</summary>
        private static bool ValuesEqualForMatch(string resolvedType, string? actual, string? expected)
        {
            var a = (actual ?? string.Empty).Trim();
            var e = (expected ?? string.Empty).Trim();
            var cmp = string.Equals(resolvedType, "WorkOrderAttribute", StringComparison.OrdinalIgnoreCase)
                    ? StringComparison.Ordinal
                    : StringComparison.OrdinalIgnoreCase;
            if (string.Equals(a, e, cmp)) return true;
            if (double.TryParse(a, NumberStyles.Float, CultureInfo.InvariantCulture, out var na)
                && double.TryParse(e, NumberStyles.Float, CultureInfo.InvariantCulture, out var ne))
                return Math.Abs(na - ne) < 1e-9;
            if (double.TryParse(a, NumberStyles.Float, CultureInfo.CurrentCulture, out na)
                && double.TryParse(e, NumberStyles.Float, CultureInfo.CurrentCulture, out ne))
                return Math.Abs(na - ne) < 1e-9;
                    return false;
        }

        private static string NormalizeSourceType(string? t) => (t ?? "ProductAttribute").Trim() switch
        {
            "Signal" => "Signal",
            "Custom" => "Custom",
            "WorkOrderAttribute" => "WorkOrderAttribute",
            "LookupOutput" => "LookupOutput",
            _ => "ProductAttribute"
        };

        /// <summary>
        /// 信号条件列：AttributeKey 必须与 SignalConfigId 对齐，避免切换信号后仍残留旧的 signal:旧Id。
        /// </summary>
        private static string ResolveConditionAttributeKey(string sourceType, string? attributeKey, long? signalConfigId)
        {
            if (string.Equals(sourceType, "Signal", StringComparison.OrdinalIgnoreCase))
            {
                if (signalConfigId is > 0)
                    return $"signal:{signalConfigId.Value}";
                return (attributeKey ?? string.Empty).Trim();
            }
            return (attributeKey ?? string.Empty).Trim();
        }

        /// <summary>写入列绑定信号时，用信号地址覆盖列地址（切换信号后立即生效）。</summary>
        private async Task ApplyWriteColumnFromSignalAsync(
            ProcessSheetColumn entity,
            long? signalConfigId,
            CancellationToken ct)
        {
            if (signalConfigId is not > 0) return;
            if (ProcessColumnKinds.IsDisplay(entity.ColumnKind)) return;

            var fanuc = await _db.SignalFanucConfigs.AsNoTracking()
                .FirstOrDefaultAsync(s => s.Id == signalConfigId.Value, ct);
            if (fanuc != null)
            {
                entity.SignalConfigId = fanuc.Id;
                entity.AddressType = (fanuc.AddressType ?? "").Trim().ToUpperInvariant();
                entity.Address = fanuc.Address;
                entity.DbNumber = null;
                entity.StartByte = null;
                entity.Bit = null;
                entity.DataType = string.IsNullOrWhiteSpace(fanuc.DataType) ? null : fanuc.DataType.Trim();
                entity.AddressRaw = string.IsNullOrWhiteSpace(entity.AddressType)
                    ? null
                    : $"{entity.AddressType}[{fanuc.Address}]";
                return;
            }

            var s7 = await _db.SignalSiemensConfigs.AsNoTracking()
                .FirstOrDefaultAsync(s => s.Id == signalConfigId.Value, ct);
            if (s7 == null) return;

            entity.SignalConfigId = s7.Id;
            entity.AddressType = (s7.AddressType ?? "DB").Trim().ToUpperInvariant();
            entity.Address = s7.StartByte;
            entity.DbNumber = s7.DbNumber;
            entity.StartByte = s7.StartByte;
            entity.Bit = s7.Bit;
            entity.DataType = string.IsNullOrWhiteSpace(s7.DataType) ? null : s7.DataType.Trim();
            entity.AddressRaw = string.IsNullOrWhiteSpace(s7.AddressRaw) ? null : s7.AddressRaw.Trim();
        }

        /// <summary>列默认值来源落库：Sheet | Lookup | Condition</summary>
        private static string NormalizeValueSource(string? t)
        {
            var s = (t ?? string.Empty).Trim();
            if (string.Equals(s, "Lookup", StringComparison.OrdinalIgnoreCase)) return "Lookup";
            if (string.Equals(s, "Condition", StringComparison.OrdinalIgnoreCase)) return "Condition";
            return "Sheet";
        }

        /// <summary>匹配时值来源（含切换规则）：Sheet | Lookup | Condition | 属性类</summary>
        private static string NormalizeValueSourceKind(string? t) => (t ?? "Sheet").Trim() switch
        {
            "Lookup" => "Lookup",
            "Condition" => "Condition",
            "WorkOrderAttribute" => "WorkOrderAttribute",
            "ProductAttribute" => "ProductAttribute",
            "Custom" => "Custom",
            _ => "Sheet"
        };

        private static void ApplyColumnValueSwitch(ProcessSheetColumn entity, ProcessSheetColumnDto dto)
        {
            entity.ValueSwitchSignalId = ConditionSourceSwitch.NormalizeSignalId(dto.ValueSwitchSignalId);
            entity.ValueSwitchMap = ConditionSourceSwitch.Serialize(
                null, dto.ValueSwitchSignalId, dto.ValueSourceRules);
        }

        private static string ResolveColumnValue(
            ProcessSheetColumn c,
            string cellValue,
            IReadOnlyDictionary<string, string> attrs,
            IReadOnlyDictionary<long, string> signalValues,
            IReadOnlyDictionary<string, string>? conditionValuesByKey = null)
        {
            var fallbackKey = (c.LookupColumnKey ?? string.Empty).Trim();
            if (!ConditionSourceSwitch.TryResolveSource(
                    NormalizeValueSourceKind(c.ValueSource),
                    fallbackKey,
                    null,
                    c.ValueSwitchSignalId,
                    c.ValueSwitchMap,
                    signalValues,
                    out var sourceKind,
                    out var key,
                    out _))
            {
                // 切换失败时回退单元格，避免整表匹配成功却无值
                return cellValue;
            }

            sourceKind = NormalizeValueSourceKind(sourceKind);
            if (sourceKind == "Sheet")
                return cellValue;

            // 本表条件列：取匹配行上该条件列的期望值（按当前 sheet 的条件列隔离）
            if (sourceKind == "Condition")
            {
                if (!string.IsNullOrEmpty(key)
                    && conditionValuesByKey != null
                    && conditionValuesByKey.TryGetValue(key, out var condVal)
                    && condVal != null)
                {
                    return condVal;
                }
                return cellValue;
            }

            if (!string.IsNullOrEmpty(key) && attrs.TryGetValue(key, out var attrVal) && attrVal != null)
                return attrVal;

            // Lookup/属性缺键时回退单元格（与旧 Lookup 行为一致）
            return cellValue;
        }

        /// <summary>
        /// 构建「当前匹配行」条件列取值字典：条件列 Id、Name 均可索引。
        /// 仅使用 hitSheet 自身的 ConditionColumns，避免跨工艺表串值。
        /// </summary>
        private static Dictionary<string, string> BuildConditionValueMap(
            ProcessSheetSnap hitSheet,
            ProcessRowSnap hitRow)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var byId = hitSheet.ConditionColumns.ToDictionary(c => c.Id, c => c);
            foreach (var cond in hitRow.Conditions)
            {
                var val = cond.AttributeValue ?? string.Empty;
                if (cond.ConditionColumnId is > 0)
                {
                    var idKey = cond.ConditionColumnId.Value.ToString();
                    map[idKey] = val;
                    if (byId.TryGetValue(cond.ConditionColumnId.Value, out var meta)
                        && !string.IsNullOrWhiteSpace(meta.Name))
                    {
                        map[meta.Name.Trim()] = val;
                    }
                }
                else if (!string.IsNullOrWhiteSpace(cond.AttributeKey))
                {
                    // 兜底：旧数据无 ConditionColumnId 时按 AttributeKey 对齐条件列名
                    map[cond.AttributeKey.Trim()] = val;
                }
            }
            return map;
        }

        private async Task<string?> ReadSignalTextAsync(string deviceName, long signalConfigId, CancellationToken ct)
        {
            var device = await _db.DeviceConfigs.AsNoTracking().FirstOrDefaultAsync(d => d.DeviceName == deviceName, ct);
            if (device == null) return null;
            var type = (device.DeviceType ?? "FANUC").Trim().ToUpperInvariant();
            if (type is "" or "FANUC")
            {
                var signal = await _db.SignalFanucConfigs.AsNoTracking().FirstOrDefaultAsync(s => s.Id == signalConfigId, ct);
                if (signal == null) return null;
                var comm = _fanucManager.Get(deviceName);
                if (comm == null || !comm.IsConnected) throw new InvalidOperationException($"设备 {deviceName} 未连接");
                return (signal.AddressType ?? "").ToUpperInvariant() switch
                {
                    "R" => (await comm.ReadRAsync(signal.Address)).ToString(System.Globalization.CultureInfo.InvariantCulture),
                    "GI" => (await comm.ReadGIAsync(signal.Address)).ToString(System.Globalization.CultureInfo.InvariantCulture),
                    "GO" => (await comm.ReadGOAsync(signal.Address)).ToString(System.Globalization.CultureInfo.InvariantCulture),
                    "DI" => (await comm.ReadDIAsync(signal.Address)) ? "1" : "0",
                    "DO" => (await comm.ReadDOAsync(signal.Address)) ? "1" : "0",
                    _ => throw new InvalidOperationException($"不支持地址类型 {signal.AddressType}")
                };
            }
            if (type is "SIEMENS_S7" or "SIEMENS" or "S7")
            {
                var signal = await _db.SignalSiemensConfigs.AsNoTracking().FirstOrDefaultAsync(s => s.Id == signalConfigId, ct);
                if (signal == null) return null;
                var comm = _siemensManager.Get(deviceName);
                if (comm == null || !comm.IsConnected) throw new InvalidOperationException($"设备 {deviceName} 未连接");
                var value = await comm.ReadSignalAsync(signal);
                if (value is bool b) return b ? "1" : "0";
                return value?.ToString();
            }
            throw new InvalidOperationException($"设备类型 {type} 暂不支持读取");
        }

        private static Dictionary<string, string> NormalizeAttributes(IDictionary<string, string>? attributes)
        {
            var dict = new Dictionary<string, string>(StringComparer.Ordinal);
            if (attributes == null) return dict;
            foreach (var kv in attributes)
            {
                if (string.IsNullOrWhiteSpace(kv.Key)) continue;
                dict[kv.Key.Trim()] = kv.Value?.Trim() ?? string.Empty;
            }
            return dict;
        }

        private async Task<ProcessSheet?> LoadSheetTrackedAsync(long id, bool asNoTracking, CancellationToken ct)
            => await LoadSheetTrackedAsync(id, asNoTracking, includeRows: true, ct);

        private async Task<string> AllocateProcessSheetCloneNameAsync(string deviceName, string preferred, CancellationToken ct)
        {
            var baseName = string.IsNullOrWhiteSpace(preferred) ? "副本" : preferred.Trim();
            var existing = await _db.ProcessSheets.AsNoTracking()
                .Where(s => s.DeviceName == deviceName)
                .Select(s => s.Name)
                .ToListAsync(ct);
            var set = new HashSet<string>(existing, StringComparer.OrdinalIgnoreCase);
            if (!set.Contains(baseName)) return baseName;
            for (var i = 2; i < 10000; i++)
            {
                var candidate = $"{baseName}{i}";
                if (!set.Contains(candidate)) return candidate;
            }
            return $"{baseName}_{DateTime.UtcNow:yyyyMMddHHmmss}";
        }

        private async Task<ProcessSheet?> LoadSheetTrackedAsync(long id, bool asNoTracking, bool includeRows, CancellationToken ct)
        {
            _db.Database.SetCommandTimeout(TimeSpan.FromMinutes(5));
            IQueryable<ProcessSheet> q = _db.ProcessSheets
                .Include(s => s.Columns)
                .Include(s => s.ConditionColumns);
            if (includeRows)
            {
                q = q
                    .AsSplitQuery()
                    .Include(s => s.Rows).ThenInclude(r => r.Conditions)
                    .Include(s => s.Rows).ThenInclude(r => r.Cells);
            }
            if (asNoTracking) q = q.AsNoTracking();
            return await q.FirstOrDefaultAsync(s => s.Id == id, ct);
        }

        private static string ConditionColumnMetaSignature(
            string? sourceType,
            string? attributeKey,
            long? signalConfigId,
            long? sourceSwitchSignalId,
            string? sourceKeyMap)
        {
            var st = NormalizeSourceType(sourceType);
            var key = (attributeKey ?? string.Empty).Trim();
            return $"{st}|{key}|{signalConfigId}{ConditionSourceSwitch.SignaturePart(sourceSwitchSignalId, sourceKeyMap)}";
        }

        private static string ConditionColumnMetaSignature(ProcessSheetConditionColumn c)
            => ConditionColumnMetaSignature(c.SourceType, c.AttributeKey, c.SignalConfigId, c.SourceSwitchSignalId, c.SourceKeyMap);

        private static string ConditionColumnMetaSignature(ProcessSheetRowCondition c)
            => ConditionColumnMetaSignature(c.SourceType, c.AttributeKey, c.SignalConfigId, c.SourceSwitchSignalId, c.SourceKeyMap);

        private Dictionary<string, ProcessSheetConditionColumn> PersistConditionColumnsReplace(
            long sheetId,
            IReadOnlyList<ProcessSheetConditionColumnDto>? columns)
        {
            var list = columns ?? new List<ProcessSheetConditionColumnDto>();
            var map = new Dictionary<string, ProcessSheetConditionColumn>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < list.Count; i++)
            {
                var c = list[i];
                var sourceType = NormalizeSourceType(c.SourceType);
                var attrKey = ResolveConditionAttributeKey(sourceType, c.AttributeKey, c.SignalConfigId);
                var name = !string.IsNullOrWhiteSpace(c.Name) ? c.Name.Trim()
                    : (!string.IsNullOrEmpty(attrKey) ? attrKey : string.Empty);
                if (string.IsNullOrEmpty(name)) continue;
                if (string.IsNullOrEmpty(attrKey)) attrKey = name;

                var entity = new ProcessSheetConditionColumn
                {
                    SheetId = sheetId,
                    Name = name,
                    SourceType = sourceType,
                    AttributeKey = attrKey,
                    SignalConfigId = sourceType == "Signal" ? c.SignalConfigId : null,
                    LookupTableId = c.LookupTableId,
                    SourceSwitchSignalId = ConditionSourceSwitch.NormalizeSignalId(sourceType, c.SourceSwitchSignalId),
                    SourceKeyMap = ConditionSourceSwitch.Serialize(sourceType, c.SourceSwitchSignalId, c.SourceKeyRules),
                    SortOrder = c.SortOrder != 0 ? c.SortOrder : i,
                    Enable = c.Enable,
                    CreatedAt = DateTime.UtcNow
                };
                _db.ProcessSheetConditionColumns.Add(entity);
                var key = !string.IsNullOrWhiteSpace(c.ClientKey)
                    ? c.ClientKey!
                    : (c.Id?.ToString() ?? $"cond-col-{i}");
                map[key] = entity;
            }
            return map;
        }

        private static List<ProcessSheetRowCondition> ResolveRowConditions(
            ProcessSheetRowDto row,
            IReadOnlyDictionary<string, ProcessSheetConditionColumn> condColsByKey,
            IEnumerable<ProcessSheetConditionColumn> orderedCols)
        {
            var cols = (orderedCols ?? Enumerable.Empty<ProcessSheetConditionColumn>())
                .OrderBy(c => c.SortOrder).ThenBy(c => c.Id)
                .ToList();
            var hasCells = row.ConditionCells != null && row.ConditionCells.Count > 0;
            var hasLegacy = row.Conditions != null && row.Conditions.Count > 0;

            // ConditionCells 优先；否则有 Conditions 走遗留展开；再否则有条件列则按列写空值
            if (hasCells && cols.Count > 0)
                return BuildConditionsFromConditionColumns(row, condColsByKey, cols);
            if (hasLegacy)
                return BuildConditionsFromLegacy(row, condColsByKey, cols);
            if (cols.Count > 0)
                return BuildConditionsFromConditionColumns(row, condColsByKey, cols);
            return new List<ProcessSheetRowCondition>();
        }

        private static List<ProcessSheetRowCondition> BuildConditionsFromConditionColumns(
            ProcessSheetRowDto row,
            IReadOnlyDictionary<string, ProcessSheetConditionColumn> condColsByKey,
            IReadOnlyList<ProcessSheetConditionColumn> cols)
        {
            var result = new List<ProcessSheetRowCondition>();
            var displayOrder = 0;
            foreach (var col in cols)
            {
                if (!col.Enable) continue; // 停用列不写条件

                var value = string.Empty;
                if (row.ConditionCells != null)
                {
                    if (col.Id > 0 && row.ConditionCells.TryGetValue(col.Id.ToString(), out var byId))
                        value = byId?.Trim() ?? string.Empty;
                    else
                    {
                        foreach (var kv in condColsByKey)
                        {
                            if (!ReferenceEquals(kv.Value, col) && (col.Id == 0 || kv.Value.Id != col.Id))
                                continue;
                            if (row.ConditionCells.TryGetValue(kv.Key, out var byKey))
                            {
                                value = byKey?.Trim() ?? string.Empty;
                                break;
                            }
                        }
                    }
                }

                var sourceType = NormalizeSourceType(col.SourceType);
                var rc = new ProcessSheetRowCondition
                {
                    SourceType = sourceType,
                    AttributeKey = ResolveConditionAttributeKey(sourceType, col.AttributeKey, col.SignalConfigId),
                    SignalConfigId = sourceType == "Signal" ? col.SignalConfigId : null,
                    SourceSwitchSignalId = col.SourceSwitchSignalId,
                    SourceKeyMap = col.SourceKeyMap,
                    AttributeValue = value,
                    DisplayOrder = displayOrder++
                };
                if (col.Id > 0)
                    rc.ConditionColumnId = col.Id;
                else
                    rc.ConditionColumn = col;
                result.Add(rc);
            }
            return result;
        }

        private static List<ProcessSheetRowCondition> BuildConditionsFromLegacy(
            ProcessSheetRowDto row,
            IReadOnlyDictionary<string, ProcessSheetConditionColumn> condColsByKey,
            IReadOnlyList<ProcessSheetConditionColumn> cols)
        {
            var list = new List<ProcessSheetRowCondition>();
            var raw = row.Conditions ?? new List<ProcessSheetConditionDto>();
            for (var ci = 0; ci < raw.Count; ci++)
            {
                var dto = raw[ci];
                var sourceType = NormalizeSourceType(dto.SourceType);
                var key = ResolveConditionAttributeKey(sourceType, dto.AttributeKey, dto.SignalConfigId);
                if (string.IsNullOrEmpty(key) && sourceType != "Signal")
                    continue;
                if (sourceType == "Signal" && dto.SignalConfigId is not > 0)
                    continue;

                var rc = new ProcessSheetRowCondition
                {
                    ConditionColumnId = dto.ConditionColumnId is > 0 ? dto.ConditionColumnId : null,
                    SourceType = sourceType,
                    AttributeKey = key,
                    SignalConfigId = sourceType == "Signal" ? dto.SignalConfigId : null,
                    SourceSwitchSignalId = ConditionSourceSwitch.NormalizeSignalId(sourceType, dto.SourceSwitchSignalId),
                    SourceKeyMap = ConditionSourceSwitch.Serialize(sourceType, dto.SourceSwitchSignalId, dto.SourceKeyRules),
                    AttributeValue = (dto.AttributeValue ?? string.Empty).Trim(),
                    DisplayOrder = list.Count
                };

                if (rc.ConditionColumnId is not > 0)
                {
                    ProcessSheetConditionColumn? matched = null;
                    if (!string.IsNullOrWhiteSpace(dto.ConditionColumnClientKey)
                        && condColsByKey.TryGetValue(dto.ConditionColumnClientKey!, out var byClient))
                        matched = byClient;
                    else if (dto.ConditionColumnId is > 0
                             && condColsByKey.TryGetValue(dto.ConditionColumnId.Value.ToString(), out var byId))
                        matched = byId;
                    else
                    {
                        var attrKey = (rc.AttributeKey ?? string.Empty).Trim();
                        matched = cols.FirstOrDefault(c =>
                            string.Equals(c.Name, attrKey, StringComparison.OrdinalIgnoreCase)
                            || string.Equals(c.AttributeKey, attrKey, StringComparison.OrdinalIgnoreCase)
                            || string.Equals(ConditionColumnMetaSignature(c), ConditionColumnMetaSignature(rc),
                                StringComparison.OrdinalIgnoreCase));
                    }

                    if (matched != null)
                    {
                        if (matched.Id > 0)
                            rc.ConditionColumnId = matched.Id;
                        else
                            rc.ConditionColumn = matched;
                    }
                }

                list.Add(rc);
            }
            return list;
        }

        private static ProcessSheetDetailDto ToDetail(ProcessSheet sheet)
        {
            var persistedCondCols = (sheet.ConditionColumns ?? Enumerable.Empty<ProcessSheetConditionColumn>())
                .OrderBy(c => c.SortOrder).ThenBy(c => c.Id)
                .ToList();

            // 无表级条件列但行上已有自由条件时，仅在 DTO 侧合成推断列（不落库）
            var inferred = new List<(string ClientKey, string Signature, ProcessSheetConditionColumnDto Dto)>();
            if (persistedCondCols.Count == 0)
            {
                var sigOrder = new List<string>();
                var sigToIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                foreach (var r in sheet.Rows ?? Enumerable.Empty<ProcessSheetRow>())
                {
                    foreach (var c in r.Conditions ?? Enumerable.Empty<ProcessSheetRowCondition>())
                    {
                        var sig = ConditionColumnMetaSignature(c);
                        if (sigToIndex.ContainsKey(sig)) continue;
                        sigToIndex[sig] = sigOrder.Count;
                        sigOrder.Add(sig);
                        var name = !string.IsNullOrWhiteSpace(c.AttributeKey)
                            ? c.AttributeKey.Trim()
                            : (c.SignalConfigId is > 0 ? $"signal:{c.SignalConfigId}" : $"cond-{sigOrder.Count}");
                        var clientKey = $"infer-{sigToIndex[sig]}";
                        inferred.Add((clientKey, sig, new ProcessSheetConditionColumnDto
                        {
                            Name = name,
                            SourceType = string.IsNullOrWhiteSpace(c.SourceType) ? "ProductAttribute" : c.SourceType,
                            AttributeKey = c.AttributeKey,
                            SignalConfigId = c.SignalConfigId,
                            SourceSwitchSignalId = c.SourceSwitchSignalId,
                            SourceKeyRules = ConditionSourceSwitch.Deserialize(c.SourceKeyMap),
                            SortOrder = sigToIndex[sig],
                            Enable = true,
                            ClientKey = clientKey
                        }));
                    }
                }
            }

            var conditionColumnDtos = persistedCondCols.Count > 0
                ? persistedCondCols.Select(c => new ProcessSheetConditionColumnDto
                {
                    Id = c.Id,
                    Name = c.Name,
                    SourceType = string.IsNullOrWhiteSpace(c.SourceType) ? "ProductAttribute" : c.SourceType,
                    AttributeKey = c.AttributeKey,
                    SignalConfigId = c.SignalConfigId,
                    LookupTableId = c.LookupTableId,
                    SourceSwitchSignalId = c.SourceSwitchSignalId,
                    SourceKeyRules = ConditionSourceSwitch.Deserialize(c.SourceKeyMap),
                    SortOrder = c.SortOrder,
                    Enable = c.Enable,
                    ClientKey = c.Id.ToString()
                }).ToList()
                : inferred.Select(x => x.Dto).ToList();

            var columns = sheet.Columns?
                .OrderBy(c => c.SortOrder).ThenBy(c => c.Id)
                .Select(c => new ProcessSheetColumnDto
                {
                    Id = c.Id,
                    ParamName = c.ParamName,
                    SignalConfigId = c.SignalConfigId,
                    AddressType = c.AddressType,
                    Address = c.Address,
                    DbNumber = c.DbNumber,
                    StartByte = c.StartByte,
                    Bit = c.Bit,
                    DataType = c.DataType,
                    AddressRaw = c.AddressRaw,
                    SortOrder = c.SortOrder,
                    ColumnKind = ProcessColumnKinds.Normalize(c.ColumnKind),
                    ValueSource = NormalizeValueSource(c.ValueSource),
                    LookupTableId = c.LookupTableId,
                    LookupColumnKey = c.LookupColumnKey,
                    ValueSwitchSignalId = c.ValueSwitchSignalId,
                    ValueSourceRules = ConditionSourceSwitch.Deserialize(c.ValueSwitchMap),
                    Enable = c.Enable,
                    ClientKey = c.Id.ToString()
                }).ToList() ?? new List<ProcessSheetColumnDto>();

            var rows = sheet.Rows?
                .OrderBy(r => r.SortOrder).ThenBy(r => r.Id)
                .Select(r =>
                {
                    var cells = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var cell in r.Cells ?? Array.Empty<ProcessSheetCell>())
                    {
                        var colId = cell.ColumnId != 0 ? cell.ColumnId : (cell.Column?.Id ?? 0);
                        cells[colId.ToString()] = cell.ValueText;
                    }

                    var rowConds = (r.Conditions ?? Array.Empty<ProcessSheetRowCondition>())
                        .OrderBy(c => c.DisplayOrder)
                        .ToList();
                    var conditionCells = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var c in rowConds)
                    {
                        string? cellKey = null;
                        if (c.ConditionColumnId is > 0)
                            cellKey = c.ConditionColumnId.Value.ToString();
                        else if (inferred.Count > 0)
                        {
                            var sig = ConditionColumnMetaSignature(c);
                            var hit = inferred.FirstOrDefault(x =>
                                string.Equals(x.Signature, sig, StringComparison.OrdinalIgnoreCase));
                            if (hit.ClientKey != null)
                                cellKey = hit.ClientKey;
                        }
                        if (cellKey != null)
                            conditionCells[cellKey] = c.AttributeValue ?? string.Empty;
                    }

                    return new ProcessSheetRowDto
                    {
                        Id = r.Id,
                        Enable = r.Enable,
                        SortOrder = r.SortOrder,
                        Remark = r.Remark,
                        ClientKey = r.Id.ToString(),
                        Conditions = rowConds
                            .Select(c => new ProcessSheetConditionDto
                            {
                                ConditionColumnId = c.ConditionColumnId,
                                SourceType = string.IsNullOrWhiteSpace(c.SourceType) ? "ProductAttribute" : c.SourceType,
                                AttributeKey = c.AttributeKey,
                                SignalConfigId = c.SignalConfigId,
                                SourceSwitchSignalId = c.SourceSwitchSignalId,
                                SourceKeyRules = ConditionSourceSwitch.Deserialize(c.SourceKeyMap),
                                AttributeValue = c.AttributeValue
                            }).ToList(),
                        ConditionCells = conditionCells,
                        Cells = cells
                    };
                }).ToList() ?? new List<ProcessSheetRowDto>();

            return new ProcessSheetDetailDto
            {
                Id = sheet.Id,
                DeviceName = sheet.DeviceName,
                Name = sheet.Name,
                Enable = sheet.Enable,
                Priority = sheet.Priority,
                Description = sheet.Description,
                Columns = columns,
                ConditionColumns = conditionColumnDtos,
                Rows = rows
            };
        }
    }
}
