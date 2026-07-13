using Microsoft.AspNetCore.SignalR;

namespace FanucDataCollector.Hubs
{
    /// <summary>
    /// 数据采集实时推送 Hub（通用，支持所有设备类型）
    /// </summary>
    public class DataCollectionHub : Hub<IDataCollectionClient>
    {
        private readonly ILogger<DataCollectionHub> _logger;

        public DataCollectionHub(ILogger<DataCollectionHub> logger)
        {
            _logger = logger;
        }

        /// <summary>
        /// 前端订阅指定设备（设备类型无关）
        /// </summary>
        public async Task SubscribeDevice(string deviceName)
        {
            if (string.IsNullOrWhiteSpace(deviceName))
            {
                throw new HubException("设备名称不能为空");
            }

            var groupName = GetDeviceGroupName(deviceName);
            await Groups.AddToGroupAsync(Context.ConnectionId, groupName);

            _logger.LogInformation(
                "[SignalR] 客户端 {ConnectionId} 订阅设备 {DeviceName}",
                Context.ConnectionId,
                deviceName);
        }

        /// <summary>
        /// 前端取消订阅指定设备
        /// </summary>
        public async Task UnsubscribeDevice(string deviceName)
        {
            if (string.IsNullOrWhiteSpace(deviceName)) return;

            var groupName = GetDeviceGroupName(deviceName);
            await Groups.RemoveFromGroupAsync(Context.ConnectionId, groupName);

            _logger.LogInformation(
                "[SignalR] 客户端 {ConnectionId} 取消订阅设备 {DeviceName}",
                Context.ConnectionId,
                deviceName);
        }

        /// <summary>
        /// 生成统一的设备分组名称（不区分设备类型）
        /// </summary>
        public static string GetDeviceGroupName(string deviceName)
        {
            return $"device:{deviceName.Trim().ToUpperInvariant()}";
        }

        public override async Task OnConnectedAsync()
        {
            _logger.LogInformation(
                "[SignalR] 客户端已连接，ConnectionId={ConnectionId}",
                Context.ConnectionId);
            await base.OnConnectedAsync();
        }

        public override async Task OnDisconnectedAsync(Exception? exception)
        {
            if (exception != null)
            {
                _logger.LogWarning(
                    exception,
                    "[SignalR] 客户端异常断开，ConnectionId={ConnectionId}",
                    Context.ConnectionId);
            }
            else
            {
                _logger.LogInformation(
                    "[SignalR] 客户端正常断开，ConnectionId={ConnectionId}",
                    Context.ConnectionId);
            }

            await base.OnDisconnectedAsync(exception);
        }
    }
}