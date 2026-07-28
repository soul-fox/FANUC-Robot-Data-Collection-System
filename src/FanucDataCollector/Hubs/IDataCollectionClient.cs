namespace FanucDataCollector.Hubs
{
    /// <summary>
    /// 服务端可以调用的前端方法（通用，不依赖设备类型）
    /// </summary>
    public interface IDataCollectionClient
    {
        /// <summary>
        /// 推送一个采集周期的实时信号
        /// </summary>
        Task ReceiveSignalData(RealtimeSignalBatchDto data);

        /// <summary>
        /// 推送设备连接状态
        /// </summary>
        Task ReceiveConnectionStatus(DeviceConnectionStatusDto status);

        /// <summary>
        /// 推送报警事件
        /// </summary>
        Task ReceiveAlarm(AlarmEventDto alarm);

        /// <summary>
        /// 规则联动业务事件（前端按 topic 刷新列表/页面）
        /// </summary>
        Task ReceiveRuleEvent(RuleEventDto evt);
    }
}