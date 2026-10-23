using System.Globalization;
using System.Text.Json;
using FanucDataCollector.Controllers.Models;
using FanucDataCollector.Data;
using FanucDataCollector.Data.Entities;
using FanucDataCollector.Options.Fanuc;
using FanucDataCollector.Options.Siemens;
using FanucDataCollector.Services.Fanuc;
using FanucDataCollector.Services.Siemens;
using FanucDataCollector.Services.Sheets;
using FanucDataCollector.Services.WorkOrder;
using FanucDataCollector.Services.Write;
using Microsoft.EntityFrameworkCore;

namespace FanucDataCollector.Services.SegmentProcessNs
{
    public class SegmentProcessService : ISegmentProcessService
    {
        private static readonly JsonSerializerOptions JsonOpts = new()
        {
            PropertyNameCaseInsensitive = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        };

        private readonly DeviceCollectionDbContext _db;
        private readonly IRobotWriteService _writeService;
        private readonly FanucRobotManager _fanucManager;
        private readonly SiemensPlcManager _siemensManager;
        private readonly IWorkOrderManagementService _workOrders;
        private readonly ILogger<SegmentProcessService> _logger;

        public SegmentProcessService(
            DeviceCollectionDbContext db,
            IRobotWriteService writeService,
            FanucRobotManager fanucManager,
            SiemensPlcManager siemensManager,
            IWorkOrderManagementService workOrders,
            ILogger<SegmentProcessService> logger)
        {
            _db = db;
            _writeService = writeService;
            _fanucManager = fanucManager;
            _siemensManager = siemensManager;
            _workOrders = workOrders;
            _logger = logger;
        }

        public async Task<List<SegmentProcessLibrarySummaryDto>> ListByDeviceAsync(string deviceName, CancellationToken ct = default)
        {
            var name = deviceName?.Trim() ?? "";
            var list = await _db.SegmentProcessLibraries.AsNoTracking()
                .Where(x => x.DeviceName == name)
                .OrderByDescending(x => x.Priority).ThenBy(x => x.Name)
                .Select(x => new SegmentProcessLibrarySummaryDto
                {
                    Id = x.Id,
                    DeviceName = x.DeviceName,
                    Name = x.Name,
                    Enable = x.Enable,
                    Priority = x.Priority,
                    Description = x.Description,
                    MaxSegments = x.MaxSegments,
                    ColumnCount = 0,
                    RowCount = 0,
                    UpdatedAt = x.UpdatedAt
                }).ToListAsync(ct);

            if (list.Count == 0)
                return list;

            var ids = list.Select(x => x.Id).ToList();
            var colCounts = await _db.SegmentProcessColumns.AsNoTracking()
                .Where(c => ids.Contains(c.LibraryId))
                .GroupBy(c => c.LibraryId)
                .Select(g => new { Id = g.Key, Cnt = g.Count() })
                .ToDictionaryAsync(x => x.Id, x => x.Cnt, ct);
            var rowCounts = await _db.SegmentProcessRows.AsNoTracking()
                .Where(r => ids.Contains(r.LibraryId))
                .GroupBy(r => r.LibraryId)
                .Select(g => new { Id = g.Key, Cnt = g.Count() })
                .ToDictionaryAsync(x => x.Id, x => x.Cnt, ct);

            foreach (var s in list)
            {
                if (colCounts.TryGetValue(s.Id, out var cc)) s.ColumnCount = cc;
                if (rowCounts.TryGetValue(s.Id, out var rc)) s.RowCount = rc;
            }

            return list;
        }

        public Task<SegmentProcessLibraryDetailDto?> GetAsync(long id, CancellationToken ct = default)
            => GetAsync(id, includeRows: true, ct);

        public async Task<SegmentProcessLibraryDetailDto?> GetAsync(long id, bool includeRows, CancellationToken ct = default)
        {
            var lib = await LoadLibraryAsync(id, true, includeRows, ct);
            return lib == null ? null : ToDetail(lib);
        }

        public async Task<SegmentProcessLibraryDetailDto> CreateAsync(SegmentProcessLibraryCreateRequest req, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(req.DeviceName)) throw new InvalidOperationException("请选择设备");
            if (string.IsNullOrWhiteSpace(req.Name)) throw new InvalidOperationException("请填写库名称");
            var deviceName = req.DeviceName.Trim();
            if (!await _db.DeviceConfigs.AsNoTracking().AnyAsync(d => d.DeviceName == deviceName, ct))
                throw new InvalidOperationException($"设备 {deviceName} 不存在");

            var entity = new SegmentProcessLibrary
            {
                DeviceName = deviceName,
                Name = req.Name.Trim(),
                Enable = req.Enable,
                Priority = req.Priority,
                Description = TrimOrNull(req.Description),
                MaxSegments = Math.Max(1, req.MaxSegments),
                SegmentCountMode = NormalizeCountMode(req.SegmentCountMode),
                SegmentCountSignalConfigId = req.SegmentCountSignalConfigId,
                GapSignalsJson = SerializeGapIds(req.GapSignalConfigIds),
                SessionTtlSeconds = Math.Max(30, req.SessionTtlSeconds),
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            };
            _db.SegmentProcessLibraries.Add(entity);
            await _db.SaveChangesAsync(ct);
            return ToDetail(entity);
        }

        public async Task<SegmentProcessLibraryDetailDto> CloneAsync(
            long id, SegmentProcessLibraryCloneRequest? req = null, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            var writeCt = CancellationToken.None;
            _db.Database.SetCommandTimeout(TimeSpan.FromMinutes(5));

            var includeRows = req?.IncludeRows ?? true;
            var source = await LoadLibraryAsync(id, asNoTracking: true, includeRows, writeCt)
                ?? throw new InvalidOperationException("分段工艺库不存在");

            var targetDevice = string.IsNullOrWhiteSpace(req?.DeviceName)
                ? source.DeviceName
                : req!.DeviceName!.Trim();
            if (!await _db.DeviceConfigs.AsNoTracking().AnyAsync(d => d.DeviceName == targetDevice, writeCt))
                throw new InvalidOperationException($"设备 {targetDevice} 不存在");

            var sameDevice = string.Equals(targetDevice, source.DeviceName, StringComparison.Ordinal);
            var preferredName = string.IsNullOrWhiteSpace(req?.Name)
                ? $"{source.Name} 副本"
                : req!.Name!.Trim();
            var newName = await AllocateSegmentLibraryCloneNameAsync(targetDevice, preferredName, writeCt);

            await using var tx = await _db.Database.BeginTransactionAsync(writeCt);

            var clone = new SegmentProcessLibrary
            {
                DeviceName = targetDevice,
                Name = newName,
                Enable = source.Enable,
                Priority = source.Priority,
                Description = source.Description,
                MaxSegments = source.MaxSegments,
                SegmentCountMode = source.SegmentCountMode,
                SegmentCountSignalConfigId = sameDevice ? source.SegmentCountSignalConfigId : null,
                GapSignalsJson = sameDevice ? source.GapSignalsJson : null,
                SessionTtlSeconds = source.SessionTtlSeconds,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            };
            _db.SegmentProcessLibraries.Add(clone);
            await _db.SaveChangesAsync(writeCt);

            var colMap = new Dictionary<long, long>();
            var pendingCols = new List<(long OldId, SegmentProcessColumn Entity)>();
            foreach (var c in (source.Columns ?? Enumerable.Empty<SegmentProcessColumn>())
                         .OrderBy(x => x.SortOrder).ThenBy(x => x.Id))
            {
                var nc = new SegmentProcessColumn
                {
                    LibraryId = clone.Id,
                    ParamName = c.ParamName,
                    AddressType = c.AddressType,
                    AddressOffset = c.AddressOffset,
                    DbNumber = c.DbNumber,
                    StartByteOffset = c.StartByteOffset,
                    Bit = c.Bit,
                    DataType = c.DataType,
                    SortOrder = c.SortOrder,
                    ColumnKind = c.ColumnKind,
                    Enable = c.Enable,
                    CreatedAt = DateTime.UtcNow
                };
                _db.SegmentProcessColumns.Add(nc);
                pendingCols.Add((c.Id, nc));
            }
            if (pendingCols.Count > 0)
            {
                await _db.SaveChangesAsync(writeCt);
                foreach (var (oldId, entity) in pendingCols)
                    colMap[oldId] = entity.Id;
            }

            foreach (var g in (source.WriteGroups ?? Enumerable.Empty<SegmentProcessWriteGroup>())
                         .OrderBy(x => x.SegmentIndex).ThenBy(x => x.Id))
            {
                _db.SegmentProcessWriteGroups.Add(new SegmentProcessWriteGroup
                {
                    LibraryId = clone.Id,
                    SegmentIndex = g.SegmentIndex,
                    AddressType = g.AddressType,
                    BaseAddress = g.BaseAddress,
                    DbNumber = g.DbNumber,
                    StartByte = g.StartByte,
                    Bit = g.Bit,
                    DataType = g.DataType,
                    AddressRaw = g.AddressRaw,
                    SignalConfigId = sameDevice ? g.SignalConfigId : null
                });
            }
            await _db.SaveChangesAsync(writeCt);

            if (includeRows && source.Rows != null && source.Rows.Count > 0)
            {
                const int batchSize = 80;
                var rows = source.Rows.OrderBy(r => r.SortOrder).ThenBy(r => r.Id).ToList();
                for (var i = 0; i < rows.Count; i++)
                {
                    var r = rows[i];
                    var nr = new SegmentProcessRow
                    {
                        LibraryId = clone.Id,
                        Enable = r.Enable,
                        SortOrder = r.SortOrder,
                        Priority = r.Priority,
                        Remark = r.Remark,
                        CreatedAt = DateTime.UtcNow
                    };
                    _db.SegmentProcessRows.Add(nr);
                    await _db.SaveChangesAsync(writeCt);

                    foreach (var cond in (r.Conditions ?? Enumerable.Empty<SegmentProcessRowCondition>())
                                 .OrderBy(c => c.DisplayOrder).ThenBy(c => c.Id))
                    {
                        _db.SegmentProcessRowConditions.Add(new SegmentProcessRowCondition
                        {
                            RowId = nr.Id,
                            SourceType = cond.SourceType,
                            SourceKey = cond.SourceKey,
                            SignalConfigId = sameDevice ? cond.SignalConfigId : null,
                            SourceSwitchSignalId = sameDevice ? cond.SourceSwitchSignalId : null,
                            SourceKeyMap = sameDevice ? cond.SourceKeyMap : null,
                            Operator = cond.Operator,
                            ValueText = cond.ValueText,
                            MinValue = cond.MinValue,
                            MaxValue = cond.MaxValue,
                            DisplayOrder = cond.DisplayOrder
                        });
                    }

                    foreach (var cell in r.Cells ?? Enumerable.Empty<SegmentProcessCell>())
                    {
                        if (!colMap.TryGetValue(cell.ColumnId, out var newColId)) continue;
                        _db.SegmentProcessCells.Add(new SegmentProcessCell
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
                "已复制分段工艺库 SourceId={SourceId} → CloneId={CloneId} Device={Device} Name={Name} IncludeRows={IncludeRows}",
                id, clone.Id, targetDevice, newName, includeRows);
            return (await GetAsync(clone.Id, includeRows: false, writeCt))!;
        }

        public async Task<SegmentProcessLibraryDetailDto> UpdateMetaAsync(long id, SegmentProcessLibraryMetaRequest req, CancellationToken ct = default)
        {
            var entity = await _db.SegmentProcessLibraries.FirstOrDefaultAsync(x => x.Id == id, ct)
                ?? throw new InvalidOperationException("分段工艺库不存在");
            if (string.IsNullOrWhiteSpace(req.Name)) throw new InvalidOperationException("请填写库名称");

            entity.Name = req.Name.Trim();
            entity.Enable = req.Enable;
            entity.Priority = req.Priority;
            entity.Description = TrimOrNull(req.Description);
            entity.MaxSegments = Math.Max(1, req.MaxSegments);
            entity.SegmentCountMode = NormalizeCountMode(req.SegmentCountMode);
            entity.SegmentCountSignalConfigId = req.SegmentCountSignalConfigId;
            entity.GapSignalsJson = SerializeGapIds(req.GapSignalConfigIds);
            entity.SessionTtlSeconds = Math.Max(30, req.SessionTtlSeconds);
            entity.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            return ToDetail((await LoadLibraryAsync(id, true, ct))!);
        }

        public async Task DeleteAsync(long id, CancellationToken ct = default)
        {
            var entity = await _db.SegmentProcessLibraries.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (entity == null) return;
            _db.SegmentProcessLibraries.Remove(entity);
            await _db.SaveChangesAsync(ct);
        }

        public async Task<int> DeleteManyAsync(IReadOnlyList<long> ids, CancellationToken ct = default)
        {
            var idList = ids.Where(x => x > 0).Distinct().ToList();
            if (idList.Count == 0) return 0;
            var entities = await _db.SegmentProcessLibraries.Where(x => idList.Contains(x.Id)).ToListAsync(ct);
            if (entities.Count == 0) return 0;
            _db.SegmentProcessLibraries.RemoveRange(entities);
            await _db.SaveChangesAsync(ct);
            return entities.Count;
        }

        public async Task<int> ClearAllRowsAsync(long id, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            var writeCt = CancellationToken.None;
            _db.Database.SetCommandTimeout(TimeSpan.FromMinutes(5));

            var lib = await _db.SegmentProcessLibraries.FirstOrDefaultAsync(x => x.Id == id, writeCt)
                ?? throw new InvalidOperationException("分段工艺库不存在");

            var deleted = await _db.SegmentProcessRows.CountAsync(r => r.LibraryId == id, writeCt);
            if (deleted == 0) return 0;

            await using var tx = await _db.Database.BeginTransactionAsync(writeCt);
            await _db.SegmentProcessCells.Where(c => c.Row!.LibraryId == id).ExecuteDeleteAsync(writeCt);
            await _db.SegmentProcessRowConditions.Where(c => c.Row!.LibraryId == id).ExecuteDeleteAsync(writeCt);
            await _db.SegmentProcessRows.Where(r => r.LibraryId == id).ExecuteDeleteAsync(writeCt);
            lib.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(writeCt);
            await tx.CommitAsync(writeCt);
            return deleted;
        }

        public async Task<SegmentProcessLibraryDetailDto> SaveGridAsync(long id, SegmentProcessLibraryGridRequest req, CancellationToken ct = default)
        {
            // 大批量导入（焊接数据）可能超过前端默认超时；写入阶段勿跟随 RequestAborted，避免半成品落库
            ct.ThrowIfCancellationRequested();
            var writeCt = CancellationToken.None;
            _db.Database.SetCommandTimeout(TimeSpan.FromMinutes(5));

            var lib = await _db.SegmentProcessLibraries.FirstOrDefaultAsync(x => x.Id == id, writeCt)
                ?? throw new InvalidOperationException("分段工艺库不存在");

            var deviceType = await ResolveDeviceTypeAsync(lib.DeviceName, writeCt);
            var defaultAddressType = DefaultAddressType(deviceType);
            var defaultDataType = DefaultDataType(deviceType);

            // 服务端批量删除，避免把整库 Include 进内存再 RemoveRange
            await using var tx = await _db.Database.BeginTransactionAsync(writeCt);
            await _db.SegmentProcessCells.Where(c => c.Row!.LibraryId == id).ExecuteDeleteAsync(writeCt);
            await _db.SegmentProcessRowConditions.Where(c => c.Row!.LibraryId == id).ExecuteDeleteAsync(writeCt);
            await _db.SegmentProcessRows.Where(r => r.LibraryId == id).ExecuteDeleteAsync(writeCt);
            await _db.SegmentProcessColumns.Where(c => c.LibraryId == id).ExecuteDeleteAsync(writeCt);
            await _db.SegmentProcessWriteGroups.Where(g => g.LibraryId == id).ExecuteDeleteAsync(writeCt);
            _db.ChangeTracker.Clear();
            lib = await _db.SegmentProcessLibraries.FirstAsync(x => x.Id == id, writeCt);

            var colMap = new Dictionary<string, SegmentProcessColumn>(StringComparer.OrdinalIgnoreCase);
            var columns = new List<SegmentProcessColumn>();
            var colOrder = 0;
            foreach (var c in req.Columns ?? new())
            {
                if (string.IsNullOrWhiteSpace(c.ParamName)) continue;
                var key = string.IsNullOrWhiteSpace(c.ClientKey) ? $"c{colOrder}" : c.ClientKey!;
                var entity = new SegmentProcessColumn
                {
                    LibraryId = lib.Id,
                    ParamName = c.ParamName.Trim(),
                    AddressType = ProcessColumnKinds.IsDisplay(c.ColumnKind)
                        ? (string.IsNullOrWhiteSpace(c.AddressType) ? "VIEW" : c.AddressType.Trim())
                        : (string.IsNullOrWhiteSpace(c.AddressType) ? defaultAddressType : c.AddressType.Trim()),
                    AddressOffset = c.AddressOffset,
                    DbNumber = c.DbNumber,
                    StartByteOffset = c.StartByteOffset ?? (IsSiemens(deviceType) ? c.AddressOffset : null),
                    Bit = c.Bit,
                    DataType = TrimOrNull(c.DataType) ?? defaultDataType,
                    SortOrder = c.SortOrder != 0 ? c.SortOrder : colOrder,
                    ColumnKind = ProcessColumnKinds.Normalize(c.ColumnKind),
                    Enable = c.Enable,
                    CreatedAt = DateTime.UtcNow
                };
                _db.SegmentProcessColumns.Add(entity);
                colMap[key] = entity;
                columns.Add(entity);
                colOrder++;
            }
            await _db.SaveChangesAsync(writeCt);

            var writeGroups = new List<SegmentProcessWriteGroup>();
            foreach (var g in (req.WriteGroups ?? new()).OrderBy(x => x.SegmentIndex))
            {
                if (g.SegmentIndex < 1) continue;
                var addressType = string.IsNullOrWhiteSpace(g.AddressType) ? defaultAddressType : g.AddressType.Trim();
                var startByte = g.StartByte ?? (IsSiemens(deviceType) ? g.BaseAddress : (int?)null);
                var baseAddress = IsSiemens(deviceType) ? (startByte ?? g.BaseAddress) : g.BaseAddress;
                var wg = new SegmentProcessWriteGroup
                {
                    LibraryId = lib.Id,
                    SegmentIndex = g.SegmentIndex,
                    AddressType = addressType,
                    BaseAddress = baseAddress,
                    DbNumber = string.Equals(addressType, "DB", StringComparison.OrdinalIgnoreCase)
                        ? (g.DbNumber ?? 1)
                        : g.DbNumber,
                    StartByte = startByte,
                    Bit = g.Bit,
                    DataType = TrimOrNull(g.DataType) ?? defaultDataType,
                    AddressRaw = TrimOrNull(g.AddressRaw),
                    SignalConfigId = g.SignalConfigId
                };
                _db.SegmentProcessWriteGroups.Add(wg);
                writeGroups.Add(wg);
            }

            var rows = new List<SegmentProcessRow>();
            var rowOrder = 0;
            const int batchSize = 80;
            foreach (var r in req.Rows ?? new())
            {
                var row = new SegmentProcessRow
                {
                    LibraryId = lib.Id,
                    Enable = r.Enable,
                    SortOrder = r.SortOrder != 0 ? r.SortOrder : rowOrder,
                    Priority = r.Priority,
                    Remark = TrimOrNull(r.Remark),
                    CreatedAt = DateTime.UtcNow
                };
                var condOrder = 0;
                foreach (var cond in r.Conditions ?? new())
                {
                    row.Conditions.Add(new SegmentProcessRowCondition
                    {
                        SourceType = NormalizeSourceType(cond.SourceType),
                        SourceKey = cond.SourceKey?.Trim() ?? "",
                        SignalConfigId = cond.SignalConfigId,
                        SourceSwitchSignalId = ConditionSourceSwitch.NormalizeSignalId(cond.SourceType, cond.SourceSwitchSignalId),
                        SourceKeyMap = ConditionSourceSwitch.Serialize(cond.SourceType, cond.SourceSwitchSignalId, cond.SourceKeyRules),
                        Operator = NormalizeOperator(cond.Operator),
                        ValueText = TrimOrNull(cond.ValueText),
                        MinValue = cond.MinValue,
                        MaxValue = cond.MaxValue,
                        DisplayOrder = cond.DisplayOrder != 0 ? cond.DisplayOrder : condOrder++
                    });
                }
                foreach (var kv in r.Cells ?? new())
                {
                    if (!colMap.TryGetValue(kv.Key, out var col)) continue;
                    // 空单元格跳过，减小写入量
                    var text = kv.Value?.Trim() ?? "";
                    if (text.Length == 0) continue;
                    row.Cells.Add(new SegmentProcessCell { Column = col, ValueText = text });
                }
                _db.SegmentProcessRows.Add(row);
                rows.Add(row);
                rowOrder++;

                if (rowOrder % batchSize == 0)
                    await _db.SaveChangesAsync(writeCt);
            }

            lib.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(writeCt);
            await tx.CommitAsync(writeCt);

            // 用内存图组装返回，避免再次全量 Include 查询被客户端超时打断
            lib.Columns = columns;
            lib.WriteGroups = writeGroups;
            lib.Rows = rows;
            return ToDetail(lib);
        }

        public async Task<SegmentProcessLibraryDetailDto> AppendGridAsync(long id, SegmentProcessLibraryGridRequest req, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            var writeCt = CancellationToken.None;
            _db.Database.SetCommandTimeout(TimeSpan.FromMinutes(5));

            var lib = await _db.SegmentProcessLibraries.FirstOrDefaultAsync(x => x.Id == id, writeCt)
                ?? throw new InvalidOperationException("分段工艺库不存在");

            var deviceType = await ResolveDeviceTypeAsync(lib.DeviceName, writeCt);
            var defaultAddressType = DefaultAddressType(deviceType);
            var defaultDataType = DefaultDataType(deviceType);

            var existingCols = await _db.SegmentProcessColumns
                .Where(c => c.LibraryId == id)
                .OrderBy(c => c.SortOrder)
                .ToListAsync(writeCt);
            var byName = new Dictionary<string, SegmentProcessColumn>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in existingCols)
                byName[c.ParamName] = c;

            var colMap = new Dictionary<string, SegmentProcessColumn>(StringComparer.OrdinalIgnoreCase);
            var colOrder = existingCols.Count == 0 ? 0 : existingCols.Max(c => c.SortOrder) + 1;
            foreach (var c in req.Columns ?? new())
            {
                if (string.IsNullOrWhiteSpace(c.ParamName)) continue;
                var name = c.ParamName.Trim();
                var key = string.IsNullOrWhiteSpace(c.ClientKey) ? $"c{colOrder}" : c.ClientKey!;
                if (byName.TryGetValue(name, out var exist))
                {
                    if (ProcessColumnKinds.IsDisplay(c.ColumnKind)
                        && !ProcessColumnKinds.IsDisplay(exist.ColumnKind))
                    {
                        exist.ColumnKind = ProcessColumnKinds.Display;
                        if (string.IsNullOrWhiteSpace(exist.AddressType))
                            exist.AddressType = "VIEW";
                    }
                    colMap[key] = exist;
                    colMap[exist.Id.ToString()] = exist;
                    continue;
                }

                var kind = ProcessColumnKinds.Normalize(c.ColumnKind);
                var entity = new SegmentProcessColumn
                {
                    LibraryId = lib.Id,
                    ParamName = name,
                    AddressType = ProcessColumnKinds.IsDisplay(kind)
                        ? (string.IsNullOrWhiteSpace(c.AddressType) ? "VIEW" : c.AddressType.Trim())
                        : (string.IsNullOrWhiteSpace(c.AddressType) ? defaultAddressType : c.AddressType.Trim()),
                    AddressOffset = c.AddressOffset,
                    DbNumber = c.DbNumber,
                    StartByteOffset = c.StartByteOffset ?? (IsSiemens(deviceType) ? c.AddressOffset : null),
                    Bit = c.Bit,
                    DataType = TrimOrNull(c.DataType) ?? defaultDataType,
                    SortOrder = c.SortOrder != 0 ? c.SortOrder : colOrder,
                    ColumnKind = kind,
                    Enable = c.Enable,
                    CreatedAt = DateTime.UtcNow
                };
                _db.SegmentProcessColumns.Add(entity);
                byName[name] = entity;
                colMap[key] = entity;
                existingCols.Add(entity);
                colOrder++;
            }
            await _db.SaveChangesAsync(writeCt);

            // 已有列补上 clientKey / id 映射，便于单元格定位
            foreach (var c in req.Columns ?? new())
            {
                if (string.IsNullOrWhiteSpace(c.ParamName)) continue;
                if (!byName.TryGetValue(c.ParamName.Trim(), out var col)) continue;
                if (!string.IsNullOrWhiteSpace(c.ClientKey)) colMap[c.ClientKey!] = col;
                if (c.Id is > 0) colMap[c.Id.Value.ToString()] = col;
                colMap[col.Id.ToString()] = col;
            }

            var startOrder = await _db.SegmentProcessRows.AsNoTracking()
                .Where(r => r.LibraryId == id)
                .Select(r => (int?)r.SortOrder)
                .MaxAsync(writeCt) ?? -1;
            var rowOrder = startOrder + 1;
            const int batchSize = 80;
            var added = 0;
            foreach (var r in req.Rows ?? new())
            {
                var row = new SegmentProcessRow
                {
                    LibraryId = lib.Id,
                    Enable = r.Enable,
                    SortOrder = r.SortOrder != 0 ? r.SortOrder : rowOrder,
                    Priority = r.Priority,
                    Remark = TrimOrNull(r.Remark),
                    CreatedAt = DateTime.UtcNow
                };
                var condOrder = 0;
                foreach (var cond in r.Conditions ?? new())
                {
                    row.Conditions.Add(new SegmentProcessRowCondition
                    {
                        SourceType = NormalizeSourceType(cond.SourceType),
                        SourceKey = cond.SourceKey?.Trim() ?? "",
                        SignalConfigId = cond.SignalConfigId,
                        SourceSwitchSignalId = ConditionSourceSwitch.NormalizeSignalId(cond.SourceType, cond.SourceSwitchSignalId),
                        SourceKeyMap = ConditionSourceSwitch.Serialize(cond.SourceType, cond.SourceSwitchSignalId, cond.SourceKeyRules),
                        Operator = NormalizeOperator(cond.Operator),
                        ValueText = TrimOrNull(cond.ValueText),
                        MinValue = cond.MinValue,
                        MaxValue = cond.MaxValue,
                        DisplayOrder = cond.DisplayOrder != 0 ? cond.DisplayOrder : condOrder++
                    });
                }
                foreach (var kv in r.Cells ?? new())
                {
                    if (!colMap.TryGetValue(kv.Key, out var col)) continue;
                    var text = kv.Value?.Trim() ?? "";
                    if (text.Length == 0) continue;
                    row.Cells.Add(new SegmentProcessCell { Column = col, ValueText = text });
                }
                _db.SegmentProcessRows.Add(row);
                rowOrder++;
                added++;
                if (added % batchSize == 0)
                    await _db.SaveChangesAsync(writeCt);
            }

            lib.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(writeCt);

            var writeGroups = await _db.SegmentProcessWriteGroups.AsNoTracking()
                .Where(g => g.LibraryId == id)
                .OrderBy(g => g.SegmentIndex)
                .ToListAsync(writeCt);
            lib.Columns = existingCols;
            lib.WriteGroups = writeGroups;
            lib.Rows = new List<SegmentProcessRow>();
            var detail = ToDetail(lib);
            detail.Rows = new List<SegmentProcessRowDto>(); // 不回传海量行
            return detail;
        }

        public async Task UpdateRowAsync(long libraryId, long rowId, SegmentProcessRowDto req, CancellationToken ct = default)
        {
            var row = await _db.SegmentProcessRows
                .FirstOrDefaultAsync(r => r.Id == rowId && r.LibraryId == libraryId, ct)
                ?? throw new InvalidOperationException("分段工艺行不存在或不属于该库");

            row.Enable = req.Enable;
            row.Priority = req.Priority;
            row.Remark = TrimOrNull(req.Remark);

            await _db.SegmentProcessRowConditions.Where(c => c.RowId == rowId).ExecuteDeleteAsync(ct);
            await _db.SegmentProcessCells.Where(c => c.RowId == rowId).ExecuteDeleteAsync(ct);

            var order = 0;
            foreach (var cond in req.Conditions ?? new())
            {
                var sourceType = NormalizeSourceType(cond.SourceType);
                var key = cond.SourceKey?.Trim() ?? "";
                if (sourceType == "Signal" && string.IsNullOrEmpty(key) && cond.SignalConfigId is > 0)
                    key = $"signal:{cond.SignalConfigId}";
                if (sourceType != "SegmentGap" && sourceType != "Signal" && string.IsNullOrEmpty(key))
                    continue;
                _db.SegmentProcessRowConditions.Add(new SegmentProcessRowCondition
                {
                    RowId = rowId,
                    SourceType = sourceType,
                    SourceKey = key,
                    SignalConfigId = cond.SignalConfigId,
                    SourceSwitchSignalId = ConditionSourceSwitch.NormalizeSignalId(sourceType, cond.SourceSwitchSignalId),
                    SourceKeyMap = ConditionSourceSwitch.Serialize(sourceType, cond.SourceSwitchSignalId, cond.SourceKeyRules),
                    Operator = NormalizeOperator(cond.Operator),
                    ValueText = TrimOrNull(cond.ValueText),
                    MinValue = cond.MinValue,
                    MaxValue = cond.MaxValue,
                    DisplayOrder = cond.DisplayOrder != 0 ? cond.DisplayOrder : order
                });
                order++;
            }

            var colIds = await _db.SegmentProcessColumns.AsNoTracking()
                .Where(c => c.LibraryId == libraryId)
                .Select(c => c.Id)
                .ToListAsync(ct);
            var colSet = colIds.ToHashSet();
            foreach (var kv in req.Cells ?? new Dictionary<string, string>())
            {
                if (!long.TryParse(kv.Key, out var colId) || !colSet.Contains(colId))
                    continue;
                var text = kv.Value?.Trim() ?? "";
                if (text.Length == 0) continue;
                _db.SegmentProcessCells.Add(new SegmentProcessCell
                {
                    RowId = rowId,
                    ColumnId = colId,
                    ValueText = text
                });
            }

            var lib = await _db.SegmentProcessLibraries.FirstAsync(x => x.Id == libraryId, ct);
            lib.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
        }

        public async Task<ConditionUniquenessResult> CheckConditionUniqueAsync(
            long libraryId, SegmentConditionUniqueRequest req, CancellationToken ct = default)
        {
            var exists = await _db.SegmentProcessLibraries.AsNoTracking().AnyAsync(x => x.Id == libraryId, ct);
            if (!exists) throw new InvalidOperationException("分段工艺库不存在");

            var incoming = SegmentSignature(req.Conditions);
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
                from c in _db.SegmentProcessRowConditions.AsNoTracking()
                join r in _db.SegmentProcessRows.AsNoTracking() on c.RowId equals r.Id
                where r.LibraryId == libraryId && (req.ExcludeRowId == null || r.Id != req.ExcludeRowId)
                select new
                {
                    c.RowId, c.SourceType, c.SourceKey, c.SignalConfigId, c.Operator, c.ValueText, c.MinValue, c.MaxValue,
                    c.SourceSwitchSignalId, c.SourceKeyMap
                }
            ).ToListAsync(ct);

            var matchCount = all.GroupBy(x => x.RowId).Count(g =>
            {
                var sig = string.Join("||", g.Select(x =>
                        $"{x.SourceType}|{x.SourceKey}|{x.SignalConfigId}|{x.Operator}|{x.ValueText}|{x.MinValue}|{x.MaxValue}{ConditionSourceSwitch.SignaturePart(x.SourceSwitchSignalId, x.SourceKeyMap)}")
                    .OrderBy(s => s, StringComparer.OrdinalIgnoreCase));
                return string.Equals(sig, incoming, StringComparison.OrdinalIgnoreCase);
            });

            return matchCount == 0
                ? new ConditionUniquenessResult
                {
                    Unique = true,
                    MatchCount = 0,
                    Message = "匹配条件在本库中唯一，可以另存为新行。"
                }
                : new ConditionUniquenessResult
                {
                    Unique = false,
                    MatchCount = matchCount,
                    Message = $"当前匹配条件已命中 {matchCount} 条已有工艺，筛选结果不唯一，不能另存为新行。请调整条件使其能唯一区分。"
                };
        }

        private static string SegmentSignature(List<SegmentProcessConditionDto>? conds)
        {
            var parts = new List<string>();
            foreach (var cond in conds ?? new())
            {
                var sourceType = NormalizeSourceType(cond.SourceType);
                var key = cond.SourceKey?.Trim() ?? "";
                if (sourceType == "Signal" && string.IsNullOrEmpty(key) && cond.SignalConfigId is > 0)
                    key = $"signal:{cond.SignalConfigId}";
                if (sourceType != "SegmentGap" && sourceType != "Signal" && string.IsNullOrEmpty(key))
                    continue;
                parts.Add($"{sourceType}|{key}|{cond.SignalConfigId}|{NormalizeOperator(cond.Operator)}|{cond.ValueText?.Trim()}|{cond.MinValue}|{cond.MaxValue}{ConditionSourceSwitch.SignaturePart(ConditionSourceSwitch.NormalizeSignalId(sourceType, cond.SourceSwitchSignalId), ConditionSourceSwitch.Serialize(sourceType, cond.SourceSwitchSignalId, cond.SourceKeyRules))}");
            }
            if (parts.Count == 0) return string.Empty;
            parts.Sort(StringComparer.OrdinalIgnoreCase);
            return string.Join("||", parts);
        }

        public async Task<SegmentProcessRowsPageDto> ListRowsAsync(long id, int skip, int take, CancellationToken ct = default)
            => await ListRowsAsync(id, skip, take, includeTotal: true, ct);

        public async Task<SegmentProcessRowsPageDto> ListRowsAsync(long id, int skip, int take, bool includeTotal, CancellationToken ct = default)
        {
            skip = Math.Max(0, skip);
            take = Math.Clamp(take <= 0 ? 30 : take, 1, 100);

            var rowMeta = await _db.SegmentProcessRows.AsNoTracking()
                .Where(r => r.LibraryId == id)
                .OrderBy(r => r.SortOrder).ThenBy(r => r.Id)
                .Skip(skip).Take(take)
                .Select(r => new { r.Id, r.Enable, r.SortOrder, r.Priority, r.Remark })
                .ToListAsync(ct);

            var total = 0;
            if (includeTotal)
            {
                total = skip == 0 && rowMeta.Count < take
                    ? rowMeta.Count
                    : await _db.SegmentProcessRows.AsNoTracking().CountAsync(r => r.LibraryId == id, ct);
            }

            var ids = rowMeta.Select(r => r.Id).ToList();
            var condMap = new Dictionary<long, List<SegmentProcessRowCondition>>();
            var cellMap = new Dictionary<long, List<(long ColumnId, string ValueText)>>();
            if (ids.Count > 0)
            {
                var conds = await _db.SegmentProcessRowConditions.AsNoTracking()
                    .Where(c => ids.Contains(c.RowId))
                    .OrderBy(c => c.DisplayOrder)
                    .ToListAsync(ct);
                foreach (var c in conds)
                {
                    if (!condMap.TryGetValue(c.RowId, out var list))
                        condMap[c.RowId] = list = new List<SegmentProcessRowCondition>();
                    list.Add(c);
                }

                var cells = await _db.SegmentProcessCells.AsNoTracking()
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

            return new SegmentProcessRowsPageDto
            {
                LibraryId = id,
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
                    return new SegmentProcessRowDto
                    {
                        Id = r.Id,
                        Enable = r.Enable,
                        SortOrder = r.SortOrder,
                        Priority = r.Priority,
                        Remark = r.Remark,
                        Conditions = (condMap.TryGetValue(r.Id, out var cl) ? cl : new List<SegmentProcessRowCondition>())
                            .Select(c => new SegmentProcessConditionDto
                            {
                                SourceType = c.SourceType,
                                SourceKey = c.SourceKey,
                                SignalConfigId = c.SignalConfigId,
                                SourceSwitchSignalId = c.SourceSwitchSignalId,
                                SourceKeyRules = ConditionSourceSwitch.Deserialize(c.SourceKeyMap),
                                Operator = c.Operator,
                                ValueText = c.ValueText,
                                MinValue = c.MinValue,
                                MaxValue = c.MaxValue,
                                DisplayOrder = c.DisplayOrder
                            }).ToList(),
                        Cells = cells
                    };
                }).ToList()
            };
        }

        public async Task<SegmentProcessLibraryDetailDto> SaveStructureAsync(long id, SegmentProcessLibraryGridRequest req, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            var writeCt = CancellationToken.None;
            _db.Database.SetCommandTimeout(TimeSpan.FromMinutes(2));

            var lib = await _db.SegmentProcessLibraries.FirstOrDefaultAsync(x => x.Id == id, writeCt)
                ?? throw new InvalidOperationException("分段工艺库不存在");

            var deviceType = await ResolveDeviceTypeAsync(lib.DeviceName, writeCt);
            var defaultAddressType = DefaultAddressType(deviceType);
            var defaultDataType = DefaultDataType(deviceType);

            var existingCols = await _db.SegmentProcessColumns.Where(c => c.LibraryId == id).ToListAsync(writeCt);
            var byId = existingCols.ToDictionary(c => c.Id);
            var byName = new Dictionary<string, SegmentProcessColumn>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in existingCols) byName[c.ParamName] = c;

            var keptIds = new HashSet<long>();
            var order = 0;
            foreach (var c in (req.Columns ?? new()).OrderBy(x => x.SortOrder))
            {
                if (string.IsNullOrWhiteSpace(c.ParamName)) continue;
                SegmentProcessColumn? entity = null;
                if (c.Id is > 0 && byId.TryGetValue(c.Id.Value, out var hit)) entity = hit;
                else if (byName.TryGetValue(c.ParamName.Trim(), out var byNameHit)) entity = byNameHit;

                if (entity == null)
                {
                    entity = new SegmentProcessColumn
                    {
                        LibraryId = lib.Id,
                        CreatedAt = DateTime.UtcNow
                    };
                    _db.SegmentProcessColumns.Add(entity);
                }

                entity.ParamName = c.ParamName.Trim();
                var kind = ProcessColumnKinds.Normalize(c.ColumnKind);
                entity.AddressType = ProcessColumnKinds.IsDisplay(kind)
                    ? (string.IsNullOrWhiteSpace(c.AddressType) ? "VIEW" : c.AddressType.Trim())
                    : (string.IsNullOrWhiteSpace(c.AddressType) ? defaultAddressType : c.AddressType.Trim());
                entity.AddressOffset = c.AddressOffset;
                entity.DbNumber = c.DbNumber;
                entity.StartByteOffset = c.StartByteOffset ?? (IsSiemens(deviceType) ? c.AddressOffset : null);
                entity.Bit = c.Bit;
                entity.DataType = TrimOrNull(c.DataType) ?? defaultDataType;
                entity.SortOrder = c.SortOrder != 0 ? c.SortOrder : order;
                entity.ColumnKind = kind;
                entity.Enable = c.Enable;
                byName[entity.ParamName] = entity;
                if (entity.Id > 0) keptIds.Add(entity.Id);
                order++;
            }

            // 请求中未再出现的列视为删除（大库走结构保存，不会整表重建）
            var toRemove = existingCols.Where(c => !keptIds.Contains(c.Id)).ToList();
            if (toRemove.Count > 0)
            {
                var removeIds = toRemove.Select(c => c.Id).ToList();
                await _db.SegmentProcessCells
                    .Where(cell => removeIds.Contains(cell.ColumnId))
                    .ExecuteDeleteAsync(writeCt);
                _db.SegmentProcessColumns.RemoveRange(toRemove);
            }

            if (req.WriteGroups != null)
            {
                await _db.SegmentProcessWriteGroups.Where(g => g.LibraryId == id).ExecuteDeleteAsync(writeCt);
                foreach (var g in req.WriteGroups.OrderBy(x => x.SegmentIndex))
                {
                    if (g.SegmentIndex < 1) continue;
                    var addressType = string.IsNullOrWhiteSpace(g.AddressType) ? defaultAddressType : g.AddressType.Trim();
                    var startByte = g.StartByte ?? (IsSiemens(deviceType) ? g.BaseAddress : (int?)null);
                    var baseAddress = IsSiemens(deviceType) ? (startByte ?? g.BaseAddress) : g.BaseAddress;
                    _db.SegmentProcessWriteGroups.Add(new SegmentProcessWriteGroup
                    {
                        LibraryId = lib.Id,
                        SegmentIndex = g.SegmentIndex,
                        AddressType = addressType,
                        BaseAddress = baseAddress,
                        DbNumber = string.Equals(addressType, "DB", StringComparison.OrdinalIgnoreCase)
                            ? (g.DbNumber ?? 1)
                            : g.DbNumber,
                        StartByte = startByte,
                        Bit = g.Bit,
                        DataType = TrimOrNull(g.DataType) ?? defaultDataType,
                        AddressRaw = TrimOrNull(g.AddressRaw),
                        SignalConfigId = g.SignalConfigId
                    });
                }
            }

            lib.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(writeCt);
            return (await GetAsync(id, includeRows: false, writeCt))!;
        }

        public Task<SegmentProcessCollectResult> PreviewMatchAsync(SegmentProcessCollectRequest req, CancellationToken ct = default)
            => CollectInternalAsync(req, false, ct);

        public async Task<SegmentProcessFilterRowsResult> FilterRowsAsync(
            SegmentProcessFilterRowsRequest req, CancellationToken ct = default)
        {
            var deviceName = req.DeviceName?.Trim() ?? "";
            if (string.IsNullOrEmpty(deviceName))
                return new SegmentProcessFilterRowsResult { Success = false, Message = "deviceName 必填" };
            if (req.LibraryId <= 0)
                return new SegmentProcessFilterRowsResult { Success = false, Message = "libraryId 必填" };

            var lib = await ResolveLibraryAsync(deviceName, req.LibraryId, ct);
            if (lib == null)
                return new SegmentProcessFilterRowsResult { Success = false, Message = "分段工艺库不存在", LibraryId = req.LibraryId };
            if (!string.Equals(lib.DeviceName, deviceName, StringComparison.OrdinalIgnoreCase))
                return new SegmentProcessFilterRowsResult
                {
                    Success = false,
                    Message = $"库属于设备 {lib.DeviceName}，与目标 {deviceName} 不一致",
                    LibraryId = lib.Id
                };

            var attrs = new Dictionary<string, string>(StringComparer.Ordinal);
            if (req.WorkOrderId is > 0)
            {
                var woAttrs = await _workOrders.GetAttributesAsync(req.WorkOrderId.Value, ct);
                foreach (var kv in woAttrs)
                {
                    if (!string.IsNullOrWhiteSpace(kv.Key))
                        attrs[kv.Key] = kv.Value ?? "";
                }
            }
            if (req.Attributes != null)
            {
                foreach (var kv in req.Attributes)
                {
                    if (!string.IsNullOrWhiteSpace(kv.Key))
                        attrs[kv.Key] = kv.Value ?? "";
                }
            }

            var signalCache = new Dictionary<long, double?>();
            // 筛行预览：含禁用行（与表格手动筛选一致）；正式采集仍只走 Enable
            var rows = lib.Rows.OrderByDescending(r => r.Priority).ThenBy(r => r.SortOrder).ToList();
            var firstBand = DetectFirstBandRowIds(rows.Where(r => r.Enable).ToList());
            var hits = new List<SegmentProcessFilteredRowDto>();
            var diagnostics = new List<string>();
            var failAttr = 0;
            var failOther = 0;
            var enabledCount = rows.Count(r => r.Enable);

            foreach (var row in rows)
            {
                var ok = true;
                string? failReason = null;
                foreach (var cond in row.Conditions.OrderBy(c => c.DisplayOrder))
                {
                    var type = NormalizeSourceType(cond.SourceType);
                    // 属性筛行：只核对工单/产品/自定义属性；间隙与信号留给试跑/采集
                    if (type is "SegmentGap" or "Signal") continue;
                    if (type is not ("ProductAttribute" or "WorkOrderAttribute" or "Custom"))
                    {
                        failReason = $"未识别条件类型 {cond.SourceType}";
                        ok = false;
                        failOther++;
                        break;
                    }

                    if (await ConditionMatchesAsync(deviceName, cond, 0, attrs, signalCache, row.Id, firstBand, ct))
                        continue;

                    ok = false;
                    failAttr++;
                    failReason = DescribeAttrConditionFail(cond, attrs);
                    break;
                }
                if (!ok)
                {
                    if (diagnostics.Count < 8 && !string.IsNullOrEmpty(failReason))
                        diagnostics.Add($"行#{row.Id}{(row.Enable ? "" : "(禁用)")}：{failReason}");
                    continue;
                }

                var cells = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var displayCells = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var cell in row.Cells)
                {
                    var col = cell.Column;
                    if (col != null && !col.Enable) continue;
                    if (col != null && ProcessColumnKinds.IsDisplay(col.ColumnKind))
                    {
                        displayCells[col.ParamName] = cell.ValueText;
                        continue;
                    }
                    cells[cell.ColumnId.ToString()] = cell.ValueText;
                    if (col != null) cells[col.ParamName] = cell.ValueText;
                }

                hits.Add(new SegmentProcessFilteredRowDto
                {
                    RowId = row.Id,
                    SortOrder = row.SortOrder,
                    Priority = row.Priority,
                    Enable = row.Enable,
                    Remark = row.Remark,
                    Conditions = row.Conditions.OrderBy(c => c.DisplayOrder).Select(c => new SegmentProcessConditionDto
                    {
                        SourceType = c.SourceType,
                        SourceKey = c.SourceKey,
                        SignalConfigId = c.SignalConfigId,
                        SourceSwitchSignalId = c.SourceSwitchSignalId,
                        SourceKeyRules = ConditionSourceSwitch.Deserialize(c.SourceKeyMap),
                        Operator = c.Operator,
                        ValueText = c.ValueText,
                        MinValue = c.MinValue,
                        MaxValue = c.MaxValue,
                        DisplayOrder = c.DisplayOrder
                    }).ToList(),
                    Cells = cells,
                    DisplayCells = displayCells
                });
            }

            SegmentProcessCollectResult? preview = null;
            if (req.Gaps is { Count: > 0 })
            {
                preview = await CollectInternalAsync(new SegmentProcessCollectRequest
                {
                    DeviceName = deviceName,
                    LibraryId = lib.Id,
                    Gaps = req.Gaps,
                    Attributes = attrs,
                    WorkOrderId = req.WorkOrderId
                }, false, ct);
            }

            string message;
            if (hits.Count > 0)
            {
                var disabledHits = hits.Count(h => !h.Enable);
                message = disabledHits > 0
                    ? $"按属性命中 {hits.Count} 行（其中 {disabledHits} 行禁用，正式采集不会用）"
                    : $"按属性命中 {hits.Count} 行";
            }
            else
            {
                message =
                    $"属性条件下无命中行（库内 {rows.Count} 行/启用 {enabledCount}；已解析 {attrs.Count} 个属性；属性未过 {failAttr}）";
                if (failOther > 0) message += $"；其它未过 {failOther}";
                if (diagnostics.Count == 0 && rows.Count == 0)
                    message += "；库中无数据行";
                else if (diagnostics.Count > 0)
                    message += "。样例：" + string.Join("；", diagnostics.Take(3));
            }

            return new SegmentProcessFilterRowsResult
            {
                Success = true,
                Message = message,
                LibraryId = lib.Id,
                ResolvedAttributes = attrs,
                Rows = hits,
                Preview = preview,
                Diagnostics = diagnostics
            };
        }

        private static string DescribeAttrConditionFail(
            SegmentProcessRowCondition cond, Dictionary<string, string> attrs)
        {
            var key = (cond.SourceKey ?? "").Trim();
            if (string.IsNullOrEmpty(key)) return "属性条件缺少 SourceKey";
            var op = NormalizeOperator(cond.Operator);
            var expect = op == "Between"
                ? $"{cond.MinValue}~{cond.MaxValue}"
                : (cond.ValueText ?? "");
            if (!TryGetAttr(attrs, key, out var actual))
            {
                var have = attrs.Count == 0
                    ? "无"
                    : string.Join(",", attrs.Keys.OrderBy(k => k).Take(15));
                return $"键「{key}」不在属性中（期望 {op} {expect}；当前有：{have}）";
            }
            return $"键「{key}」实际=\"{actual}\" 不满足 {op} 期望=\"{expect}\"";
        }

        public Task<SegmentProcessCollectResult> CollectAsync(SegmentProcessCollectRequest req, CancellationToken ct = default)
            => CollectInternalAsync(req, true, ct);

        private async Task<SegmentProcessCollectResult> CollectInternalAsync(
            SegmentProcessCollectRequest req, bool persist, CancellationToken ct)
        {
            var deviceName = req.DeviceName?.Trim() ?? "";
            if (string.IsNullOrEmpty(deviceName)) return Fail("deviceName 必填");

            var lib = await ResolveLibraryAsync(deviceName, req.LibraryId, ct);
            if (lib == null) return Fail($"设备 {deviceName} 无可用分段工艺库");
            if (!string.Equals(lib.DeviceName, deviceName, StringComparison.OrdinalIgnoreCase))
                return Fail($"分段库「{lib.Name}」属于设备 {lib.DeviceName}，与目标设备 {deviceName} 不一致");

            List<double> gaps;
            try
            {
                gaps = req.Gaps is { Count: > 0 } ? req.Gaps : await ReadGapsFromDeviceAsync(lib, ct);
            }
            catch (Exception ex)
            {
                return Fail($"读取缝隙失败：{ex.Message}", lib.Id);
            }

            if (gaps.Count == 0) return Fail("缝隙段数为 0", lib.Id);
            if (gaps.Count > lib.MaxSegments) return Fail($"缝隙段数 {gaps.Count} 超过最大段数 {lib.MaxSegments}", lib.Id);

            var attrs = new Dictionary<string, string>(StringComparer.Ordinal);

            // 先打底工单/产品属性，再叠请求 Attributes（请求可覆盖同键）
            if (req.WorkOrderId is > 0)
            {
                var woAttrs = await _workOrders.GetAttributesAsync(req.WorkOrderId.Value, ct);
                foreach (var kv in woAttrs)
                {
                    if (!string.IsNullOrWhiteSpace(kv.Key))
                        attrs[kv.Key] = kv.Value ?? "";
                }
            }
            else if (req.ProductId is > 0)
            {
                var product = await _db.Products.AsNoTracking()
                    .Include(p => p.AttributeValues).ThenInclude(v => v.AttributeDefinition)
                    .FirstOrDefaultAsync(p => p.Id == req.ProductId.Value, ct);
                if (product != null)
                {
                    foreach (var v in product.AttributeValues.Where(x => x.AttributeDefinition != null))
                        attrs[v.AttributeDefinition!.AttributeKey] = v.AttributeValue ?? "";
                }
            }

            if (req.Attributes != null)
            {
                foreach (var kv in req.Attributes)
                {
                    if (!string.IsNullOrWhiteSpace(kv.Key))
                        attrs[kv.Key] = kv.Value ?? "";
                }
            }

            _logger.LogInformation(
                "【分段匹配】Device={Device} Library={Lib} Wo={Wo} AttrCount={Count} Attrs={Attrs}",
                deviceName, lib.Id, req.WorkOrderId,
                attrs.Count,
                string.Join("; ", attrs.OrderBy(kv => kv.Key).Select(kv => $"{kv.Key}={kv.Value}")));

            var signalCache = new Dictionary<long, double?>();
            var rows = lib.Rows.Where(r => r.Enable).OrderByDescending(r => r.Priority).ThenBy(r => r.SortOrder).ToList();
            var firstBandRowIds = DetectFirstBandRowIds(rows);
            var matches = new List<SegmentProcessSegmentMatchDto>();

            for (var i = 0; i < gaps.Count; i++)
            {
                var gap = gaps[i];
                SegmentProcessRow? hit = null;
                foreach (var row in rows)
                {
                    var ok = true;
                    foreach (var cond in row.Conditions.OrderBy(c => c.DisplayOrder))
                    {
                        if (!await ConditionMatchesAsync(deviceName, cond, gap, attrs, signalCache, row.Id, firstBandRowIds, ct))
                        {
                            ok = false;
                            break;
                        }
                    }
                    // 无条件的行视为兜底（不推荐）；仍允许
                    if (ok && (row.Conditions.Count > 0 || hit == null))
                    {
                        hit = row;
                        if (row.Conditions.Count > 0) break;
                    }
                }

                if (hit == null)
                {
                    matches.Add(new SegmentProcessSegmentMatchDto
                    {
                        SegmentIndex = i + 1,
                        Gap = gap,
                        Matched = false,
                        Message = await ExplainGapMissAsync(
                            deviceName, gap, rows, attrs, signalCache, firstBandRowIds, ct)
                    });
                }
                else
                {
                    var cells = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    var displayCells = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var cell in hit.Cells)
                    {
                        var col = cell.Column;
                        if (col != null && !col.Enable) continue;
                        var value = cell.ValueText;
                        if (col != null && ProcessColumnKinds.IsDisplay(col.ColumnKind))
                        {
                            displayCells[col.ParamName] = value;
                            continue;
                        }
                        var key = cell.ColumnId.ToString();
                        cells[key] = value;
                        if (col != null) cells[col.ParamName] = value;
                    }
                    matches.Add(new SegmentProcessSegmentMatchDto
                    {
                        SegmentIndex = i + 1,
                        Gap = gap,
                        Matched = true,
                        RowId = hit.Id,
                        Cells = cells,
                        DisplayCells = displayCells
                    });
                }
            }

            if (matches.Any(m => !m.Matched))
            {
                var miss = string.Join("；", matches.Where(m => !m.Matched).Select(m => $"第{m.SegmentIndex}段({m.Gap})"));
                var hint = matches.Where(m => !m.Matched).Select(m => m.Message).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x));
                return new SegmentProcessCollectResult
                {
                    Success = false,
                    Message = string.IsNullOrWhiteSpace(hint)
                        ? $"存在未命中段，已停止：{miss}"
                        : $"存在未命中段，已停止：{miss}。原因：{hint}",
                    LibraryId = lib.Id,
                    Gaps = gaps,
                    Matches = matches
                };
            }

            List<RobotWriteItemRequest> commands;
            try
            {
                commands = ComposeCommands(lib, matches);
            }
            catch (Exception ex)
            {
                return new SegmentProcessCollectResult
                {
                    Success = false,
                    Message = $"组合写入失败：{ex.Message}",
                    LibraryId = lib.Id,
                    Gaps = gaps,
                    Matches = matches
                };
            }

            long? sessionId = null;
            if (persist)
            {
                var olds = await _db.SegmentProcessSessions
                    .Where(s => s.DeviceName == deviceName && s.Status == "Ready").ToListAsync(ct);
                foreach (var o in olds) { o.Status = "Expired"; o.UpdatedAt = DateTime.UtcNow; }

                var session = new SegmentProcessSession
                {
                    DeviceName = deviceName,
                    LibraryId = lib.Id,
                    Status = "Ready",
                    GapsJson = JsonSerializer.Serialize(gaps, JsonOpts),
                    MatchesJson = JsonSerializer.Serialize(matches, JsonOpts),
                    ComposedJson = JsonSerializer.Serialize(commands, JsonOpts),
                    WorkOrderId = req.WorkOrderId,
                    ProductId = req.ProductId,
                    CreatedAt = DateTime.UtcNow,
                    UpdatedAt = DateTime.UtcNow,
                    ExpiresAt = DateTime.UtcNow.AddSeconds(Math.Max(30, lib.SessionTtlSeconds))
                };
                _db.SegmentProcessSessions.Add(session);
                await _db.SaveChangesAsync(ct);
                sessionId = session.Id;
            }

            return new SegmentProcessCollectResult
            {
                Success = true,
                Message = persist ? $"已缓存待下发，共 {gaps.Count} 段" : $"试跑成功，共 {gaps.Count} 段",
                LibraryId = lib.Id,
                SessionId = sessionId,
                Gaps = gaps,
                Matches = matches,
                ComposedCommands = commands
            };
        }

        public async Task<SegmentProcessDownloadResult> DownloadReadyAsync(SegmentProcessDownloadRequest req, CancellationToken ct = default)
        {
            var deviceName = req.DeviceName?.Trim() ?? "";
            if (string.IsNullOrEmpty(deviceName))
                return new SegmentProcessDownloadResult { Success = false, Message = "deviceName 必填" };

            var session = req.SessionId is > 0
                ? await _db.SegmentProcessSessions.FirstOrDefaultAsync(s => s.Id == req.SessionId.Value, ct)
                : await _db.SegmentProcessSessions
                    .Where(s => s.DeviceName == deviceName && s.Status == "Ready"
                        && (req.LibraryId == null || req.LibraryId <= 0 || s.LibraryId == req.LibraryId))
                    .OrderByDescending(s => s.Id).FirstOrDefaultAsync(ct);

            if (session == null)
                return new SegmentProcessDownloadResult { Success = false, Message = "没有待下发的分段工艺会话" };
            if (session.Status != "Ready")
                return new SegmentProcessDownloadResult { Success = false, Message = $"会话状态 {session.Status}", SessionId = session.Id };
            if (session.ExpiresAt < DateTime.UtcNow)
            {
                session.Status = "Expired";
                session.UpdatedAt = DateTime.UtcNow;
                await _db.SaveChangesAsync(ct);
                return new SegmentProcessDownloadResult { Success = false, Message = "会话已过期", SessionId = session.Id };
            }

            var commands = JsonSerializer.Deserialize<List<RobotWriteItemRequest>>(session.ComposedJson ?? "[]", JsonOpts)
                           ?? new List<RobotWriteItemRequest>();
            if (commands.Count == 0)
                return new SegmentProcessDownloadResult { Success = false, Message = "组合命令为空", SessionId = session.Id };

            try
            {
                var writeResult = await _writeService.WriteBatchAsync(deviceName, new RobotWriteBatchRequest
                {
                    Commands = commands,
                    AllowUnconfiguredAddresses = req.AllowUnconfiguredAddresses,
                    Operator = req.Operator ?? "segment_process",
                    Reason = req.Reason ?? $"segment-session:{session.Id}"
                }, ct);
                session.Status = writeResult.Success ? "Downloaded" : "Failed";
                session.ErrorMessage = writeResult.Success ? null : "写入失败";
                session.UpdatedAt = DateTime.UtcNow;
                await _db.SaveChangesAsync(ct);
                return new SegmentProcessDownloadResult
                {
                    Success = writeResult.Success,
                    Message = writeResult.Success ? "分段工艺下发成功" : "分段工艺写入失败",
                    SessionId = session.Id,
                    WriteResult = writeResult
                };
            }
            catch (Exception ex)
            {
                session.Status = "Failed";
                session.ErrorMessage = ex.Message;
                session.UpdatedAt = DateTime.UtcNow;
                await _db.SaveChangesAsync(ct);
                return new SegmentProcessDownloadResult { Success = false, Message = ex.Message, SessionId = session.Id };
            }
        }

        // ---- match / compose ----

        private static HashSet<long> DetectFirstBandRowIds(List<SegmentProcessRow> rows)
        {
            // 仅看缝隙 Between：min 最小的那一档视为「首档」双侧闭；后续档半开 (min, max]
            var set = new HashSet<long>();
            double? minMin = null;
            foreach (var r in rows)
            {
                foreach (var c in r.Conditions.Where(IsSegmentGapBetween))
                {
                    if (!c.MinValue.HasValue) continue;
                    if (minMin == null || c.MinValue.Value < minMin.Value) minMin = c.MinValue.Value;
                }
            }
            if (minMin == null) return set;
            foreach (var r in rows)
            {
                if (r.Conditions.Any(c =>
                        IsSegmentGapBetween(c)
                        && c.MinValue.HasValue
                        && Math.Abs(c.MinValue.Value - minMin.Value) < 1e-9))
                    set.Add(r.Id);
            }
            return set;
        }

        private static bool IsSegmentGapBetween(SegmentProcessRowCondition c)
            => string.Equals(NormalizeSourceType(c.SourceType), "SegmentGap", StringComparison.Ordinal)
               && string.Equals(NormalizeOperator(c.Operator), "Between", StringComparison.Ordinal);

        /// <summary>未命中时给出可读原因（常见：继承了工艺筛选但试跑未填属性）</summary>
        private async Task<string> ExplainGapMissAsync(
            string deviceName,
            double gap,
            List<SegmentProcessRow> rows,
            Dictionary<string, string> attrs,
            Dictionary<long, double?> signalCache,
            HashSet<long> firstBandRowIds,
            CancellationToken ct)
        {
            if (rows.Count == 0) return "库中无启用的数据行";

            var gapOnlyWouldHit = 0;
            var blockedByAttr = 0;
            var blockedBySignal = 0;
            string? sampleAttrKey = null;

            foreach (var row in rows)
            {
                var gapOk = true;
                var attrFail = false;
                var signalFail = false;
                foreach (var cond in row.Conditions.OrderBy(c => c.DisplayOrder))
                {
                    var type = NormalizeSourceType(cond.SourceType);
                    if (type == "SegmentGap")
                    {
                        if (!await ConditionMatchesAsync(deviceName, cond, gap, attrs, signalCache, row.Id, firstBandRowIds, ct))
                        {
                            gapOk = false;
                            break;
                        }
                        continue;
                    }

                    if (!await ConditionMatchesAsync(deviceName, cond, gap, attrs, signalCache, row.Id, firstBandRowIds, ct))
                    {
                        if (type is "ProductAttribute" or "WorkOrderAttribute" or "Custom")
                        {
                            attrFail = true;
                            sampleAttrKey ??= string.IsNullOrWhiteSpace(cond.SourceKey) ? type : cond.SourceKey;
                        }
                        else if (type == "Signal")
                            signalFail = true;
                        else
                            gapOk = false;
                    }
                }

                if (!gapOk) continue;
                // 间隙条件已满足（或无间隙条件）
                var hasNonGap = row.Conditions.Any(c => NormalizeSourceType(c.SourceType) != "SegmentGap");
                if (!hasNonGap)
                    gapOnlyWouldHit++;
                else if (attrFail)
                    blockedByAttr++;
                else if (signalFail)
                    blockedBySignal++;
            }

            if (blockedByAttr > 0)
            {
                var detail = "";
                if (!string.IsNullOrWhiteSpace(sampleAttrKey))
                {
                    if (!TryGetAttr(attrs, sampleAttrKey, out var actualVal))
                    {
                        var have = attrs.Count == 0
                            ? "无"
                            : string.Join(",", attrs.Keys.OrderBy(k => k).Take(12));
                        detail = $"：键「{sampleAttrKey}」在匹配属性中不存在（当前有：{have}）";
                    }
                    else
                    {
                        // 找一行期望值做对比
                        string? expected = null;
                        foreach (var row in rows)
                        {
                            var c = row.Conditions.FirstOrDefault(x =>
                                string.Equals(x.SourceKey, sampleAttrKey, StringComparison.OrdinalIgnoreCase)
                                && NormalizeSourceType(x.SourceType) is "ProductAttribute" or "WorkOrderAttribute" or "Custom");
                            if (c != null) { expected = c.ValueText; break; }
                        }
                        detail = $"：键「{sampleAttrKey}」实际={actualVal ?? ""}，行期望≈{expected ?? "?"}";
                    }
                }
                return attrs.Count == 0
                    ? $"缝隙 {gap} 可对上间隙区间，但行上还有工单/产品属性条件未满足（约 {blockedByAttr} 行）。试跑请填属性 JSON 或先开工且工单含对应属性{detail}"
                    : $"缝隙 {gap} 可对上间隙，但属性条件未命中（约 {blockedByAttr} 行）{detail}";
            }
            if (blockedBySignal > 0)
                return $"缝隙 {gap} 可对上间隙，但信号条件未命中（约 {blockedBySignal} 行）";
            if (gapOnlyWouldHit == 0)
                return $"缝隙 {gap} 不在任何行的间隙区间内（请核对 Between 的 min/max；非首档为左开右闭）";
            return $"缝隙 {gap} 未命中任何行";
        }

        private static bool EvaluateCondition(
            SegmentProcessRowCondition cond, double actual, long rowId, HashSet<long> firstBandRowIds)
        {
            var op = NormalizeOperator(cond.Operator);
            return op switch
            {
                "Equals" => double.TryParse(cond.ValueText, out var eq) && Math.Abs(actual - eq) < 1e-9,
                "Gt" => cond.MinValue.HasValue ? actual > cond.MinValue.Value : false,
                "Gte" => cond.MinValue.HasValue ? actual >= cond.MinValue.Value : false,
                "Lt" => cond.MaxValue.HasValue ? actual < cond.MaxValue.Value : false,
                "Lte" => cond.MaxValue.HasValue ? actual <= cond.MaxValue.Value : false,
                "Between" => EvaluateBetween(cond, actual, firstBandRowIds.Contains(rowId)),
                _ => false
            };
        }

        private static bool EvaluateBetween(SegmentProcessRowCondition cond, double actual, bool isFirstBand)
        {
            if (!cond.MinValue.HasValue || !cond.MaxValue.HasValue) return false;
            return isFirstBand
                ? actual >= cond.MinValue.Value && actual <= cond.MaxValue.Value
                : actual > cond.MinValue.Value && actual <= cond.MaxValue.Value;
        }

        private async Task<bool> ConditionMatchesAsync(
            string deviceName,
            SegmentProcessRowCondition cond,
            double segmentGap,
            Dictionary<string, string> attrs,
            Dictionary<long, double?> signalCache,
            long rowId,
            HashSet<long> firstBandRowIds,
            CancellationToken ct)
        {
            var type = NormalizeSourceType(cond.SourceType);
            var op = NormalizeOperator(cond.Operator);

            // 属性类条件：Equals 按文本比较（支持中文工单属性）；其它运算符走数值
            if (type is "ProductAttribute" or "WorkOrderAttribute" or "Custom")
            {
                var lookupKey = cond.SourceKey ?? "";
                if (cond.SourceSwitchSignalId is > 0 && !string.IsNullOrWhiteSpace(cond.SourceKeyMap))
                {
                    var sid = cond.SourceSwitchSignalId.Value;
                    if (!signalCache.TryGetValue(sid, out var cachedNum))
                    {
                        cachedNum = await ReadSignalNumericAsync(deviceName, sid, ct);
                        signalCache[sid] = cachedNum;
                    }
                    var textSignals = new Dictionary<long, string>();
                    if (cachedNum.HasValue)
                        textSignals[sid] = ConditionSourceSwitch.FormatNumber(cachedNum.Value);
                    if (!ConditionSourceSwitch.TryResolveKey(cond.SourceKey, sid, cond.SourceKeyMap, textSignals, out lookupKey))
                        return false;
                }
                else if (string.IsNullOrWhiteSpace(lookupKey))
                {
                    return false;
                }

                if (!TryGetAttr(attrs, lookupKey, out var text)) return false;
                text ??= string.Empty;

                // Equals；或 Between 但未填 min/max、仅有 ValueText 时按等于处理（兼容脏数据）
                if (op == "Equals"
                    || (op == "Between" && !cond.MinValue.HasValue && !cond.MaxValue.HasValue
                        && !string.IsNullOrWhiteSpace(cond.ValueText)))
                    return AttrEquals(text, cond.ValueText);

                if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var n)
                    && !double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out n))
                    return false;
                return EvaluateCondition(cond, n, rowId, firstBandRowIds);
            }

            var actual = await ResolveConditionValueAsync(deviceName, cond, segmentGap, attrs, signalCache, ct);
            return actual != null && EvaluateCondition(cond, actual.Value, rowId, firstBandRowIds);
        }

        private static bool AttrEquals(string? actual, string? expected)
        {
            var a = (actual ?? string.Empty).Trim();
            var e = (expected ?? string.Empty).Trim();
            if (string.Equals(a, e, StringComparison.Ordinal)) return true;
            // 数值等价：3 / 3.0 / 3.00
            if (double.TryParse(a, NumberStyles.Float, CultureInfo.InvariantCulture, out var na)
                && double.TryParse(e, NumberStyles.Float, CultureInfo.InvariantCulture, out var ne))
                return Math.Abs(na - ne) < 1e-9;
            if (double.TryParse(a, NumberStyles.Float, CultureInfo.CurrentCulture, out na)
                && double.TryParse(e, NumberStyles.Float, CultureInfo.CurrentCulture, out ne))
                return Math.Abs(na - ne) < 1e-9;
            return false;
        }

        private static bool TryGetAttr(Dictionary<string, string> attrs, string key, out string? value)
        {
            if (attrs.TryGetValue(key, out value)) return true;
            // 兼容历史产品属性忽略大小写
            foreach (var kv in attrs)
            {
                if (string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase))
                {
                    value = kv.Value;
                    return true;
                }
            }
            value = null;
            return false;
        }

        private async Task<double?> ResolveConditionValueAsync(
            string deviceName,
            SegmentProcessRowCondition cond,
            double segmentGap,
            Dictionary<string, string> attrs,
            Dictionary<long, double?> signalCache,
            CancellationToken ct)
        {
            var type = NormalizeSourceType(cond.SourceType);
            if (type == "SegmentGap") return segmentGap;
            if (type is "ProductAttribute" or "WorkOrderAttribute" or "Custom")
            {
                if (string.IsNullOrWhiteSpace(cond.SourceKey)) return null;
                if (!TryGetAttr(attrs, cond.SourceKey, out var text) || text == null) return null;
                return double.TryParse(text, out var n) ? n : null;
            }
            if (type == "Signal")
            {
                if (!cond.SignalConfigId.HasValue) return null;
                if (signalCache.TryGetValue(cond.SignalConfigId.Value, out var cached)) return cached;
                var v = await ReadSignalNumericAsync(deviceName, cond.SignalConfigId.Value, ct);
                signalCache[cond.SignalConfigId.Value] = v;
                return v;
            }
            return null;
        }

        private List<RobotWriteItemRequest> ComposeCommands(
            SegmentProcessLibrary lib,
            List<SegmentProcessSegmentMatchDto> matches)
        {
            var columns = lib.Columns
                .Where(c => c.Enable && !ProcessColumnKinds.IsDisplay(c.ColumnKind))
                .OrderBy(c => c.SortOrder)
                .ToList();
            if (columns.Count == 0) throw new InvalidOperationException("请先配置并启用可写入的参数列（焊接速度/电流等）；仅显示/停用列不会下发");
            var groups = lib.WriteGroups.ToDictionary(g => g.SegmentIndex);
            var commands = new List<RobotWriteItemRequest>();

            foreach (var m in matches)
            {
                if (!groups.TryGetValue(m.SegmentIndex, out var group))
                    throw new InvalidOperationException($"缺少第 {m.SegmentIndex} 组写入起点，请在「写入组」中配置");

                var row = lib.Rows.First(r => r.Id == m.RowId);
                var cellByColId = row.Cells.ToDictionary(c => c.ColumnId, c => c.ValueText);

                foreach (var col in columns)
                {
                    if (!cellByColId.TryGetValue(col.Id, out var valueText))
                        valueText = "";
                    commands.Add(BuildWrite(group, col, valueText, $"seg{m.SegmentIndex}:{col.ParamName}"));
                }
            }
            return commands;
        }

        private static RobotWriteItemRequest BuildWrite(
            SegmentProcessWriteGroup group,
            SegmentProcessColumn col,
            string valueText,
            string tag)
        {
            var addressType = (string.IsNullOrWhiteSpace(col.AddressType) ? group.AddressType : col.AddressType)
                .Trim()
                .ToUpperInvariant();
            var isSiemensArea = addressType is "DB" or "I" or "Q" or "M";
            var isPr = addressType is "PR_JOINT" or "PR_WORLD";
            var req = new RobotWriteItemRequest
            {
                AddressType = addressType,
                Address = group.BaseAddress + col.AddressOffset,
                DbNumber = string.Equals(addressType, "DB", StringComparison.OrdinalIgnoreCase)
                    ? (col.DbNumber ?? group.DbNumber ?? 1)
                    : (col.DbNumber ?? group.DbNumber),
                StartByte = (group.StartByte ?? group.BaseAddress) + (col.StartByteOffset ?? col.AddressOffset),
                Bit = col.Bit ?? group.Bit,
                DataType = col.DataType ?? group.DataType,
                ClientTag = tag
            };
            if (isSiemensArea && string.IsNullOrWhiteSpace(req.DataType))
                req.DataType = "Real";
            // 西门子写入以 StartByte 为准
            if (isSiemensArea)
                req.Address = req.StartByte ?? req.Address;

            ApplyPrExtrasFromGroup(group, req);

            var dt = (req.DataType ?? "").Trim();
            var isBool = string.Equals(dt, "Bool", StringComparison.OrdinalIgnoreCase)
                         || string.Equals(dt, "BOOL", StringComparison.OrdinalIgnoreCase)
                         || addressType is "DI" or "DO" or "UO";

            if (isPr)
            {
                if (!TryParsePrCell(valueText, addressType, out var axes, out var config, out var err))
                    throw new InvalidOperationException($"参数「{col.ParamName}」{err}");
                req.AxisValues = axes;
                if (config != null) req.Config = config;
                return req;
            }

            if (isBool)
                req.BoolValue = valueText is "1" or "true" or "True" or "TRUE" or "ON" or "on";
            else if (double.TryParse(valueText, out var num))
                req.Value = num;
            else
                throw new InvalidOperationException($"参数「{col.ParamName}」值「{valueText}」无法解析");
            return req;
        }

        /// <summary>
        /// 单元格：轴值逗号分隔至少6个；PR_WORLD 可选第二段 Config（用 | 分隔），如 10,0,20,0,90,0|1,0,0,0,0,0,0
        /// </summary>
        private static bool TryParsePrCell(
            string? valueText,
            string addressType,
            out double[] axes,
            out short[]? config,
            out string error)
        {
            axes = Array.Empty<double>();
            config = null;
            error = "";
            var raw = (valueText ?? "").Trim();
            if (string.IsNullOrEmpty(raw))
            {
                error = "PR 需要至少 6 个轴值，如 10,0,20,0,90,0";
                return false;
            }

            string axisPart = raw;
            string? configPart = null;
            var pipe = raw.IndexOf('|');
            if (pipe >= 0)
            {
                axisPart = raw[..pipe].Trim();
                configPart = raw[(pipe + 1)..].Trim();
            }

            var axisList = new List<double>();
            foreach (var token in axisPart.Split(new[] { ',', '，', ' ', '\t', ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (!double.TryParse(token.Trim(), out var n))
                {
                    error = $"轴值「{token}」不是数字";
                    return false;
                }
                axisList.Add(n);
            }

            if (axisList.Count < 6)
            {
                error = addressType == "PR_WORLD"
                    ? "PR_WORLD 需要至少 6 个值 (X,Y,Z,W,P,R)，如 10,0,20,0,90,0"
                    : "PR_JOINT 需要至少 6 个轴值 (J1~J6)，如 10,0,20,0,90,0";
                return false;
            }

            axes = axisList.ToArray();

            if (!string.IsNullOrWhiteSpace(configPart) && addressType == "PR_WORLD")
            {
                var cfg = new List<short>();
                foreach (var token in configPart.Split(new[] { ',', '，', ' ', '\t', ';' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    if (!double.TryParse(token.Trim(), out var n))
                    {
                        error = $"Config「{token}」不是数字";
                        return false;
                    }
                    cfg.Add((short)Math.Truncate(n));
                    if (cfg.Count >= 7) break;
                }
                if (cfg.Count > 0) config = cfg.ToArray();
            }

            return true;
        }

        /// <summary>写入组 AddressRaw 可存 UF/UT：UF=1;UT=2</summary>
        private static void ApplyPrExtrasFromGroup(SegmentProcessWriteGroup group, RobotWriteItemRequest req)
        {
            var raw = group.AddressRaw;
            if (string.IsNullOrWhiteSpace(raw)) return;
            foreach (var part in raw.Split(new[] { ';', ',', '|' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var kv = part.Split('=', 2, StringSplitOptions.TrimEntries);
                if (kv.Length != 2) continue;
                if (kv[0].Equals("UF", StringComparison.OrdinalIgnoreCase)
                    && short.TryParse(kv[1], out var uf))
                    req.UserFrame = uf;
                else if (kv[0].Equals("UT", StringComparison.OrdinalIgnoreCase)
                    && short.TryParse(kv[1], out var ut))
                    req.UserTool = ut;
            }
        }

        // ---- device read (same as before) ----

        private async Task<List<double>> ReadGapsFromDeviceAsync(SegmentProcessLibrary lib, CancellationToken ct)
        {
            var gapIds = ParseGapIds(lib.GapSignalsJson);
            if (gapIds.Count == 0) throw new InvalidOperationException("未配置缝隙信号，且未传入 gaps");

            var count = lib.MaxSegments;
            if (string.Equals(lib.SegmentCountMode, "FromSignal", StringComparison.OrdinalIgnoreCase))
            {
                if (!lib.SegmentCountSignalConfigId.HasValue)
                    throw new InvalidOperationException("FromSignal 未配置段数信号");
                var countVal = await ReadSignalNumericAsync(lib.DeviceName, lib.SegmentCountSignalConfigId.Value, ct)
                    ?? throw new InvalidOperationException("读取段数失败");
                count = (int)Math.Round(countVal);
                if (count < 1 || count > lib.MaxSegments)
                    throw new InvalidOperationException($"段数 {count} 非法（最大 {lib.MaxSegments}）");
            }
            else count = Math.Min(lib.MaxSegments, gapIds.Count);

            if (gapIds.Count < count) throw new InvalidOperationException($"缝隙信号不足：需 {count} 个，已配 {gapIds.Count}");
            var gaps = new List<double>();
            for (var i = 0; i < count; i++)
            {
                var v = await ReadSignalNumericAsync(lib.DeviceName, gapIds[i], ct)
                    ?? throw new InvalidOperationException($"读取第 {i + 1} 段缝隙失败");
                gaps.Add(v);
            }
            return gaps;
        }

        private async Task<double?> ReadSignalNumericAsync(string deviceName, long signalConfigId, CancellationToken ct)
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
                    "R" => await comm.ReadRAsync(signal.Address),
                    "GI" => await comm.ReadGIAsync(signal.Address),
                    "GO" => await comm.ReadGOAsync(signal.Address),
                    "DI" => await comm.ReadDIAsync(signal.Address) ? 1.0 : 0.0,
                    "DO" => await comm.ReadDOAsync(signal.Address) ? 1.0 : 0.0,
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
                if (value is bool b) return b ? 1.0 : 0.0;
                if (value is IConvertible) return Convert.ToDouble(value);
            }
            throw new InvalidOperationException($"设备类型 {type} 暂不支持读取");
        }

        private async Task<SegmentProcessLibrary?> ResolveLibraryAsync(string deviceName, long? libraryId, CancellationToken ct)
        {
            if (libraryId is > 0) return await LoadLibraryAsync(libraryId.Value, true, ct);
            var id = await _db.SegmentProcessLibraries.AsNoTracking()
                .Where(x => x.DeviceName == deviceName && x.Enable)
                .OrderByDescending(x => x.Priority)
                .Select(x => (long?)x.Id).FirstOrDefaultAsync(ct);
            return id == null ? null : await LoadLibraryAsync(id.Value, true, ct);
        }

        private Task<SegmentProcessLibrary?> LoadLibraryAsync(long id, bool asNoTracking, CancellationToken ct)
            => LoadLibraryAsync(id, asNoTracking, includeRows: true, ct);

        private async Task<string> AllocateSegmentLibraryCloneNameAsync(string deviceName, string preferred, CancellationToken ct)
        {
            var baseName = string.IsNullOrWhiteSpace(preferred) ? "副本" : preferred.Trim();
            var existing = await _db.SegmentProcessLibraries.AsNoTracking()
                .Where(x => x.DeviceName == deviceName)
                .Select(x => x.Name)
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

        private async Task<SegmentProcessLibrary?> LoadLibraryAsync(long id, bool asNoTracking, bool includeRows, CancellationToken ct)
        {
            // 大库全量 Include 易笛卡尔积超时；拆分查询 + 拉长命令超时
            _db.Database.SetCommandTimeout(TimeSpan.FromMinutes(5));
            IQueryable<SegmentProcessLibrary> q = _db.SegmentProcessLibraries
                .Include(x => x.Columns)
                .Include(x => x.WriteGroups);
            if (includeRows)
            {
                q = q
                    .AsSplitQuery()
                    .Include(x => x.Rows).ThenInclude(r => r.Conditions)
                    .Include(x => x.Rows).ThenInclude(r => r.Cells).ThenInclude(c => c.Column);
            }
            if (asNoTracking) q = q.AsNoTracking();
            return await q.FirstOrDefaultAsync(x => x.Id == id, ct);
        }

        private static SegmentProcessLibraryDetailDto ToDetail(SegmentProcessLibrary lib)
        {
            var colClient = lib.Columns.OrderBy(c => c.SortOrder)
                .ToDictionary(c => c.Id, c => c.Id.ToString());
            return new SegmentProcessLibraryDetailDto
            {
                Id = lib.Id,
                DeviceName = lib.DeviceName,
                Name = lib.Name,
                Enable = lib.Enable,
                Priority = lib.Priority,
                Description = lib.Description,
                MaxSegments = lib.MaxSegments,
                SegmentCountMode = lib.SegmentCountMode,
                SegmentCountSignalConfigId = lib.SegmentCountSignalConfigId,
                GapSignalConfigIds = ParseGapIds(lib.GapSignalsJson),
                SessionTtlSeconds = lib.SessionTtlSeconds,
                Columns = lib.Columns.OrderBy(c => c.SortOrder).Select(c => new SegmentProcessColumnDto
                {
                    Id = c.Id,
                    ParamName = c.ParamName,
                    AddressType = c.AddressType,
                    AddressOffset = c.AddressOffset,
                    DbNumber = c.DbNumber,
                    StartByteOffset = c.StartByteOffset,
                    Bit = c.Bit,
                    DataType = c.DataType,
                    SortOrder = c.SortOrder,
                    ColumnKind = ProcessColumnKinds.Normalize(c.ColumnKind),
                    Enable = c.Enable,
                    ClientKey = c.Id.ToString()
                }).ToList(),
                WriteGroups = lib.WriteGroups.OrderBy(g => g.SegmentIndex).Select(g => new SegmentProcessWriteGroupDto
                {
                    Id = g.Id,
                    SegmentIndex = g.SegmentIndex,
                    AddressType = g.AddressType,
                    BaseAddress = g.BaseAddress,
                    DbNumber = g.DbNumber,
                    StartByte = g.StartByte,
                    Bit = g.Bit,
                    DataType = g.DataType,
                    AddressRaw = g.AddressRaw,
                    SignalConfigId = g.SignalConfigId
                }).ToList(),
                Rows = lib.Rows.OrderBy(r => r.SortOrder).Select(r => new SegmentProcessRowDto
                {
                    Id = r.Id,
                    Enable = r.Enable,
                    SortOrder = r.SortOrder,
                    Priority = r.Priority,
                    Remark = r.Remark,
                    Conditions = r.Conditions.OrderBy(c => c.DisplayOrder).Select(c => new SegmentProcessConditionDto
                    {
                        SourceType = c.SourceType,
                        SourceKey = c.SourceKey,
                        SignalConfigId = c.SignalConfigId,
                        SourceSwitchSignalId = c.SourceSwitchSignalId,
                        SourceKeyRules = ConditionSourceSwitch.Deserialize(c.SourceKeyMap),
                        Operator = c.Operator,
                        ValueText = c.ValueText,
                        MinValue = c.MinValue,
                        MaxValue = c.MaxValue,
                        DisplayOrder = c.DisplayOrder
                    }).ToList(),
                    Cells = r.Cells.ToDictionary(
                        c =>
                        {
                            var colId = c.ColumnId != 0 ? c.ColumnId : (c.Column?.Id ?? 0);
                            return colClient.TryGetValue(colId, out var k) ? k : colId.ToString();
                        },
                        c => c.ValueText,
                        StringComparer.OrdinalIgnoreCase)
                }).ToList()
            };
        }

        private static SegmentProcessCollectResult Fail(string message, long? libraryId = null)
            => new() { Success = false, Message = message, LibraryId = libraryId };

        private static string? TrimOrNull(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
        private static string NormalizeCountMode(string? m) =>
            string.Equals(m, "FromSignal", StringComparison.OrdinalIgnoreCase) ? "FromSignal" : "Fixed";
        private static bool IsSiemens(string deviceType) =>
            string.Equals(deviceType, "SIEMENS_S7", StringComparison.OrdinalIgnoreCase);
        private static string DefaultAddressType(string deviceType) => IsSiemens(deviceType) ? "DB" : "R";
        private static string DefaultDataType(string deviceType) => IsSiemens(deviceType) ? "Real" : "REAL";
        private async Task<string> ResolveDeviceTypeAsync(string deviceName, CancellationToken ct)
        {
            var device = await _db.DeviceConfigs.AsNoTracking()
                .FirstOrDefaultAsync(d => d.DeviceName == deviceName, ct);
            var t = (device?.DeviceType ?? "FANUC").Trim().ToUpperInvariant();
            return string.IsNullOrEmpty(t) ? "FANUC" : t;
        }
        private static string NormalizeSourceType(string? t)
        {
            var raw = (t ?? "SegmentGap").Trim();
            if (raw.Equals("ProductAttribute", StringComparison.OrdinalIgnoreCase)) return "ProductAttribute";
            if (raw.Equals("WorkOrderAttribute", StringComparison.OrdinalIgnoreCase)) return "WorkOrderAttribute";
            if (raw.Equals("Signal", StringComparison.OrdinalIgnoreCase)) return "Signal";
            if (raw.Equals("Custom", StringComparison.OrdinalIgnoreCase)) return "Custom";
            if (raw.Equals("SegmentGap", StringComparison.OrdinalIgnoreCase)) return "SegmentGap";
            return "SegmentGap";
        }
        private static string NormalizeOperator(string? op)
        {
            var raw = (op ?? "Between").Trim();
            if (raw.Equals("Equals", StringComparison.OrdinalIgnoreCase) || raw == "=" || raw == "==") return "Equals";
            if (raw.Equals("Gt", StringComparison.OrdinalIgnoreCase) || raw == ">") return "Gt";
            if (raw.Equals("Gte", StringComparison.OrdinalIgnoreCase) || raw is ">=" or "≥") return "Gte";
            if (raw.Equals("Lt", StringComparison.OrdinalIgnoreCase) || raw == "<") return "Lt";
            if (raw.Equals("Lte", StringComparison.OrdinalIgnoreCase) || raw is "<=" or "≤") return "Lte";
            if (raw.Equals("Between", StringComparison.OrdinalIgnoreCase)) return "Between";
            return "Between";
        }
        private static string? SerializeGapIds(List<long>? ids) =>
            ids is { Count: > 0 } ? JsonSerializer.Serialize(ids.Where(x => x > 0).ToList(), JsonOpts) : null;
        private static List<long> ParseGapIds(string? json)
        {
            if (string.IsNullOrWhiteSpace(json)) return new();
            try { return JsonSerializer.Deserialize<List<long>>(json, JsonOpts)?.Where(x => x > 0).ToList() ?? new(); }
            catch { return new(); }
        }
    }
}
