# FANUC 机器人数据采集系统 - 项目状态

## 1. 最终架构决策（已锁定）
- 单机 Windows 工控机
- 操作系统：Windows 10/11 IoT Enterprise LTSC（正版）
- 数据库：MySQL 8.0 Community
- 机器人通信：FRRJIF.DLL（需购买正版授权）
- 后端：.NET 8 Windows Service + ASP.NET Core 8 + SignalR
- 前端：Vue 3 + Element Plus + ECharts（本地 Kiosk 模式）
- 数据存储：原始数据短期保留 + 聚合数据长期保存（≥6 个月）
- **新增**：支持前端界面动态修改采集配置
- **新增**：系统需支持多种设备类型（FANUC 机器人 + PLC 等）

## 2. 核心功能
- 两台 FANUC 机器人数据采集（PR、R、DO、DI 等）
- 工件批号-型号-焊缝号全流程关联
- 每类信号安全范围超限报警 + 归档
- 数据保存半年以上
- 本地 Web Dashboard（实时趋势、报警、工件历史）
- 系统长时间在线、零丢包
- **新增**：支持前端界面动态修改采集参数
- **新增**：系统具备良好扩展性，支持多种设备类型（FANUC 机器人 + PLC 等）

## 3. 模块拆分计划
1. 项目基础 + Windows Service 骨架 + 代码结构优化（已完成）
2. 配置系统设计（采用 DeviceConfigDto + 工厂模式，支持多设备扩展）
3. 可扩展设备采集架构设计（IDeviceCollector 统一接口 + DeviceCollectorFactory）
4. FRRJIF 集成 + STA 线程 + FANUC 机器人采集
5. PLC 采集模块开发
6. MySQL 数据库 Schema + 数据访问层
7. 业务逻辑层（报警引擎 + 工件状态机）
8. Web API + SignalR 实时推送 + 前端配置界面
9. 部署、Kiosk 自启动、健康检查
10. 测试与健壮性

## 4. 当前状态（2026-06-30）
- 数据库配置已完成（`device_configs` + `signal XXX configs`）
- `DeviceCollectionDbContext` + Entity Type Configuration 方式已实施
- `IDeviceConfigurationService` + `DeviceConfigurationService` 已完成
- `Worker` 通过 `IServiceScopeFactory` 使用 Scoped 服务
- 架构已支持按设备类型扩展

## 5. 开放问题 / 待办
- FRRJIF 正版授权是否已购买？
- 具体要采集的信号清单还未提供
- 工件批号-焊缝号获取方式需确认

## 6. 最近决策记录
- 2026-06-30：完成数据库设计（按设备独立信号表）
- 2026-06-30：完成 `DeviceCollectionDbContext` + Configuration 类重构
- 2026-06-30：完成 `IDeviceConfigurationService` 和 `DeviceConfigurationService`
- 2026-06-30：`Worker` 改为使用 `IServiceScopeFactory` 模式

## 7. 开发路线规划

### 阶段 1：配置系统与可扩展架构（已完成）
- 采用 `DeviceConfigDto` + 设备独立信号表
- `DeviceCollectionDbContext` + `IEntityTypeConfiguration<T>` 方式
- `IDeviceConfigurationService` 支持按设备获取配置

### 阶段 2：FANUC 机器人采集实现（当前主要工作）
- FRRJIF.DLL 集成
- 实现真实数据采集逻辑

### 阶段 3：新设备扩展支持
- 按下面指南添加 Siemens / Modbus 等设备

## 8. 如何添加新设备（强烈建议阅读）

以添加 **Siemens S7** 为例，步骤如下：

### 步骤 1：新建配置模型
- `Options/Siemens/SiemensConfig.cs` （继承 `DeviceConfigDto`）
- `Options/Siemens/SiemensSignalConfig.cs`

### 步骤 2：新建 Entity Framework Configuration
- `Data/Configurations/SiemensSignalConfigConfiguration.cs`

### 步骤 3：更新 DbContext
```csharp
public DbSet<SiemensSignalConfig> SignalSiemensConfigs { get; set; }
```

### 步骤 4：扩展配置服务
```csharp
Task<SiemensConfig?> GetSiemensConfigAsync(string deviceName);
```

### 步骤 5：新建采集器
- `Services/Siemens/SiemensCollector.cs` （实现 `IDeviceCollector`）

### 步骤 6：注册到工厂
```csharp
"SIEMENS_S7" => _serviceProvider.GetRequiredService<SiemensCollector>(),
```

### 步骤 7：在 Worker 中处理
```csharp
else if (device.DeviceType == "SIEMENS_S7")
{
    configToUse = await configService.GetSiemensConfigAsync(device.DeviceName);
}
```

**Modbus TCP** 等其他设备参照此流程即可。

## 9. 开发原则
- 优先保证核心接口稳定性
- 按设备类型独立信号表和 Configuration 类
- 阶段性开发，每个阶段结束后更新文档