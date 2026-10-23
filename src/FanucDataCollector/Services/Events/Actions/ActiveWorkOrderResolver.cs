using FanucDataCollector.Data;
using FanucDataCollector.Services.WorkOrder;
using Microsoft.EntityFrameworkCore;

namespace FanucDataCollector.Services.Events.Actions
{
    /// <summary>
    /// 页面开工后、InstantEvent 信号动作缺 workOrderId 时：按设备工位绑定最近 Active 工单。
    /// </summary>
    public static class ActiveWorkOrderResolver
    {
        /// <summary>
        /// 优先取「设备关联工位」上最近开工的 Active 工单；
        /// 若工单未绑工位，则回退为全局最近一张 Active（便于单机仿真）。
        /// </summary>
        public static async Task<long?> TryResolveAsync(
            DeviceCollectionDbContext db,
            string? deviceName,
            CancellationToken ct = default)
        {
            var active = db.WorkOrders.AsNoTracking()
                .Where(w => w.Status == WorkOrderStatus.Active);

            if (!string.IsNullOrWhiteSpace(deviceName))
            {
                var name = deviceName.Trim();
                var deviceId = await db.DeviceConfigs.AsNoTracking()
                    .Where(d => d.DeviceName == name)
                    .Select(d => (long?)d.Id)
                    .FirstOrDefaultAsync(ct);

                if (deviceId is > 0)
                {
                    var stationIds = await db.Stations.AsNoTracking()
                        .Where(s => s.DeviceConfigId == deviceId.Value && s.Enable)
                        .Select(s => s.Id)
                        .ToListAsync(ct);

                    if (stationIds.Count > 0)
                    {
                        var byStation = await active
                            .Where(w => w.StationId != null && stationIds.Contains(w.StationId.Value))
                            .OrderByDescending(w => w.ActualStartAt ?? w.UpdatedAt)
                            .ThenByDescending(w => w.Id)
                            .Select(w => (long?)w.Id)
                            .FirstOrDefaultAsync(ct);
                        if (byStation is > 0)
                            return byStation;
                    }
                }
            }

            return await active
                .OrderByDescending(w => w.ActualStartAt ?? w.UpdatedAt)
                .ThenByDescending(w => w.Id)
                .Select(w => (long?)w.Id)
                .FirstOrDefaultAsync(ct);
        }
    }
}
