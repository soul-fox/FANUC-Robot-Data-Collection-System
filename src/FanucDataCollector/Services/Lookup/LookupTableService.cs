using FanucDataCollector.Data;
using FanucDataCollector.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace FanucDataCollector.Services.Lookup
{
    public class LookupTableService : ILookupTableService
    {
        private readonly DeviceCollectionDbContext _db;
        private readonly ILogger<LookupTableService> _logger;

        public LookupTableService(DeviceCollectionDbContext db, ILogger<LookupTableService> logger)
        {
            _db = db;
            _logger = logger;
        }

        public async Task<List<LookupTableSummaryDto>> ListAsync(bool? enable = null, CancellationToken ct = default)
        {
            var q = _db.LookupTables.AsNoTracking().AsQueryable();
            if (enable.HasValue) q = q.Where(t => t.Enable == enable.Value);
            return await q.OrderBy(t => t.Name)
                .Select(t => new LookupTableSummaryDto
                {
                    Id = t.Id,
                    Name = t.Name,
                    Enable = t.Enable,
                    Description = t.Description,
                    ColumnCount = t.Columns.Count,
                    RowCount = t.Rows.Count,
                    FilterColumnCount = t.Columns.Count(c => c.IsFilter),
                    OutputColumnCount = t.Columns.Count(c => c.IsOutput),
                    UpdatedAt = t.UpdatedAt
                }).ToListAsync(ct);
        }

        public async Task<LookupTableDetailDto?> GetAsync(long id, CancellationToken ct = default)
        {
            var t = await LoadAsync(id, true, ct);
            return t == null ? null : ToDetail(t);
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
            return (await GetAsync(entity.Id, ct))!;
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
            return (await GetAsync(id, ct))!;
        }

        public async Task DeleteAsync(long id, CancellationToken ct = default)
        {
            var entity = await _db.LookupTables.FirstOrDefaultAsync(x => x.Id == id, ct)
                ?? throw new ArgumentException("中间表不存在");
            _db.LookupTables.Remove(entity);
            await _db.SaveChangesAsync(ct);
        }

        public async Task<LookupTableDetailDto> SaveGridAsync(long id, LookupTableGridRequest req, CancellationToken ct = default)
        {
            var table = await _db.LookupTables
                .Include(t => t.Columns)
                .Include(t => t.Rows).ThenInclude(r => r.Cells)
                .FirstOrDefaultAsync(t => t.Id == id, ct)
                ?? throw new ArgumentException("中间表不存在");

            var columns = req.Columns ?? new List<LookupColumnDto>();
            if (columns.Count == 0)
                throw new ArgumentException("请至少配置一列");

            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var c in columns)
            {
                var key = (c.ColumnKey ?? "").Trim();
                if (string.IsNullOrEmpty(key)) throw new ArgumentException("存在空的列键");
                if (!keys.Add(key)) throw new ArgumentException($"列键重复: {key}");
                if (!c.IsFilter && !c.IsOutput)
                    throw new ArgumentException($"列「{key}」请至少勾选筛选或输出其一");
            }

            // 重建列/行（配置量通常不大）
            _db.LookupTableCells.RemoveRange(table.Rows.SelectMany(r => r.Cells));
            _db.LookupTableRows.RemoveRange(table.Rows);
            _db.LookupTableColumns.RemoveRange(table.Columns);
            await _db.SaveChangesAsync(ct);

            var colEntities = new List<LookupTableColumn>();
            var clientToCol = new Dictionary<string, LookupTableColumn>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < columns.Count; i++)
            {
                var c = columns[i];
                var col = new LookupTableColumn
                {
                    TableId = id,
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
            _db.LookupTableColumns.AddRange(colEntities);
            await _db.SaveChangesAsync(ct);

            var rows = req.Rows ?? new List<LookupRowDto>();
            var rowEntities = new List<LookupTableRow>();
            for (var i = 0; i < rows.Count; i++)
            {
                var r = rows[i];
                var row = new LookupTableRow
                {
                    TableId = id,
                    Enable = r.Enable,
                    SortOrder = r.SortOrder > 0 ? r.SortOrder : i,
                    Remark = string.IsNullOrWhiteSpace(r.Remark) ? null : r.Remark.Trim()
                };
                foreach (var kv in r.Cells ?? new Dictionary<string, string>())
                {
                    if (!clientToCol.TryGetValue(kv.Key, out var col))
                        col = colEntities.FirstOrDefault(x => x.ColumnKey == kv.Key);
                    if (col == null) continue;
                    row.Cells.Add(new LookupTableCell
                    {
                        ColumnId = col.Id,
                        ValueText = kv.Value?.Trim() ?? ""
                    });
                }
                rowEntities.Add(row);
            }
            _db.LookupTableRows.AddRange(rowEntities);
            table.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            _logger.LogInformation("【中间表】保存表格 Table={Id} Cols={Cols} Rows={Rows}", id, colEntities.Count, rows.Count);
            return (await GetAsync(id, ct))!;
        }

        public async Task<LookupMatchResult> MatchUniqueAsync(
            long tableId, IReadOnlyDictionary<string, string> attributes, CancellationToken ct = default)
        {
            var table = await LoadAsync(tableId, true, ct);
            if (table == null)
                return Fail("中间表不存在", 0);
            if (!table.Enable)
                return Fail("中间表已禁用", 0);

            var filterCols = table.Columns.Where(c => c.IsFilter).OrderBy(c => c.DisplayOrder).ToList();
            if (filterCols.Count == 0)
                return Fail("中间表未配置筛选列", 0);

            var attrs = attributes ?? new Dictionary<string, string>();
            var hits = new List<LookupTableRow>();

            foreach (var row in table.Rows.Where(r => r.Enable).OrderBy(r => r.SortOrder).ThenBy(r => r.Id))
            {
                var cellByCol = row.Cells.ToDictionary(c => c.ColumnId, c => c.ValueText ?? "");
                var ok = true;
                foreach (var fc in filterCols)
                {
                    if (!attrs.TryGetValue(fc.ColumnKey, out var actual))
                        actual = "";
                    cellByCol.TryGetValue(fc.Id, out var expected);
                    expected ??= "";
                    if (!string.Equals(actual.Trim(), expected.Trim(), StringComparison.Ordinal))
                    {
                        ok = false;
                        break;
                    }
                }
                if (ok) hits.Add(row);
            }

            if (hits.Count == 0)
                return Fail("中间表未命中（0 条）", 0);
            if (hits.Count > 1)
                return Fail($"中间表命中不唯一（{hits.Count} 条），已跳过补全", hits.Count);

            var hit = hits[0];
            var outputs = new Dictionary<string, string>(StringComparer.Ordinal);
            var cellMap = hit.Cells.ToDictionary(c => c.ColumnId, c => c.ValueText ?? "");
            foreach (var oc in table.Columns.Where(c => c.IsOutput).OrderBy(c => c.DisplayOrder))
            {
                cellMap.TryGetValue(oc.Id, out var v);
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

        private async Task<LookupTable?> LoadAsync(long id, bool asNoTracking, CancellationToken ct)
        {
            IQueryable<LookupTable> q = _db.LookupTables
                .Include(t => t.Columns)
                .Include(t => t.Rows).ThenInclude(r => r.Cells);
            if (asNoTracking) q = q.AsNoTracking();
            return await q.FirstOrDefaultAsync(t => t.Id == id, ct);
        }

        private static LookupTableDetailDto ToDetail(LookupTable t)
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
                Rows = t.Rows.OrderBy(r => r.SortOrder).ThenBy(r => r.Id).Select(r =>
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
