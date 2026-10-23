using FanucDataCollector.Controllers.Models;
using FanucDataCollector.Data;
using FanucDataCollector.Data.Entities;
using FanucDataCollector.Options.Fanuc;
using FanucDataCollector.Options.Siemens;
using FanucDataCollector.Services.Fanuc;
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
        private readonly ILogger<ProcessSheetService> _logger;

        public ProcessSheetService(
            DeviceCollectionDbContext db,
            IRobotWriteService writeService,
            FanucRobotManager fanucManager,
            SiemensPlcManager siemensManager,
            ILogger<ProcessSheetService> logger)
        {
            _db = db;
            _writeService = writeService;
            _fanucManager = fanucManager;
            _siemensManager = siemensManager;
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
            => GetAsync(id, includeRows: true, ct);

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

            var full = await LoadSheetTrackedAsync(id, asNoTracking: true, ct);
            return ToDetail(full!);
        }

        public async Task DeleteAsync(long id, CancellationToken ct = default)
        {
            var entity = await _db.ProcessSheets.FirstOrDefaultAsync(s => s.Id == id, ct);
            if (entity == null) return;
            _db.ProcessSheets.Remove(entity);
            await _db.SaveChangesAsync(ct);
        }

        public async Task<int> DeleteManyAsync(IReadOnlyList<long> ids, CancellationToken ct = default)
        {
            var idList = ids.Where(x => x > 0).Distinct().ToList();
            if (idList.Count == 0) return 0;
            var entities = await _db.ProcessSheets.Where(s => idList.Contains(s.Id)).ToListAsync(ct);
            if (entities.Count == 0) return 0;
            _db.ProcessSheets.RemoveRange(entities);
            await _db.SaveChangesAsync(ct);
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

            await using var tx = await _db.Database.BeginTransactionAsync(writeCt);
            await _db.ProcessSheetCells.Where(c => c.Row!.SheetId == id).ExecuteDeleteAsync(writeCt);
            await _db.ProcessSheetRowConditions.Where(c => c.Row!.SheetId == id).ExecuteDeleteAsync(writeCt);
            await _db.ProcessSheetRows.Where(r => r.SheetId == id).ExecuteDeleteAsync(writeCt);
            sheet.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(writeCt);
            await tx.CommitAsync(writeCt);
            return deleted;
        }

        public async Task<ProcessSheetDetailDto> SaveGridAsync(long id, ProcessSheetGridRequest req, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            var writeCt = CancellationToken.None;
            _db.Database.SetCommandTimeout(TimeSpan.FromMinutes(5));

            var sheet = await _db.ProcessSheets.FirstOrDefaultAsync(s => s.Id == id, writeCt)
                ?? throw new InvalidOperationException("工艺参数表不存在");

            await using var tx = await _db.Database.BeginTransactionAsync(writeCt);
            await _db.ProcessSheetCells.Where(c => c.Row!.SheetId == id).ExecuteDeleteAsync(writeCt);
            await _db.ProcessSheetRowConditions.Where(c => c.Row!.SheetId == id).ExecuteDeleteAsync(writeCt);
            await _db.ProcessSheetRows.Where(r => r.SheetId == id).ExecuteDeleteAsync(writeCt);
            await _db.ProcessSheetColumns.Where(c => c.SheetId == id).ExecuteDeleteAsync(writeCt);
            await _db.ProcessSheetConditionColumns.Where(c => c.SheetId == id).ExecuteDeleteAsync(writeCt);
            _db.ChangeTracker.Clear();
            sheet = await _db.ProcessSheets.FirstAsync(s => s.Id == id, writeCt);

            var columns = (req.Columns ?? new List<ProcessSheetColumnDto>())
                .OrderBy(c => c.SortOrder)
                .ToList();
            var colKeyToEntity = new Dictionary<string, ProcessSheetColumn>(StringComparer.OrdinalIgnoreCase);
            var columnEntities = new List<ProcessSheetColumn>();

            for (var i = 0; i < columns.Count; i++)
            {
                var c = columns[i];
                if (string.IsNullOrWhiteSpace(c.ParamName))
                    throw new InvalidOperationException($"第 {i + 1} 列缺少参数名称");
                var kind = ProcessColumnKinds.Normalize(c.ColumnKind);
                // 写入列允许暂不配信号/地址，先建表结构，下发前再补地址

                var entity = new ProcessSheetColumn
                {
                    SheetId = sheet.Id,
                    ParamName = c.ParamName.Trim(),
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
                    SortOrder = c.SortOrder != 0 ? c.SortOrder : i,
                    ColumnKind = kind,
                    ValueSource = NormalizeValueSource(c.ValueSource),
                    LookupTableId = c.LookupTableId,
                    LookupColumnKey = string.IsNullOrWhiteSpace(c.LookupColumnKey) ? null : c.LookupColumnKey.Trim(),
                    Enable = c.Enable,
                    CreatedAt = DateTime.UtcNow
                };
                _db.ProcessSheetColumns.Add(entity);
                columnEntities.Add(entity);
                var key = !string.IsNullOrWhiteSpace(c.ClientKey)
                    ? c.ClientKey!
                    : (c.Id?.ToString() ?? $"col-{i}");
                colKeyToEntity[key] = entity;
            }

            var condColKeyToEntity = PersistConditionColumnsReplace(sheet.Id, req.ConditionColumns);
            await _db.SaveChangesAsync(writeCt);

            foreach (var kv in condColKeyToEntity.ToList())
                condColKeyToEntity[kv.Value.Id.ToString()] = kv.Value;
            var orderedCondCols = condColKeyToEntity.Values
                .Distinct()
                .OrderBy(c => c.SortOrder).ThenBy(c => c.Id)
                .ToList();

            var rowsReq = (req.Rows ?? new List<ProcessSheetRowDto>())
                .OrderBy(r => r.SortOrder)
                .ToList();
            var rowEntities = new List<ProcessSheetRow>();
            const int batchSize = 80;

            for (var ri = 0; ri < rowsReq.Count; ri++)
            {
                var r = rowsReq[ri];
                var rowEntity = new ProcessSheetRow
                {
                    SheetId = sheet.Id,
                    Enable = r.Enable,
                    SortOrder = r.SortOrder != 0 ? r.SortOrder : ri,
                    Remark = string.IsNullOrWhiteSpace(r.Remark) ? null : r.Remark.Trim(),
                    CreatedAt = DateTime.UtcNow
                };

                foreach (var cond in ResolveRowConditions(r, condColKeyToEntity, orderedCondCols))
                    rowEntity.Conditions.Add(cond);

                foreach (var kv in r.Cells ?? new Dictionary<string, string>())
                {
                    if (!colKeyToEntity.TryGetValue(kv.Key, out var col))
                        col = colKeyToEntity.Values.FirstOrDefault(x => x.Id.ToString() == kv.Key);
                    if (col == null) continue;
                    var text = kv.Value?.Trim() ?? string.Empty;
                    if (text.Length == 0) continue;
                    rowEntity.Cells.Add(new ProcessSheetCell
                    {
                        Column = col,
                        ValueText = text
                    });
                }

                _db.ProcessSheetRows.Add(rowEntity);
                rowEntities.Add(rowEntity);

                if ((ri + 1) % batchSize == 0)
                    await _db.SaveChangesAsync(writeCt);
            }

            sheet.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(writeCt);
            await tx.CommitAsync(writeCt);

            sheet.Columns = columnEntities;
            sheet.ConditionColumns = orderedCondCols;
            sheet.Rows = rowEntities;
            return ToDetail(sheet);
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
                    colKeyToEntity[key] = exist;
                    colKeyToEntity[exist.Id.ToString()] = exist;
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
                var attrKey = (c.AttributeKey ?? string.Empty).Trim();
                if (string.IsNullOrEmpty(attrKey) && sourceType == "Signal" && c.SignalConfigId is > 0)
                    attrKey = $"signal:{c.SignalConfigId}";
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

                foreach (var kv in r.Cells ?? new Dictionary<string, string>())
                {
                    if (!colKeyToEntity.TryGetValue(kv.Key, out var col))
                        col = colKeyToEntity.Values.FirstOrDefault(x => x.Id.ToString() == kv.Key);
                    if (col == null) continue;
                    var text = kv.Value?.Trim() ?? string.Empty;
                    if (text.Length == 0) continue;
                    rowEntity.Cells.Add(new ProcessSheetCell { Column = col, ValueText = text });
                }

                _db.ProcessSheetRows.Add(rowEntity);
                if ((ri + 1) % batchSize == 0)
                    await _db.SaveChangesAsync(writeCt);
            }

            sheet.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(writeCt);
            sheet.Columns = existingCols;
            sheet.ConditionColumns = orderedCondCols;
            sheet.Rows = new List<ProcessSheetRow>();
            return ToDetail(sheet);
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
                var key = (cond.AttributeKey ?? string.Empty).Trim();
                if (sourceType == "Signal" && string.IsNullOrEmpty(key) && cond.SignalConfigId is > 0)
                    key = $"signal:{cond.SignalConfigId}";
                if (string.IsNullOrEmpty(key) && sourceType != "Signal")
                    continue;
                if (sourceType == "Signal" && cond.SignalConfigId is not > 0 && string.IsNullOrEmpty(key))
                    continue;
                list.Add(new ProcessSheetRowCondition
                {
                    ConditionColumnId = cond.ConditionColumnId is > 0 ? cond.ConditionColumnId : null,
                    SourceType = sourceType,
                    AttributeKey = string.IsNullOrEmpty(key) ? $"signal:{cond.SignalConfigId}" : key,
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
                entity.SortOrder = c.SortOrder != 0 ? c.SortOrder : order;
                entity.ColumnKind = kind;
                entity.ValueSource = NormalizeValueSource(c.ValueSource);
                entity.LookupTableId = c.LookupTableId;
                entity.LookupColumnKey = string.IsNullOrWhiteSpace(c.LookupColumnKey) ? null : c.LookupColumnKey.Trim();
                entity.Enable = c.Enable;
                byName[entity.ParamName] = entity;
                order++;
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
                    var attrKey = (c.AttributeKey ?? string.Empty).Trim();
                    if (string.IsNullOrEmpty(attrKey) && sourceType == "Signal" && c.SignalConfigId is > 0)
                        attrKey = $"signal:{c.SignalConfigId}";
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
                    _db.ProcessSheetConditionColumns.RemoveRange(orphans);
            }

            sheet.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(writeCt);
            return (await GetAsync(id, includeRows: false, writeCt))!;
        }

        public async Task<ProcessSheetMatchResult> MatchAsync(ProcessSheetMatchRequest req, CancellationToken ct = default)
        {
            var deviceName = req.DeviceName?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(deviceName))
                return new ProcessSheetMatchResult { Matched = false, Message = "设备名不能为空" };

            var attrs = NormalizeAttributes(req.Attributes);

            // 预读本设备工艺表中出现的信号条件值
            var signalIds = await _db.ProcessSheets.AsNoTracking()
                .Where(s => s.DeviceName == deviceName && s.Enable)
                .SelectMany(s => s.Rows.Where(r => r.Enable).SelectMany(r => r.Conditions))
                .Where(c => c.SourceType == "Signal" && c.SignalConfigId != null)
                .Select(c => c.SignalConfigId!.Value)
                .Distinct()
                .ToListAsync(ct);
            var switchIds = await _db.ProcessSheets.AsNoTracking()
                .Where(s => s.DeviceName == deviceName && s.Enable)
                .SelectMany(s => s.Rows.Where(r => r.Enable).SelectMany(r => r.Conditions))
                .Where(c => c.SourceSwitchSignalId != null)
                .Select(c => c.SourceSwitchSignalId!.Value)
                .Distinct()
                .ToListAsync(ct);
            foreach (var sid in switchIds)
            {
                if (!signalIds.Contains(sid)) signalIds.Add(sid);
            }
            var signalValues = new Dictionary<long, string>();
            foreach (var sid in signalIds)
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

            var sheetsQuery = _db.ProcessSheets.AsNoTracking()
                .Include(s => s.Columns)
                .Include(s => s.ConditionColumns)
                .Include(s => s.Rows).ThenInclude(r => r.Conditions)
                .Include(s => s.Rows).ThenInclude(r => r.Cells)
                .Where(s => s.DeviceName == deviceName && s.Enable);
            if (req.SheetId is > 0)
                sheetsQuery = sheetsQuery.Where(s => s.Id == req.SheetId.Value);

            var sheets = await sheetsQuery
                .OrderByDescending(s => s.Priority)
                .ThenBy(s => s.Name)
                .ToListAsync(ct);

            if (sheets.Count == 0)
            {
                return new ProcessSheetMatchResult
                {
                    Matched = false,
                    Message = req.SheetId is > 0
                        ? $"指定工艺表 #{req.SheetId} 不存在、未启用或不属于设备 {deviceName}"
                        : $"设备 {deviceName} 没有启用的工艺参数表"
                };
            }

            ProcessSheet? hitSheet = null;
            ProcessSheetRow? hitRow = null;
            var totalHits = 0;

            foreach (var sheet in sheets)
            {
                var condColMap = (sheet.ConditionColumns ?? Enumerable.Empty<ProcessSheetConditionColumn>())
                    .ToDictionary(c => c.Id);
                var rows = sheet.Rows
                    .Where(r => r.Enable)
                    .OrderBy(r => r.SortOrder)
                    .ThenBy(r => r.Id)
                    .ToList();

                foreach (var row in rows)
                {
                    if (!RowMatches(row, attrs, signalValues, condColMap)) continue;
                    totalHits++;
                    if (hitSheet == null)
                    {
                        hitSheet = sheet;
                        hitRow = row;
                    }
                }

                // 按优先级：已命中最高优先级表后不再看更低优先级表（仍统计本表内多行）
                if (hitSheet != null)
                    break;
            }

            if (hitSheet == null || hitRow == null)
                return new ProcessSheetMatchResult { Matched = false, Message = "没有匹配到工艺行（需全部条件全等）" };

            if (totalHits > 1)
            {
                _logger.LogWarning(
                    "工艺参数表多行命中 Device={Device} Hits={Hits}，已取 Sheet={SheetId} Row={RowId}",
                    deviceName, totalHits, hitSheet.Id, hitRow.Id);
            }

            var columns = hitSheet.Columns.OrderBy(c => c.SortOrder).ThenBy(c => c.Id).ToList();
            var cellMap = hitRow.Cells.ToDictionary(c => c.ColumnId, c => c.ValueText);
            var items = new List<ProcessSheetWriteItemDto>();
            var displayItems = new List<ProcessSheetDisplayItemDto>();
            foreach (var c in columns)
            {
                if (!c.Enable) continue; // 备用/停用列：不下发、也不进仅显示结果
                var cellValue = cellMap.TryGetValue(c.Id, out var v) ? v : string.Empty;
                var value = cellValue;
                // Lookup 列优先取 MatchAttributes[LookupColumnKey]，缺键时回退单元格
                if (string.Equals(NormalizeValueSource(c.ValueSource), "Lookup", StringComparison.Ordinal)
                    && !string.IsNullOrWhiteSpace(c.LookupColumnKey)
                    && attrs.TryGetValue(c.LookupColumnKey.Trim(), out var attrVal)
                    && attrVal != null)
                {
                    value = attrVal;
                }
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
                Message = totalHits > 1 ? $"匹配成功（本表有 {totalHits} 行命中，已取排序最前一行）" : "匹配成功",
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
        {
            var conditions = row.Conditions?.ToList() ?? new List<ProcessSheetRowCondition>();
            if (conditions.Count == 0)
                return false; // 无条件行不作为兜底（避免误下发）；需要兜底时显式配条件

            // 跳过绑定到已停用条件列的条件；若跳过后天可评条件为空，等同无条件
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
                return false;

            foreach (var c in active)
            {
                var source = NormalizeSourceType(c.SourceType);
                // 信号列可暂不绑信号：跳过该维度（与停用列类似，便于先建列后补）
                if (source == "Signal" && c.SignalConfigId is not > 0)
                    continue;

                string actual;
                if (source == "Signal")
                {
                    if (!signalValues.TryGetValue(c.SignalConfigId!.Value, out actual!))
                        return false;
                    actual ??= string.Empty;
                }
                else
                {
                    // LookupOutput / Custom / 产品/工单：均从 MatchAttributes 按键取值
                    if (!ConditionSourceSwitch.TryResolveKey(
                            c.AttributeKey, c.SourceSwitchSignalId, c.SourceKeyMap, signalValues, out var key))
                        return false;
                    attrs.TryGetValue(key, out actual!);
                    actual ??= string.Empty;
                }

                var cmp = source == "WorkOrderAttribute"
                    ? StringComparison.Ordinal
                    : StringComparison.OrdinalIgnoreCase;
                if (!string.Equals(actual, c.AttributeValue ?? string.Empty, cmp))
                    return false;
            }
            // 若全部条件都因「信号未绑定」被跳过，视为无有效条件
            return active.Any(c =>
                NormalizeSourceType(c.SourceType) != "Signal" || c.SignalConfigId is > 0);
        }

        private static string NormalizeSourceType(string? t) => (t ?? "ProductAttribute").Trim() switch
        {
            "Signal" => "Signal",
            "Custom" => "Custom",
            "WorkOrderAttribute" => "WorkOrderAttribute",
            "LookupOutput" => "LookupOutput",
            _ => "ProductAttribute"
        };

        private static string NormalizeValueSource(string? t)
            => string.Equals((t ?? string.Empty).Trim(), "Lookup", StringComparison.OrdinalIgnoreCase)
                ? "Lookup"
                : "Sheet";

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
                var attrKey = (c.AttributeKey ?? string.Empty).Trim();
                if (string.IsNullOrEmpty(attrKey) && sourceType == "Signal" && c.SignalConfigId is > 0)
                    attrKey = $"signal:{c.SignalConfigId}";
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

                var rc = new ProcessSheetRowCondition
                {
                    SourceType = NormalizeSourceType(col.SourceType),
                    AttributeKey = col.AttributeKey,
                    SignalConfigId = NormalizeSourceType(col.SourceType) == "Signal"
                        ? col.SignalConfigId : null,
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
                var key = (dto.AttributeKey ?? string.Empty).Trim();
                if (sourceType == "Signal" && string.IsNullOrEmpty(key) && dto.SignalConfigId is > 0)
                    key = $"signal:{dto.SignalConfigId}";
                if (string.IsNullOrEmpty(key) && sourceType != "Signal")
                    continue;
                if (sourceType == "Signal" && dto.SignalConfigId is not > 0 && string.IsNullOrEmpty(key))
                    continue;

                var rc = new ProcessSheetRowCondition
                {
                    ConditionColumnId = dto.ConditionColumnId is > 0 ? dto.ConditionColumnId : null,
                    SourceType = sourceType,
                    AttributeKey = string.IsNullOrEmpty(key) ? $"signal:{dto.SignalConfigId}" : key,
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
