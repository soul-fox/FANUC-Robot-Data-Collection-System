using FanucDataCollector.Data;
using FanucDataCollector.Data.Entities;
using FanucDataCollector.Services.Caching;
using Microsoft.EntityFrameworkCore;

namespace FanucDataCollector.Services.Lookup
{
    public class LookupTableService : ILookupTableService
    {
        private readonly DeviceCollectionDbContext _db;
        private readonly IProcessDataMatchCache _cache;
        private readonly ILogger<LookupTableService> _logger;

        public LookupTableService(
            DeviceCollectionDbContext db,
            IProcessDataMatchCache cache,
            ILogger<LookupTableService> logger)
        {
            _db = db;
            _cache = cache;
            _logger = logger;
        }

        public async Task<List<LookupTableSummaryDto>> ListAsync(bool? enable = null, CancellationToken ct = default)
        {
            var q = _db.LookupTables.AsNoTracking().AsQueryable();
            if (enable.HasValue) q = q.Where(t => t.Enable == enable.Value);

            var tables = await q.OrderBy(t => t.Name)
                .Select(t => new
                {
                    t.Id,
                    t.Name,
                    t.Enable,
                    t.Description,
                    t.UpdatedAt
                }).ToListAsync(ct);

            if (tables.Count == 0) return new List<LookupTableSummaryDto>();

            var ids = tables.Select(t => t.Id).ToList();
            var colStats = await _db.LookupTableColumns.AsNoTracking()
                .Where(c => ids.Contains(c.TableId))
                .GroupBy(c => c.TableId)
                .Select(g => new
                {
                    TableId = g.Key,
                    ColumnCount = g.Count(),
                    FilterColumnCount = g.Count(x => x.IsFilter),
                    OutputColumnCount = g.Count(x => x.IsOutput)
                }).ToListAsync(ct);
            var rowStats = await _db.LookupTableRows.AsNoTracking()
                .Where(r => ids.Contains(r.TableId))
                .GroupBy(r => r.TableId)
                .Select(g => new { TableId = g.Key, RowCount = g.Count() })
                .ToListAsync(ct);

            var colMap = colStats.ToDictionary(x => x.TableId);
            var rowMap = rowStats.ToDictionary(x => x.TableId);

            return tables.Select(t =>
            {
                colMap.TryGetValue(t.Id, out var cs);
                rowMap.TryGetValue(t.Id, out var rs);
                return new LookupTableSummaryDto
                {
                    Id = t.Id,
                    Name = t.Name,
                    Enable = t.Enable,
                    Description = t.Description,
                    ColumnCount = cs?.ColumnCount ?? 0,
                    RowCount = rs?.RowCount ?? 0,
                    FilterColumnCount = cs?.FilterColumnCount ?? 0,
                    OutputColumnCount = cs?.OutputColumnCount ?? 0,
                    UpdatedAt = t.UpdatedAt
                };
            }).ToList();
        }

        public async Task<LookupTableDetailDto?> GetAsync(long id, bool includeRows = false, CancellationToken ct = default)
        {
            var t = await _db.LookupTables.AsNoTracking()
                .Include(x => x.Columns)
                .FirstOrDefaultAsync(x => x.Id == id, ct);
            if (t == null) return null;

            if (!includeRows)
                return ToDetail(t, Array.Empty<LookupTableRow>());

            var rows = await _db.LookupTableRows.AsNoTracking()
                .Where(r => r.TableId == id)
                .OrderBy(r => r.SortOrder).ThenBy(r => r.Id)
                .Include(r => r.Cells)
                .ToListAsync(ct);
            return ToDetail(t, rows);
        }

        public async Task<LookupTableRowsPageDto> ListRowsAsync(
            long id, int skip, int take, bool includeTotal = true, CancellationToken ct = default)
        {
            skip = Math.Max(0, skip);
            // 允许一次最多 500（配置页「加载全部」上限），常规分页仍用 30
            take = Math.Clamp(take <= 0 ? 30 : take, 1, 500);

            var cols = await _db.LookupTableColumns.AsNoTracking()
                .Where(c => c.TableId == id)
                .OrderBy(c => c.DisplayOrder).ThenBy(c => c.Id)
                .ToListAsync(ct);
            var colClient = cols.ToDictionary(c => c.Id, c => $"c{c.Id}");

            var rowMeta = await _db.LookupTableRows.AsNoTracking()
                .Where(r => r.TableId == id)
                .OrderBy(r => r.SortOrder).ThenBy(r => r.Id)
                .Skip(skip).Take(take)
                .Select(r => new { r.Id, r.Enable, r.SortOrder, r.Remark })
                .ToListAsync(ct);

            var total = 0;
            if (includeTotal)
            {
                total = skip == 0 && rowMeta.Count < take
                    ? rowMeta.Count
                    : await _db.LookupTableRows.AsNoTracking().CountAsync(r => r.TableId == id, ct);
            }

            var ids = rowMeta.Select(r => r.Id).ToList();
            var cellMap = new Dictionary<long, List<(long ColumnId, string ValueText)>>();
            if (ids.Count > 0)
            {
                var cells = await _db.LookupTableCells.AsNoTracking()
                    .Where(c => ids.Contains(c.RowId))
                    .Select(c => new { c.RowId, c.ColumnId, c.ValueText })
                    .ToListAsync(ct);
                foreach (var c in cells)
                {
                    if (!cellMap.TryGetValue(c.RowId, out var list))
                        cellMap[c.RowId] = list = new List<(long, string)>();
                    list.Add((c.ColumnId, c.ValueText ?? ""));
                }
            }

            return new LookupTableRowsPageDto
            {
                TableId = id,
                Total = total,
                Skip = skip,
                Take = take,
                Rows = rowMeta.Select(r =>
                {
                    var cells = new Dictionary<string, string>(StringComparer.Ordinal);
                    if (cellMap.TryGetValue(r.Id, out var list))
                    {
                        foreach (var cell in list)
                        {
                            if (colClient.TryGetValue(cell.ColumnId, out var ck))
                                cells[ck] = cell.ValueText;
                        }
                    }
                    return new LookupRowDto
                    {
                        Id = r.Id,
                        Enable = r.Enable,
                        SortOrder = r.SortOrder,
                        Remark = r.Remark,
                        Cells = cells,
                        ClientKey = $"r{r.Id}"
                    };
                }).ToList()
            };
        }

        public async Task<LookupTableDetailDto> CreateAsync(LookupTableCreateRequest req, CancellationToken ct = default)
        {
            var name = (req.Name ?? "").Trim();
            if (string.IsNullOrEmpty(name)) throw new ArgumentException("名称不能为空");
            if (await _db.LookupTables.AnyAsync(x => x.Name == name, ct))
                throw new ArgumentException($"中间表名称已存在: {name}");

            var entity = new LookupTable
            {
                Name = name,
                Enable = req.Enable,
                Description = string.IsNullOrWhiteSpace(req.Description) ? null : req.Description.Trim(),
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            };
            _db.LookupTables.Add(entity);
            await _db.SaveChangesAsync(ct);
            return (await GetAsync(entity.Id, includeRows: false, ct))!;
        }

        public async Task<LookupTableDetailDto> UpdateMetaAsync(long id, LookupTableMetaRequest req, CancellationToken ct = default)
        {
            var entity = await _db.LookupTables.FirstOrDefaultAsync(x => x.Id == id, ct)
                ?? throw new ArgumentException("中间表不存在");
            var name = (req.Name ?? "").Trim();
            if (string.IsNullOrEmpty(name)) throw new ArgumentException("名称不能为空");
            if (await _db.LookupTables.AnyAsync(x => x.Name == name && x.Id != id, ct))
                throw new ArgumentException($"中间表名称已存在: {name}");

            entity.Name = name;
            entity.Enable = req.Enable;
            entity.Description = string.IsNullOrWhiteSpace(req.Description) ? null : req.Description.Trim();
            entity.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            _cache.InvalidateLookupTable(id);
            return (await GetAsync(id, includeRows: false, ct))!;
        }

        public async Task DeleteAsync(long id, CancellationToken ct = default)
        {
            var entity = await _db.LookupTables.FirstOrDefaultAsync(x => x.Id == id, ct)
                ?? throw new ArgumentException("中间表不存在");
            _db.LookupTables.Remove(entity);
            await _db.SaveChangesAsync(ct);
            _cache.InvalidateLookupTable(id);
        }

        public async Task<int> ClearAllRowsAsync(long id, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            var writeCt = CancellationToken.None;
            _db.Database.SetCommandTimeout(TimeSpan.FromMinutes(5));

            var table = await _db.LookupTables.FirstOrDefaultAsync(t => t.Id == id, writeCt)
                ?? throw new ArgumentException("中间表不存在");

            var deleted = await _db.LookupTableRows.CountAsync(r => r.TableId == id, writeCt);
            if (deleted == 0) return 0;

            var strategy = _db.Database.CreateExecutionStrategy();
            await strategy.ExecuteAsync(async () =>
            {
                await using var tx = await _db.Database.BeginTransactionAsync(writeCt);
                await _db.LookupTableCells.Where(c => c.Row!.TableId == id).ExecuteDeleteAsync(writeCt);
                await _db.LookupTableRows.Where(r => r.TableId == id).ExecuteDeleteAsync(writeCt);
                table.UpdatedAt = DateTime.UtcNow;
                await _db.SaveChangesAsync(writeCt);
                await tx.CommitAsync(writeCt);
            });

            _cache.InvalidateLookupTable(id);
            _logger.LogInformation("【中间表】ClearAllRows Table={Id} Deleted={Deleted}", id, deleted);
            return deleted;
        }

        public async Task<LookupTableDetailDto> SaveGridAsync(long id, LookupTableGridRequest req, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            var writeCt = CancellationToken.None;
            _db.Database.SetCommandTimeout(TimeSpan.FromMinutes(5));

            if (!await _db.LookupTables.AsNoTracking().AnyAsync(t => t.Id == id, writeCt))
                throw new ArgumentException("中间表不存在");

            var columns = req.Columns ?? new List<LookupColumnDto>();
            if (columns.Count == 0)
                throw new ArgumentException("请至少配置一列");
            ValidateColumns(columns);

            var strategy = _db.Database.CreateExecutionStrategy();
            await strategy.ExecuteAsync(async () =>
            {
                await using var tx = await _db.Database.BeginTransactionAsync(writeCt);
                await _db.LookupTableCells.Where(c => c.Row!.TableId == id).ExecuteDeleteAsync(writeCt);
                await _db.LookupTableRows.Where(r => r.TableId == id).ExecuteDeleteAsync(writeCt);
                await _db.LookupTableColumns.Where(c => c.TableId == id).ExecuteDeleteAsync(writeCt);
                _db.ChangeTracker.Clear();

                var table = await _db.LookupTables.FirstAsync(t => t.Id == id, writeCt);
                var (colEntities, clientToCol) = BuildColumns(id, columns);
                _db.LookupTableColumns.AddRange(colEntities);
                await _db.SaveChangesAsync(writeCt);

                var rows = req.Rows ?? new List<LookupRowDto>();
                const int batchSize = 80;
                var batch = 0;
                foreach (var r in rows)
                {
                    var row = new LookupTableRow
                    {
                        TableId = id,
                        Enable = r.Enable,
                        SortOrder = r.SortOrder > 0 ? r.SortOrder : batch,
                        Remark = string.IsNullOrWhiteSpace(r.Remark) ? null : r.Remark.Trim()
                    };
                    foreach (var kv in r.Cells ?? new Dictionary<string, string>())
                    {
                        if (!TryResolveColumn(clientToCol, colEntities, kv.Key, out var col)) continue;
                        var text = kv.Value?.Trim() ?? "";
                        if (text.Length == 0) continue;
                        row.Cells.Add(new LookupTableCell { Column = col, ValueText = text });
                    }
                    _db.LookupTableRows.Add(row);
                    batch++;
                    if (batch % batchSize == 0)
                        await _db.SaveChangesAsync(writeCt);
                }

                table.UpdatedAt = DateTime.UtcNow;
                await _db.SaveChangesAsync(writeCt);
                await tx.CommitAsync(writeCt);
            });

            _cache.InvalidateLookupTable(id);
            _logger.LogInformation("【中间表】SaveGrid Table={Id} Cols={Cols} Rows={Rows}",
                id, columns.Count, req.Rows?.Count ?? 0);
            return (await GetAsync(id, includeRows: false, ct))!;
        }

        public async Task<LookupTableDetailDto> SaveColumnsAsync(long id, LookupTableGridRequest req, CancellationToken ct = default)
        {
            var writeCt = CancellationToken.None;
            _db.Database.SetCommandTimeout(TimeSpan.FromMinutes(2));

            var table = await _db.LookupTables.FirstOrDefaultAsync(x => x.Id == id, writeCt)
                ?? throw new ArgumentException("中间表不存在");

            var columns = req.Columns ?? new List<LookupColumnDto>();
            if (columns.Count == 0)
                throw new ArgumentException("请至少配置一列");
            ValidateColumns(columns);

            var existing = await _db.LookupTableColumns.Where(c => c.TableId == id).ToListAsync(writeCt);
            var byId = existing.ToDictionary(c => c.Id);
            var byKey = new Dictionary<string, LookupTableColumn>(StringComparer.Ordinal);
            foreach (var c in existing) byKey[c.ColumnKey] = c;

            var kept = new HashSet<LookupTableColumn>();
            var order = 0;
            foreach (var c in columns.OrderBy(x => x.DisplayOrder))
            {
                var key = c.ColumnKey.Trim();
                LookupTableColumn? entity = null;
                if (c.Id is > 0 && byId.TryGetValue(c.Id.Value, out var byIdHit))
                    entity = byIdHit;
                else if (byKey.TryGetValue(key, out var byKeyHit))
                    entity = byKeyHit;

                if (entity == null)
                {
                    entity = new LookupTableColumn { TableId = id };
                    _db.LookupTableColumns.Add(entity);
                }

                entity.ColumnKey = key;
                entity.ColumnName = string.IsNullOrWhiteSpace(c.ColumnName) ? null : c.ColumnName.Trim();
                entity.IsFilter = c.IsFilter;
                entity.IsOutput = c.IsOutput;
                entity.DisplayOrder = c.DisplayOrder > 0 ? c.DisplayOrder : order;
                byKey[entity.ColumnKey] = entity;
                kept.Add(entity);
                order++;
            }

            var orphans = existing.Where(c => !kept.Contains(c)).ToList();
            if (orphans.Count > 0)
            {
                var orphanIds = orphans.Select(c => c.Id).ToList();
                await _db.LookupTableCells.Where(cell => orphanIds.Contains(cell.ColumnId)).ExecuteDeleteAsync(writeCt);
                _db.LookupTableColumns.RemoveRange(orphans);
            }

            table.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(writeCt);
            _cache.InvalidateLookupTable(id);
            return (await GetAsync(id, includeRows: false, ct))!;
        }

        public async Task<LookupTableDetailDto> AppendGridAsync(long id, LookupTableGridRequest req, CancellationToken ct = default)
        {
            var writeCt = CancellationToken.None;
            _db.Database.SetCommandTimeout(TimeSpan.FromMinutes(5));

            var table = await _db.LookupTables.FirstOrDefaultAsync(x => x.Id == id, writeCt)
                ?? throw new ArgumentException("中间表不存在");

            var existingCols = await _db.LookupTableColumns
                .Where(c => c.TableId == id)
                .OrderBy(c => c.DisplayOrder)
                .ToListAsync(writeCt);
            var byKey = new Dictionary<string, LookupTableColumn>(StringComparer.Ordinal);
            foreach (var c in existingCols) byKey[c.ColumnKey] = c;

            // 追加时允许带新列（按 key upsert）
            var reqCols = req.Columns ?? new List<LookupColumnDto>();
            if (reqCols.Count > 0)
            {
                ValidateColumns(reqCols);
                var order = existingCols.Count == 0 ? 0 : existingCols.Max(c => c.DisplayOrder) + 1;
                foreach (var c in reqCols.OrderBy(x => x.DisplayOrder))
                {
                    var key = c.ColumnKey.Trim();
                    if (byKey.TryGetValue(key, out var exist))
                    {
                        if (c.IsFilter) exist.IsFilter = true;
                        if (c.IsOutput) exist.IsOutput = true;
                        if (!string.IsNullOrWhiteSpace(c.ColumnName))
                            exist.ColumnName = c.ColumnName.Trim();
                        continue;
                    }
                    var entity = new LookupTableColumn
                    {
                        TableId = id,
                        ColumnKey = key,
                        ColumnName = string.IsNullOrWhiteSpace(c.ColumnName) ? null : c.ColumnName.Trim(),
                        IsFilter = c.IsFilter,
                        IsOutput = c.IsOutput,
                        DisplayOrder = c.DisplayOrder > 0 ? c.DisplayOrder : order++
                    };
                    _db.LookupTableColumns.Add(entity);
                    byKey[key] = entity;
                    existingCols.Add(entity);
                }
                await _db.SaveChangesAsync(writeCt);
            }

            var clientToCol = new Dictionary<string, LookupTableColumn>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < existingCols.Count; i++)
            {
                var c = existingCols[i];
                clientToCol[$"c{c.Id}"] = c;
                clientToCol[c.Id.ToString()] = c;
                clientToCol[c.ColumnKey] = c;
            }
            foreach (var c in reqCols)
            {
                if (string.IsNullOrWhiteSpace(c.ColumnKey)) continue;
                if (!byKey.TryGetValue(c.ColumnKey.Trim(), out var col)) continue;
                if (!string.IsNullOrWhiteSpace(c.ClientKey)) clientToCol[c.ClientKey!] = col;
            }

            var startOrder = existingCols.Count == 0
                ? 0
                : await _db.LookupTableRows.Where(r => r.TableId == id).Select(r => (int?)r.SortOrder).MaxAsync(writeCt) ?? -1;
            startOrder++;

            const int batchSize = 80;
            var n = 0;
            foreach (var r in req.Rows ?? new List<LookupRowDto>())
            {
                var row = new LookupTableRow
                {
                    TableId = id,
                    Enable = r.Enable,
                    SortOrder = r.SortOrder > 0 ? r.SortOrder : startOrder + n,
                    Remark = string.IsNullOrWhiteSpace(r.Remark) ? null : r.Remark.Trim()
                };
                foreach (var kv in r.Cells ?? new Dictionary<string, string>())
                {
                    if (!TryResolveColumn(clientToCol, existingCols, kv.Key, out var col)) continue;
                    var text = kv.Value?.Trim() ?? "";
                    if (text.Length == 0) continue;
                    row.Cells.Add(new LookupTableCell { Column = col, ValueText = text });
                }
                _db.LookupTableRows.Add(row);
                n++;
                if (n % batchSize == 0)
                    await _db.SaveChangesAsync(writeCt);
            }

            table.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(writeCt);
            _cache.InvalidateLookupTable(id);
            return (await GetAsync(id, includeRows: false, ct))!;
        }

        public async Task<LookupMatchResult> MatchUniqueAsync(
            long tableId, IReadOnlyDictionary<string, string> attributes, CancellationToken ct = default)
        {
            if (_cache.TryGetLookupTable(tableId, out var cached) && cached != null)
                return MatchUniqueOnSnapshot(cached, attributes);

            // 冷路径：SQL JOIN 收窄候选，再校验；随后写入快照供后续命中
            var result = await MatchUniqueFromDbAsync(tableId, attributes, ct);
            var snap = await BuildLookupSnapshotAsync(tableId, ct);
            if (snap.Id != 0)
                _cache.SetLookupTable(tableId, snap);
            return result;
        }

        private static LookupMatchResult MatchUniqueOnSnapshot(
            LookupTableMatchSnapshot snap, IReadOnlyDictionary<string, string> attributes)
        {
            if (!snap.Enable)
                return Fail("中间表已禁用", 0);

            var filterCols = snap.Columns.Where(c => c.IsFilter).OrderBy(c => c.DisplayOrder).ToList();
            if (filterCols.Count == 0)
                return Fail("中间表未配置筛选列", 0);

            var attrs = attributes ?? new Dictionary<string, string>();
            var firstFilter = filterCols[0];
            attrs.TryGetValue(firstFilter.ColumnKey, out var firstVal);
            firstVal = (firstVal ?? "").Trim();

            IEnumerable<LookupRowSnap> candidates = snap.Rows.Where(r => r.Enable);
            if (firstVal.Length > 0)
            {
                candidates = candidates.Where(r =>
                {
                    r.CellsByColumnId.TryGetValue(firstFilter.Id, out var expected);
                    return string.Equals((expected ?? "").Trim(), firstVal, StringComparison.Ordinal);
                });
            }

            var hits = new List<LookupRowSnap>();
            foreach (var row in candidates.OrderBy(r => r.SortOrder).ThenBy(r => r.Id))
            {
                var ok = true;
                foreach (var fc in filterCols)
                {
                    if (!attrs.TryGetValue(fc.ColumnKey, out var actual))
                        actual = "";
                    row.CellsByColumnId.TryGetValue(fc.Id, out var expected);
                    expected ??= "";
                    if (!string.Equals(actual.Trim(), expected.Trim(), StringComparison.Ordinal))
                    {
                        ok = false;
                        break;
                    }
                }
                if (ok) hits.Add(row);
                if (hits.Count > 1) break;
            }

            if (hits.Count == 0)
                return Fail("中间表未命中（0 条）", 0);
            if (hits.Count > 1)
                return Fail($"中间表命中不唯一（>1 条），已跳过补全", hits.Count);

            var hit = hits[0];
            var outputs = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var oc in snap.Columns.Where(c => c.IsOutput).OrderBy(c => c.DisplayOrder))
            {
                hit.CellsByColumnId.TryGetValue(oc.Id, out var v);
                outputs[oc.ColumnKey] = v ?? "";
            }

            return new LookupMatchResult
            {
                Success = true,
                Message = $"唯一命中行#{hit.Id}，输出 {outputs.Count} 项",
                HitCount = 1,
                RowId = hit.Id,
                Outputs = outputs
            };
        }

        private async Task<LookupMatchResult> MatchUniqueFromDbAsync(
            long tableId, IReadOnlyDictionary<string, string> attributes, CancellationToken ct)
        {
            var t = await _db.LookupTables.AsNoTracking().FirstOrDefaultAsync(x => x.Id == tableId, ct);
            if (t == null) return Fail("中间表不存在", 0);
            if (!t.Enable) return Fail("中间表已禁用", 0);

            var cols = await _db.LookupTableColumns.AsNoTracking()
                .Where(c => c.TableId == tableId)
                .OrderBy(c => c.DisplayOrder).ThenBy(c => c.Id)
                .ToListAsync(ct);
            var filterCols = cols.Where(c => c.IsFilter).ToList();
            if (filterCols.Count == 0)
                return Fail("中间表未配置筛选列", 0);

            var attrs = attributes ?? new Dictionary<string, string>();
            var first = filterCols[0];
            attrs.TryGetValue(first.ColumnKey, out var firstVal);
            firstVal = (firstVal ?? "").Trim();

            List<long> candidateIds;
            if (firstVal.Length > 0)
            {
                candidateIds = await (
                    from cell in _db.LookupTableCells.AsNoTracking()
                    join row in _db.LookupTableRows.AsNoTracking() on cell.RowId equals row.Id
                    where row.TableId == tableId && row.Enable
                          && cell.ColumnId == first.Id
                          && cell.ValueText == firstVal
                    orderby row.SortOrder, row.Id
                    select row.Id
                ).Take(20).ToListAsync(ct);
            }
            else
            {
                candidateIds = await _db.LookupTableRows.AsNoTracking()
                    .Where(r => r.TableId == tableId && r.Enable)
                    .OrderBy(r => r.SortOrder).ThenBy(r => r.Id)
                    .Select(r => r.Id)
                    .Take(20)
                    .ToListAsync(ct);
            }

            if (candidateIds.Count == 0)
                return Fail("中间表未命中（0 条）", 0);

            var cells = await _db.LookupTableCells.AsNoTracking()
                .Where(c => candidateIds.Contains(c.RowId))
                .Select(c => new { c.RowId, c.ColumnId, c.ValueText })
                .ToListAsync(ct);
            var byRow = cells.GroupBy(c => c.RowId)
                .ToDictionary(g => g.Key, g => g.ToDictionary(x => x.ColumnId, x => x.ValueText ?? ""));

            var hits = new List<long>();
            foreach (var rowId in candidateIds)
            {
                if (!byRow.TryGetValue(rowId, out var cellMap))
                    cellMap = new Dictionary<long, string>();
                var ok = true;
                foreach (var fc in filterCols)
                {
                    attrs.TryGetValue(fc.ColumnKey, out var actual);
                    actual ??= "";
                    cellMap.TryGetValue(fc.Id, out var expected);
                    expected ??= "";
                    if (!string.Equals(actual.Trim(), expected.Trim(), StringComparison.Ordinal))
                    {
                        ok = false;
                        break;
                    }
                }
                if (ok) hits.Add(rowId);
                if (hits.Count > 1) break;
            }

            if (hits.Count == 0)
                return Fail("中间表未命中（0 条）", 0);
            if (hits.Count > 1)
                return Fail("中间表命中不唯一（>1 条），已跳过补全", hits.Count);

            var hitId = hits[0];
            byRow.TryGetValue(hitId, out var hitCells);
            hitCells ??= new Dictionary<long, string>();
            var outputs = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var oc in cols.Where(c => c.IsOutput).OrderBy(c => c.DisplayOrder))
            {
                hitCells.TryGetValue(oc.Id, out var v);
                outputs[oc.ColumnKey] = v ?? "";
            }

            return new LookupMatchResult
            {
                Success = true,
                Message = $"唯一命中行#{hitId}，输出 {outputs.Count} 项",
                HitCount = 1,
                RowId = hitId,
                Outputs = outputs
            };
        }

        private async Task<LookupTableMatchSnapshot> BuildLookupSnapshotAsync(long tableId, CancellationToken ct)
        {
            var t = await _db.LookupTables.AsNoTracking().FirstOrDefaultAsync(x => x.Id == tableId, ct);
            if (t == null) return new LookupTableMatchSnapshot();

            var cols = await _db.LookupTableColumns.AsNoTracking()
                .Where(c => c.TableId == tableId)
                .OrderBy(c => c.DisplayOrder).ThenBy(c => c.Id)
                .ToListAsync(ct);
            var rows = await _db.LookupTableRows.AsNoTracking()
                .Where(r => r.TableId == tableId)
                .OrderBy(r => r.SortOrder).ThenBy(r => r.Id)
                .Select(r => new { r.Id, r.Enable, r.SortOrder })
                .ToListAsync(ct);
            var rowIds = rows.Select(r => r.Id).ToList();
            var cells = rowIds.Count == 0
                ? new List<(long RowId, long ColumnId, string ValueText)>()
                : (await _db.LookupTableCells.AsNoTracking()
                    .Where(c => rowIds.Contains(c.RowId))
                    .Select(c => new { c.RowId, c.ColumnId, c.ValueText })
                    .ToListAsync(ct))
                .Select(c => (RowId: c.RowId, ColumnId: c.ColumnId, ValueText: c.ValueText ?? "")).ToList();

            var cellMap = new Dictionary<long, Dictionary<long, string>>();
            foreach (var c in cells)
            {
                if (!cellMap.TryGetValue(c.RowId, out var d))
                    cellMap[c.RowId] = d = new Dictionary<long, string>();
                d[c.ColumnId] = c.ValueText;
            }

            return new LookupTableMatchSnapshot
            {
                Id = t.Id,
                Name = t.Name,
                Enable = t.Enable,
                BuiltAtUtc = DateTime.UtcNow,
                Columns = cols.Select(c => new LookupColumnSnap
                {
                    Id = c.Id,
                    ColumnKey = c.ColumnKey,
                    ColumnName = c.ColumnName,
                    IsFilter = c.IsFilter,
                    IsOutput = c.IsOutput,
                    DisplayOrder = c.DisplayOrder
                }).ToList(),
                Rows = rows.Select(r => new LookupRowSnap
                {
                    Id = r.Id,
                    Enable = r.Enable,
                    SortOrder = r.SortOrder,
                    CellsByColumnId = cellMap.TryGetValue(r.Id, out var d) ? d : new Dictionary<long, string>()
                }).ToList()
            };
        }

        private static void ValidateColumns(List<LookupColumnDto> columns)
        {
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var c in columns)
            {
                var key = (c.ColumnKey ?? "").Trim();
                if (string.IsNullOrEmpty(key)) throw new ArgumentException("存在空的列键");
                if (!keys.Add(key)) throw new ArgumentException($"列键重复: {key}");
                if (!c.IsFilter && !c.IsOutput)
                    throw new ArgumentException($"列「{key}」请至少勾选筛选或输出其一");
            }
        }

        private static (List<LookupTableColumn> Entities, Dictionary<string, LookupTableColumn> ClientMap)
            BuildColumns(long tableId, List<LookupColumnDto> columns)
        {
            var colEntities = new List<LookupTableColumn>();
            var clientToCol = new Dictionary<string, LookupTableColumn>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < columns.Count; i++)
            {
                var c = columns[i];
                var col = new LookupTableColumn
                {
                    TableId = tableId,
                    ColumnKey = c.ColumnKey.Trim(),
                    ColumnName = string.IsNullOrWhiteSpace(c.ColumnName) ? null : c.ColumnName.Trim(),
                    IsFilter = c.IsFilter,
                    IsOutput = c.IsOutput,
                    DisplayOrder = c.DisplayOrder > 0 ? c.DisplayOrder : i
                };
                colEntities.Add(col);
                var ck = string.IsNullOrWhiteSpace(c.ClientKey) ? $"col-{i}" : c.ClientKey!;
                clientToCol[ck] = col;
                if (c.Id is > 0) clientToCol[c.Id.Value.ToString()] = col;
                clientToCol[col.ColumnKey] = col;
            }
            return (colEntities, clientToCol);
        }

        private static bool TryResolveColumn(
            Dictionary<string, LookupTableColumn> clientToCol,
            List<LookupTableColumn> colEntities,
            string key,
            out LookupTableColumn col)
        {
            if (clientToCol.TryGetValue(key, out col!)) return true;
            col = colEntities.FirstOrDefault(x => x.ColumnKey == key)!;
            return col != null;
        }

        private static LookupTableDetailDto ToDetail(LookupTable t, IEnumerable<LookupTableRow> rows)
        {
            var cols = t.Columns.OrderBy(c => c.DisplayOrder).ThenBy(c => c.Id).ToList();
            var colClient = cols.ToDictionary(c => c.Id, c => $"c{c.Id}");
            return new LookupTableDetailDto
            {
                Id = t.Id,
                Name = t.Name,
                Enable = t.Enable,
                Description = t.Description,
                Columns = cols.Select(c => new LookupColumnDto
                {
                    Id = c.Id,
                    ColumnKey = c.ColumnKey,
                    ColumnName = c.ColumnName,
                    IsFilter = c.IsFilter,
                    IsOutput = c.IsOutput,
                    DisplayOrder = c.DisplayOrder,
                    ClientKey = colClient[c.Id]
                }).ToList(),
                Rows = rows.OrderBy(r => r.SortOrder).ThenBy(r => r.Id).Select(r =>
                {
                    var cells = new Dictionary<string, string>(StringComparer.Ordinal);
                    foreach (var cell in r.Cells)
                    {
                        if (colClient.TryGetValue(cell.ColumnId, out var ck))
                            cells[ck] = cell.ValueText ?? "";
                    }
                    return new LookupRowDto
                    {
                        Id = r.Id,
                        Enable = r.Enable,
                        SortOrder = r.SortOrder,
                        Remark = r.Remark,
                        Cells = cells,
                        ClientKey = $"r{r.Id}"
                    };
                }).ToList()
            };
        }

        private static LookupMatchResult Fail(string msg, int hitCount) => new()
        {
            Success = false,
            Message = msg,
            HitCount = hitCount
        };
    }
}
