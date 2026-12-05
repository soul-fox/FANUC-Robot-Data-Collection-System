using FanucDataCollector.Data;
using Microsoft.EntityFrameworkCore;

namespace FanucDataCollector.Services.Common
{
    public interface IMySqlAutoIncrementReseedService
    {
        /// <summary>
        /// 按当前 MAX(id)+1 重置指定表 AUTO_INCREMENT（空表则为 1）。
        /// 表名仅允许白名单，防止 SQL 注入。
        /// </summary>
        Task<IReadOnlyList<AutoIncrementReseedItem>> ReseedAsync(
            IReadOnlyList<string> tableNames,
            CancellationToken ct = default);
    }

    public class AutoIncrementReseedItem
    {
        public string TableName { get; set; } = string.Empty;
        public long MaxId { get; set; }
        public long NextAutoIncrement { get; set; }
    }

    public class MySqlAutoIncrementReseedService : IMySqlAutoIncrementReseedService
    {
        private static readonly HashSet<string> AllowedTables = new(StringComparer.OrdinalIgnoreCase)
        {
            "process_sheets",
            "process_sheet_columns",
            "process_sheet_rows",
            "process_sheet_row_conditions",
            "process_sheet_cells",
            "segment_process_libraries",
            "segment_process_columns",
            "segment_process_write_groups",
            "segment_process_rows",
            "segment_process_row_conditions",
            "segment_process_cells",
            "segment_process_sessions",
            "lookup_tables",
            "lookup_table_columns",
            "lookup_table_rows",
            "lookup_table_cells",
            "signal_fanucconfigs",
            "signal_siemens_configs"
        };

        private readonly DeviceCollectionDbContext _db;
        private readonly ILogger<MySqlAutoIncrementReseedService> _logger;

        public MySqlAutoIncrementReseedService(
            DeviceCollectionDbContext db,
            ILogger<MySqlAutoIncrementReseedService> logger)
        {
            _db = db;
            _logger = logger;
        }

        public async Task<IReadOnlyList<AutoIncrementReseedItem>> ReseedAsync(
            IReadOnlyList<string> tableNames,
            CancellationToken ct = default)
        {
            if (tableNames == null || tableNames.Count == 0)
                throw new ArgumentException("表名列表不能为空");

            var results = new List<AutoIncrementReseedItem>();
            var conn = _db.Database.GetDbConnection();
            if (conn.State != System.Data.ConnectionState.Open)
                await conn.OpenAsync(ct);

            foreach (var raw in tableNames)
            {
                var table = (raw ?? string.Empty).Trim();
                if (string.IsNullOrEmpty(table) || !AllowedTables.Contains(table))
                    throw new InvalidOperationException($"不允许重置表「{table}」的自增序号");

                long maxId;
                await using (var maxCmd = conn.CreateCommand())
                {
                    maxCmd.CommandText = $"SELECT IFNULL(MAX(`id`), 0) FROM `{table}`";
                    var scalar = await maxCmd.ExecuteScalarAsync(ct);
                    maxId = Convert.ToInt64(scalar ?? 0L);
                }

                var next = maxId <= 0 ? 1L : maxId + 1L;
                // table 已白名单校验；next 为数值
#pragma warning disable EF1002
                await _db.Database.ExecuteSqlRawAsync(
                    $"ALTER TABLE `{table}` AUTO_INCREMENT = {next}",
                    ct);
#pragma warning restore EF1002

                _logger.LogInformation(
                    "已重置表 {Table} AUTO_INCREMENT → {Next} (MAX(id)={Max})",
                    table, next, maxId);

                results.Add(new AutoIncrementReseedItem
                {
                    TableName = table,
                    MaxId = maxId,
                    NextAutoIncrement = next
                });
            }

            return results;
        }
    }

    public static class ConfigTableIdentityGroups
    {
        public static readonly string[] ProcessSheet =
        {
            "process_sheets",
            "process_sheet_columns",
            "process_sheet_rows",
            "process_sheet_row_conditions",
            "process_sheet_cells"
        };

        public static readonly string[] SegmentProcess =
        {
            "segment_process_libraries",
            "segment_process_columns",
            "segment_process_write_groups",
            "segment_process_rows",
            "segment_process_row_conditions",
            "segment_process_cells",
            "segment_process_sessions"
        };

        public static readonly string[] LookupTable =
        {
            "lookup_tables",
            "lookup_table_columns",
            "lookup_table_rows",
            "lookup_table_cells"
        };

        public static readonly string[] SignalFanuc = { "signal_fanucconfigs" };

        public static readonly string[] SignalSiemens = { "signal_siemens_configs" };
    }
}
