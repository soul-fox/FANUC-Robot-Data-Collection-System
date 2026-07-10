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
    public class ProductBindingService : IProductBindingService
    {
        private readonly DeviceCollectionDbContext _dbContext;
        private readonly ILogger<ProductBindingService> _logger;
        private readonly IActiveSessionStore _activeSessionStore;

        public ProductBindingService(
            DeviceCollectionDbContext dbContext,
            ILogger<ProductBindingService> logger,
            IActiveSessionStore activeSessionStore)
        {
            _dbContext = dbContext;
            _logger = logger;
            _activeSessionStore = activeSessionStore;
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

            //1、更新数据库
            session.ProductId = productId;
            await _dbContext.SaveChangesAsync();

            // ✅ 2. 同步更新内存（如果会话还在运行）
            _activeSessionStore.UpdateSessionProduct(sessionId, productId);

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
            // ✅ 1. 优先从内存获取（性能更好）
            var activeSession = _activeSessionStore.GetActiveSession(deviceName);
            if (activeSession != null && activeSession.ProductId.HasValue)
            {
                _logger.LogDebug("从内存获取产品ID → Device={Device}, SessionId={SessionId}, ProductId={ProductId}",
                    deviceName, activeSession.SessionId, activeSession.ProductId);
                return activeSession.ProductId;
            }

            // ✅ 2. 回退到数据库查询（兜底方案）
            _logger.LogDebug("内存未命中，回退到数据库查询 → Device={Device}", deviceName);

            var session = await _dbContext.ProductionCycleSessions
                .Where(s => s.DeviceName == deviceName && s.Status == "Running")
                .OrderByDescending(s => s.StartTime)
                .FirstOrDefaultAsync();

            if (session?.ProductId.HasValue == true)
            {
                // ✅ 3. 如果数据库有产品但内存没有，同步回内存
                if (activeSession != null)
                {
                    _activeSessionStore.UpdateSessionProduct(session.SessionId, session.ProductId);
                    _logger.LogWarning("发现内存与数据库不一致，已同步 → SessionId={SessionId}, ProductId={ProductId}",
                        session.SessionId, session.ProductId);
                }
            }

            return session?.ProductId;
        }
    }
}
