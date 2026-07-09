using FanucDataCollector.Data;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using FanucDataCollector.Services.Session;

namespace FanucDataCollector.Services.Product
{
    public class ProductBindingService : IProductBindingServics
    {
        private readonly DeviceCollectionDbContext _dbContext;
        private readonly ILogger<ProductBindingService> _logger;
        private readonly IActiveSessionStore? IActiveSessionStore;

        public ProductBindingService(
            DeviceCollectionDbContext dbContext,
            ILogger<ProductBindingService> logger,
            IActiveSessionStore activeSessionStore)
        {
            _dbContext = dbContext;
            _logger = logger;
            IActiveSessionStore = activeSessionStore;
        }

        public async Task<bool> BindProductToSessionAsync(string sessionId, long productId, string source = "Manual")
        {
            var session = await _dbContext.ProductionCycleSessions
                .FirstOrDefaultAsync(s => s.SessionId == sessionId);

            if (session == null)
            {
                _logger.LogWarning("尝试绑定产品失败：SessionId={SessionId} 不存在", sessionId);
                return false;
            }

            session.ProductId = productId;
            await _dbContext.SaveChangesAsync();

            _logger.LogInformation("【产品绑定到主会话】SessionId={SessionId}, ProductId={ProductId}, 来源={Source}",
                sessionId, productId, source);

            return true;
        }

        public async Task<bool> BindProductToRecordingWindowAsync(long snapshotId, long productId, string source = "Manual")
        {
            var snapshot = await _dbContext.EventSnapshots.FindAsync(snapshotId);
            if (snapshot == null)
            {
                _logger.LogWarning("尝试绑定产品失败：SnapshotId={SnapshotId} 不存在", snapshotId);
                return false;
            }

            snapshot.ProductId = productId;
            await _dbContext.SaveChangesAsync();

            _logger.LogInformation("【产品绑定到RecordingWindow】SnapshotId={SnapshotId}, ProductId={ProductId}, 来源={Source}",
                snapshotId, productId, source);

            return true;
        }

        public async Task<long?> GetCurrentProductIdByDeviceAsync(string deviceName)
        {
            // 1. 优先从内存活跃会话中获取（性能更好）
            var activeSession = IActiveSessionStore?.GetActiveSession(deviceName);
            if (activeSession != null)
            {
                // 这里需要扩展 ProcessSession 支持 ProductId，或者从数据库补查
                // 临时方案：直接从数据库查最新产品（更可靠）
            }

            // 2. 回退到数据库查询
            var session = await _dbContext.ProductionCycleSessions
                .Where(s => s.DeviceName == deviceName && s.Status == "Running")
                .OrderByDescending(s => s.StartTime)
                .FirstOrDefaultAsync();

            return session?.ProductId;
        }
    }
}
