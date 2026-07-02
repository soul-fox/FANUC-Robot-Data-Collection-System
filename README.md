# FANUC 机器人数据采集系统

本系统用于稳定高可靠地采集发那科机器人生产数据，支持工件批号-型号-焊缝号关联、前端动态配置、多设备类型扩展以及长期数据存储。

## 核心需求

- 高可靠采集发那科机器人数据
- 支持前端界面动态修改采集配置
- 系统具备良好扩展性，可支持多种设备类型（FANUC 机器人 + PLC 等）
- 工件数据与批号-型号-焊缝号关联
- 安全范围超限报警与归档
- 数据保存半年以上
- 系统长时间在线、零丢包

## 技术栈

- **.NET 8** Worker Service
- **FRRJIF.DLL** 发那科机器人官方接口
- **MySQL 8.0**
- **Serilog** 日志
- **InfluxDB** 时序数据库（混合存储策略）
- **Vue 3** 前端（本地 Kiosk 模式）
- **SignalR** 实时通信

## 当前状态（2026-07-02）

**A阶段 + B阶段核心已完成**：
- FRRJIF 真实连接 + STA 线程
- 指数退避自动重连（稳定，不再频繁触发）
- **R + PR_Joint + PR_World 完整采集**（支持从 MySQL 动态配置）
- 批量写入 InfluxDB（当前稳定 5 条/周期）
- 数据库驱动信号配置 + 状态可靠管理
- 周期性健康检查日志正常工作
- 系统在机器人掉线后可自动恢复

## 项目结构（2026-07-02 更新）

```text
src/FanucDataCollector/
├── Data/
│   ├── DeviceCollectionDbContext.cs
│   └── Configurations/
│       ├── DeviceConfigDtoConfiguration.cs
│       └── FanucSignalConfigConfiguration.cs
├── Options/
│   ├── DeviceConfigDto.cs
│   └── Fanuc/
│       ├── FanucConfig.cs
│       └── FanucSignalConfig.cs
├── Services/
│   ├── IDeviceCollector.cs
│   ├── DeviceCollectorFactory.cs
│   ├── IDeviceConfigurationService.cs
│   ├── DeviceConfigurationService.cs
│   └── Fanuc/
│       ├── FanucCommunication.cs          # 支持 R/PR 动态注册与读取
│       ├── FanucRobotManager.cs
│       └── FanucCollector.cs              # 支持 DI/DO/GI/GO/UI/UO/R/PR_JOINT/PR_WORLD
├── Worker.cs
└── Program.cs
```

## 新设备扩展指南

详细的新设备扩展流程（Siemens、Modbus 等）请参看 [`PROJECT_STATUS.md`](PROJECT_STATUS.md) 中的「如何添加新设备」章节。

## 如何运行

1. 使用 Visual Studio 2022 打开解决方案
2. 确保已安装 .NET 8 SDK
3. 确保已配置正确的 MySQL 连接字符串
4. 按 F5 运行 Worker Service

## 许可

内部项目，未经授权不得传播。