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
- ~~工件批号-型号-焊缝号全流程关联~~
- **新增**：设计产品管理模块，支持批号、型号、焊缝号的管理
- **新增**：支持按「批号 + 型号 + 焊缝号」维度，为每条焊缝独立配置采集参数的安全范围（Min/Max值）
- 每类信号安全范围超限报警 + 归档
- 数据保存半年以上
- 本地 Web Dashboard（实时趋势、报警、工件历史）
- 系统长时间在线、零丢包
- **新增**：支持前端界面动态修改采集参数
- **新增**：系统具备良好扩展性，支持多种设备类型（FANUC 机器人 + PLC 等）

## 3. 模块拆分计划
1. 项目基础 + Windows Service 骨架 + 代码结构优化（已完成）
2. ~~配置系统设计（Options 模式 + JSON 配置）~~
3. ~~可扩展设备采集架构设计~~
4. FRRJIF 集成 + STA 线程 + FANUC 机器人采集
5. PLC 采集模块开发
6. MySQL 数据库 Schema + 数据访问层
7. 业务逻辑层（报警引擎 + 工件状态机）
8. Web API + SignalR 实时推送 + 前端配置界面
9. 部署、Kiosk 自启动、健康检查
10. 测试与健壮性

## 4. 当前状态（2026-06-30）
- ~~代码结构优化已完成（引入 IDeviceCollector 和 RobotDataCollector）~~
- Worker 与数据采集逻辑已解耦
- Serilog 日志系统已通过 appsettings.json 配置
- 基础 Worker Service 已可正常运行
- ~~`CollectorOptions` 已扩展并在 `FanucRobotCollector` 中使用~~
- ~~`appsettings.json` 中 Collector 配置已正确放在根节点~~
- 数据库配置已完成（`device_configs` + 设备独立信号表 `signal_fanucconfigs`）
- `DeviceCollectionDbContext` + Entity Type Configuration 方式已实施
- `IDeviceConfigurationService` + `DeviceConfigurationService` 已完成
- `Worker` 通过 `IServiceScopeFactory` 使用 Scoped 服务

## 5. 开放问题 / 待办
- FRRJIF 正版授权是否已购买？
- 具体要采集的信号清单还未提供
- 工件批号-焊缝号获取方式需确认

## 6. 最近决策记录
- 2026-06-28：重新整理项目结构，删除旧仓库后重建
- 2026-06-28：完成代码结构优化（引入 IDeviceCollector 和 RobotDataCollector）
- 2026-06-29：完成 Serilog 配置迁移到 appsettings.json
- 2026-06-29：新增需求 - 支持前端动态修改采集配置、系统需支持多种设备类型
- **2026-06-30**：完成数据库设计（按设备独立信号表 `signal_fanucconfigs`）
- **2026-06-30**：完成 `DeviceCollectionDbContext` + Configuration 类重构
- **2026-06-30**：完成 `IDeviceConfigurationService` 和 `DeviceConfigurationService`
- **2026-06-30**：`Worker` 改为使用 `IServiceScopeFactory` 模式

## 7. 开发路线规划

### 阶段 1：配置系统与可扩展架构（已完成）
- ~~采用 `CollectorOptions` + JSON 配置~~
- 采用 `DeviceConfigDto` + 设备独立信号表
- `DeviceCollectionDbContext` + `IEntityTypeConfiguration<T>` 方式
- `IDeviceConfigurationService` 支持按设备获取配置

### 阶段 2：FANUC 机器人采集实现（当前主要工作）
- FRRJIF.DLL 集成
- 实现真实数据采集逻辑

### 阶段 2.1：FRRJIF 集成分阶段计划（新增）

针对系统稳定性和零丢包的高要求的系统，FRRJIF 集成采用分阶段实施：

| 阶段 | 内容 | 目标 | 优先级 |
|--------|----------|----------|----------|
| **A1** | FRRJIF 基础集成 | 添加引用、处理 STA 线程、实现机器人连接/断开/重连 | 高 |
| **A2** | 基于信号列表的读取 | 根据数据库 Signals 动态读取 PR/R/DI/DO | 高 |
| **A3** | 数据处理与报警 | 安全范围判断、报警记录、入库 | 中 |
| **A4** | 稳定性优化 | 心跳保活、异常恢复、采集周期控制 | 高 |

### 阶段 3：新设备扩展支持
- 按下面指南添加 Siemens / Modbus 等设备

## 8. 如何添加新设备（强烈建读）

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

## 10. 安全范围设计决策（新增）

经讨论后，安全范围采用「双层机制」设计：

- **设备级安全范围**：存储在 `signal_fanucconfigs` 表中，作为该设备该信号的默认安全范围
- **工件级安全范围**：按「批号 + 型号 + 焊缝号」维度独立配置（后续新增表支持）
- **优先级规则**：工件级 > 设备级（有工件级配置时优先使用，否则回退到设备级）

这种设计的优点：
- 兼容现有设备级配置
- 支持大部分信号使用设备级默认范围，关键焊缝可单独精细配置
- 扩展性好，可以先实现设备级，后续再加工件级
- 更符合实际生产中的使用场景

## 11. 时序数据库配置管理决策（新增）

经讨论后，InfluxDB 配置采用混合存储方式：

- **InfluxDB 连接信息**（Url、Token、Organization、Bucket）保留在 `appsettings.json` 中（安全性考虑）
- **写入策略相关参数**（BatchSize、FlushIntervalMs、写入精度等）可后续放在 MySQL 中，支持前端动态配置

这种方式的优点：
- 敏感信息保持在配置文件中，安全性更高
- 配置管理更统一，前端可配置的写入策略参数可后续迁移到 MySQL
- 系统初期开发阶段简化配置管理，后续可平滑扩展

## 12. 事件触发与过程数据记录机制（新增）

### 核心目标

实现一个通用的「事件触发 + 过程数据记录」机制，以满足不同设备在不同场晫下的过程数据记录需求。

主要特性：
- 支持通过配置定义触发条件（主要针对布尔值信号的状态变化）
- 触发后自动开始记录指定的参数过程数据
- 在记录期间内支持安全范围超限异常标记
- 触发结束后自动停止记录
- 支持前端配置触发规则和记录参数

### 设计方向
- 不专为某一场景设计（如点烤），而是做成通用机制
- 触发条件、记录参数、异常标记可通过 MySQL 配置
- 事件触发后可执行多种动作（写入 InfluxDB、更新 MySQL 业务表、前端推送等）
- 优先实现基于 InfluxDB 的过程数据记录能力

### 开发计划
- 先实现基础的事件触发检测 + InfluxDB 过程数据记录
- 后续扩展支持更多动作类型（更新 MySQL 业务表、前端刷新等）
- 配置表设计支持前端动态配置

注：此功能将在 FRRJIF 集成完成、能获取真实机器人数据后再开始实施。

## 13. 2026-07-01 最新进展（A阶段核心完成）

### 已稳定实现功能
- FRRJIF 真实连接 + STA 线程管理
- 基于 `RunOnStaThreadAsync` 的所有读取方法（DI/DO/GI/GO/UI/UO）
- **指数退避自动重连机制**（初始5秒，失败后翻倍，最高5 0秒）
- 读取失败时自动将 `IsConnected` 置为 false（状态管理强化）
- **批量写入 InfluxDB**（每采集周期统一批量写入，显著降低写入压力）
- `FanucRobotManager` 重构（新增 `EnsureConnectedAsync` 方法，连接逻辑更封装）
- 启动时主动连接 + 运行中通过带指数退避的 `ReconnectAsync` 进行恢复，双重保障机制

### 重要决策记录
- **连接策略决策**：启动时使用 `EnsureConnectedAsync` 主动连接，运行中通过带指数退避的 `ReconnectAsync` 进行恢复，职责更清晰。
- **状态管理决策**：所有 ReadXXXAsync 方法在 FRRJIF 调用失败或异常时主动将 `_isConnected = false`，彻底解决标志位陈旧问题。
- **重连策略决策**：采用指数退避 + 最大 60 秒上限，避免机器人长时间不可达时频纷重试，提升系统稳定性。

### 当前文件结构（2026-07-01 更新）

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
│       ├── FanucCommunication.cs          ← 新增：STA线程 + RunOnStaThreadAsync + 指数退避
│       ├── FanucRobotManager.cs           ← 重构：新增 EnsureConnectedAsync
│       └── FanucCollector.cs              ← 重构：批量写入 + 重连逻辑 + 状态检查
├── Worker.cs
└── Program.cs
```

### 当前阶段状态
- **A阶段（I/O信号稳定阶段）** 已基本完成
- 真实FRRJIF连接、指数退避重连、批量 InfluxDB 写入、状态可靠管理均已稳定
- 系统在机器人掉线后可自动恢复，满足“长时间在线、零丢包”核心要求

### 下一阶段规划

#### 剩余 A 阶段（1-2天内完成）
- 添加周期性健康检查日志（每30秒输出系统状态汇总）
- 重连成功后的采集恢复日志优化
- 小范围代码清理与注释完善

#### B阶段（R + PR 实现）
- 实现 DataTable + AddNumReg / AddPosReg
- 实现 ReadR、ReadPR_Joint、ReadPR_World
- 将 R/PR 信号纳入 signal_fanucconfigs 配置管理

#### C阶段（工件关联 + 前端）
- 产品管理模块（批号-型号-焊缝号）
- 工件级安全范围配置表
- Web Dashboard + 实时趋势 + 报警展示

#### D阶段（扩展与部署）
- 新设备扩展（Siemens、Modbus等）
- 正版授权处理与正式部署方案
- Kiosk 模式 + 自启动 + 健康检查

## 14. 2026-07-02 最新进展（B阶段 R+PR 完整打通 + 系统稳定）

### 已完成工作
- **R 寄存器采集完整打通**：支持从 `signal_fanucconfigs` 表动态读取配置的 R 地址并采集
- **PR_Joint 和 PR_World 采集完整打通**：支持从 MySQL 配置动态注册和读取 PR 坐标
- 系统连接状态大幅优化：不再因单次读取失败频纷触发重连，连接保持稳定
- 批量写入 InfluxDB 稳定（当前周期稳定写入 5 条数据）
- 周期性健康检查日志已优化并正常工作（每 30 秒输出状态、写入数量、重连次数）
- `ReadRAsync`、`ReadPR_JointAsync`、`ReadPR_WorldAsync` 方法已实现并验证可用

### 重要决策与调整
- **状态管理决策**：降低 R/PR 读取失败对 `_isConnected` 标志位的影响，避免误触发重连，提升系统稳定性
- **PR 数据存储方式**：暂时采用 `string.Join` 将坐标数组转为字符串存入 InfluxDB，后续可根据需要改为多字段结构
- **注册与采集解耦**：`RegisterSignalsAsync` 仅负责注册，采集逻辑统一在 `FanucCollector` 的 switch 中处理，结构更清晰

### 当前系统状态
- **A阶段**：已全部完成（I/O + R + PR 采集稳定）
- **B阶段**：R + PR 核心功能已打通
- 系统满足“长时间在线、零丢包”核心稳定性要求
- 当前在 ROBOGUIDE 仿眕环境下运行稳定

### 更新后的文件结构（2026-07-02）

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
│       ├── FanucCommunication.cs          ← 完整支持 R/PR 动态注册与读取
│       ├── FanucRobotManager.cs
│       └── FanucCollector.cs              ← 支持 DI/DO/GI/GO/UI/UO/R/PR_JOINT/PR_WORLD
├── Worker.cs
└── Program.cs
```

### 下一阶段规划（更新）

#### 剩余工作（短期）
- 事件触发 + 过程数据快照机制实现（布尔值变化触发过程数据记录）
- 健康检查日志进一步完善（增加更多指标）
- 小范围代码优化与注释补充

#### 中期规划
- 工件批号-型号-焊缝号关联（产品管理模块）
- 工件级安全范围配置表
- Web Dashboard 实时展示（趋势、报警、历史）

#### 长期规划
- 多设备扩展（Siemens、Modbus 等）
- 正版 FRRJIF 授权处理与正式部署
- Kiosk 模式自启动与系统健康监控

## 15. 事件触发与过程数据记录机制 - 数据库表设计（2026-07-05 更新）

### 设计目标
实现一个通用的「事件触发 + 过程数据快照」机制，支持不同设备在不同场晫下自动记录过程数据。

### 核心设计原则
- `signal_fanucconfigs` 作为 **FANUC 信号主表**，只存储信号的定义信息（名称、地址_type、地址、数据_type等）。
- `trigger_rules` 表只存储**触发行为配置**，通过 `device_type` + `signal_config_id` 实现多设备支持，避免在触发规则表中重复存储信号信息。

### trigger_rules 表结构（最终版）

```sql
CREATE TABLE `trigger_rules` (
  `id` BIGINT NOT NULL AUTO_INCREMENT,
  
  `device_type` VARCHAR(50) NOT NULL COMMENT '设备类型：FANUC / SIEMENS_S7 / MODBUS_TCP 等',
  `signal_config_id` BIGINT NOT NULL COMMENT '关联对应设备信号配置表ID',
  
  `enable_trigger` TINYINT(1) NOT NULL DEFAULT 1 COMMENT '是否启用该触发规则',
  
  `trigger_condition` VARCHAR(50) NOT NULL DEFAULT 'RisingEdge' COMMENT '触发条件：RisingEdge、FallingEdge、ValueChanged、Equals',
  `trigger_value` VARCHAR(50) NULL COMMENT '触发值（当 trigger_condition 为 Equals 时使用）',
  
  `record_signals` JSON NULL COMMENT '会话期间需要额外记录的信号ID列表（JSON数组）',
  `session_timeout_seconds` INT NOT NULL DEFAULT 300 COMMENT '会话超时时间（秒）',
  
  `description` VARCHAR(200) NULL,
  `created_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
  `updated_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP,
  
  PRIMARY KEY (`id`),
  KEY `idx_device_signal` (`device_type`, `signal_config_id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='事件触发规则配置表（支持多设备）';
```

### 设计说明
- `device_type` 字段明确设备类型，便于后续扩展 Siemens、Modbus 等其他设备。
- `signal_config_id` 为通用字段，不再强绑 FANUC。
- 业务代码根据 `device_type` 动态决定去查哪张信号配置表（例如 `device_type=FANUC` 时关联 `signal_fanucconfigs`）。
- `record_signals` 存储对应设备信号配置表的 ID 列表（JSON 数组）。
- 去掉外键约束，提升灵活性。

### 与 signal_fanucconfigs 的关系
`signal_fanucconfigs` 保持作为 FANUC 的信号主表，负责存储所有信号的定义信息（包括用于报警和用于触发的信号）。`trigger_rules` 只负责描述“什么时候触发 + 触发后做什么”。

该设计在保持 `signal_fanucconfigs` 职责清晰的同时，为未来多设备接入提供了良好的扩展性。

## 16. 生产循环会话与事快照架构设计（2026-07-06 新增）

### 设计背景
随着系统需支持多产线（A产线、B产线等）、复杂生产流程，以及未来接入 Siemens、Modbus 等其他设备，原来的“一个布尔值信号触发一个会话”模型扩展性不足。因此重新设计了更抽象的架构。

### 核心模型
- **ProductionCycleSession（生产循环会话）**：代表一次完整的产品生产过程（主会话）。
- **EventSnapshot（事快照）**：在主会话期间发生的各种具键事件（焊接开始、报警、安全范围超限、扫描完、RGV到位等）。

### 设计原则
- 一设备同一时间只允许存在一主会话。
- 支持**信号触发**和**业务事件触发**（工单下发、上料完成等）两种方式启动会话。
- 支持服务重启后恢复正在进行的会话（持久化到 MySQL）。
- 所有采集数据都写入 InfluxDB，有活订会时打上 `session_id` 标策。
- `trigger_rules` 表复用，通过新增 `rule_purpose` 字段区分用這（MainSession / EventSnapshot）。
- 尽量不改动现有三张表（`device_configs`、`signal_fanucconfigs`、`trigger_rules` 结构尽量不动）。

### 16.1 production_cycle_sessions 表结构

```sql
CREATE TABLE `production_cycle_sessions` (
  `id` BIGINT NOT NULL AUTO_INCREMENT,
  `session_id` VARCHAR(64) NOT NULL UNIQUE COMMENT '全局唯一会话ID（GUID）',
  `device_config_id` BIGINT NOT NULL COMMENT '关联 device_configs.id',
  `device_name` VARCHAR(100) NOT NULL COMMENT '设备名称（冗余存储）',
  `line_name` VARCHAR(100) NULL COMMENT '产线名称',
  `start_trigger_type` VARCHAR(30) NOT NULL COMMENT 'Signal / BusinessEvent',
  `start_trigger_signal` VARCHAR(100) NULL,
  `start_trigger_event` VARCHAR(100) NULL,
  `start_time` DATETIME NOT NULL,
  `end_time` DATETIME NULL,
  `status` VARCHAR(20) NOT NULL DEFAULT 'Running' COMMENT 'Running / Finished / Timeout / Aborted / Recovered',
  `timeout_seconds` INT NOT NULL DEFAULT 86400 COMMENT '会话超时时间（秒），支持跨天',
  `recovery_count` INT NOT NULL DEFAULT 0 COMMENT '服务重启恢复次数',
  `last_recovered_time` DATETIME NULL,
  `description` VARCHAR(500) NULL,
  `created_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
  `updated_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP,
  PRIMARY KEY (`id`),
  UNIQUE KEY `uk_session_id` (`session_id`),
  KEY `idx_device_config_id` (`device_config_id`),
  KEY `idx_device_name` (`device_name`),
  KEY `idx_status` (`status`),
  CONSTRAINT `fk_production_cycle_sessions_device_config` 
      FOREIGN KEY (`device_config_id`) 
      REFERENCES `device_configs` (`id`) 
      ON DELETE RESTRICT
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='生产循环会话主表';
```

### 16.2 event_snapshots 表结构（事快照表）

```sql
CREATE TABLE `event_snapshots` (
  `id` BIGINT NOT NULL AUTO_INCREMENT,
  `session_id` VARCHAR(64) NOT NULL COMMENT '关联 production_cycle_sessions.session_id',
  `device_type` VARCHAR(50) NULL COMMENT '设备类型：FANUC / SIEMENS_S7 等（支多设备扩展）',
  `signal_config_id` BIGINT NULL COMMENT '对应设备信号配置表的ID',
  `event_type` VARCHAR(50) NOT NULL COMMENT 'WeldingStart / WeldingEnd / Alarm / ScanComplete / SafetyLimitExceeded 等',
  `trigger_signal_name` VARCHAR(100) NULL,
  `timestamp` DATETIME NOT NULL,
  `snapshot_data` JSON NULL COMMENT '事发生时的关键数据（电流、电压、报警代码等）',
  `description` VARCHAR(500) NULL,
  `created_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
  PRIMARY KEY (`id`),
  KEY `idx_session_id` (`session_id`),
  KEY `idx_event_type` (`event_type`),
  KEY `idx_timestamp` (`timestamp`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='生产循环中的事快照表';
```

### 16.3 trigger_rules 表的使用扩展

建议在 `trigger_rules` 表中增加以下字段，用于区分不同用途：

```sql
ALTER TABLE `trigger_rules` 
ADD COLUMN `rule_purpose` VARCHAR(30) NOT NULL DEFAULT 'MainSession' 
COMMENT 'MainSession（启动主会话） / EventSnapshot（记录事快照）' AFTER `enable_trigger`;
```

这样 `trigger_rules` 表即可同用于：
- 启动主会话（`rule_purpose = 'MainSession'`）
- 主会话期间记录事快照（`rule_purpose = 'EventSnapshot'`）

### 16.4 后续实施计划
1. 刖建 `production_cycle_sessions` 和 `event_snapshots` 表及对应 Entity。
2. 修改 `EventTriggerEngine`，支持会话的持久化 + 服务启动恢复。
3. 在 `FanucCollector` 中实现写入 InfluxDB 时附加 `session_id`。
4. 实现事快照记录逻辑（复用 `trigger_rules` 表）。
5. 支持业务事件触发启会话（工单下发、上料完成等）。

## 17. Recording Window 多并行窗口支持 + snapshot_id 标策（2026-07-06 新增）

### 最新进展确认
- 已确认并强化 **一设备支持多个并行 Recording Window** 的设计。
- `_activeRecordingWindows` 使用 `ConcurrentDictionary<string, RecordingWindow>`，Key 格式为 `${deviceName}_${triggerSignalName}`，天然支持同一设备不同触发信号并行存在多个 Recording Window。
- 新增 `GetActiveRecordingWindows(string deviceName)` 方法，返回 `List<RecordingWindow>`，供 FanucCollector 在写入 InfluxDB 时使用。
- 在 `FanucCollector` 的 TimeSeriesPoint 构建逻辑中，已添加对 `snapshot_id` 的附加支持（当存在活跃 Recording Window 时打上标策）。
- 明确 Recording Window 可以独立于主 ProductionCycleSession 存在，一主会话期间可以有多个 Recording Window 并行运行。

### 设计要点
- **多窗口并行**：一设备可以同时有多个 Recording Window（例如：焊接开始窗口 + 报警检测窗口同时运行）。
- **独立 snapshot_id**：每个 Recording Window 拥有独立 `event_snapshots.id` 作为 snapshot_id，打在 InfluxDB 的 tag 中，便于后续按窗口归档。
- **与主会话关系**：Recording Window 通常在 ProductionCycleSession 活跃期间被触发，用于记录特定过程数据片段。
- **归档时机**：Recording Window 结束时（信号返运回 false 或超时），立即触发从 InfluxDB 查询该 snapshot_id 期间的关键信号数据，并写入 `event_snapshots.snapshot_data`（JSON 格式）。

### 当前实现状态
- GetActiveRecordingWindows 方法已添加并验证可用。
- FanucCollector 中 snapshot_id 标策附加逻辑已完成。
- StartRecordingWindowAsync / EndRecordingWindowAsync 基础框架已存在，归档逻辑待完善。

### 下一步计划
1. 完善 EndRecordingWindowAsync 的完整归档实现（从 InfluxDB 查询指定 snapshot_id + 时间范围的数据 → 聚合关键信号 → 更新 MySQL event_snapshots 表的 snapshot_data 字段）。
2. 在 FanucCollector 中支持“一数据点同时属于多个 Recording Window”的高级场景（如业务需要，可将 snapshot_id 改为 JSON 数组或支持多标策）。
3. 优化 EventTriggerEngine 的超时检查和状态管理，使其更好地支持多窗口并发。
4. 优化 EventTriggerEngine 中的 RisingEdge/FallingEdge 检测逻辑，使其更健壮地支持非布尔值信号的触发条件。

### 重要决策记录
- 2026-07-06：明确放弃“一设备只允许一个 Recording Window”的简化假设，全面支持多并行窗口，符合复杂产线（焊接 + 报警 + 其他过程同时监控）的实际需求。
- 采用 List<RecordingWindow> 返回方式，而非单个对象，保持架构开放性。

## 18. RecordingWindow 独立启动支持 + RulePurpose 字段加载修复（2026-07-06 新增）

### 问题描述
- `LoadTriggerRulesFromDatabaseAsync` 方法中未将数据库中的 `rule_purpose` 字段映射到内存 `TriggerRule.RulePurpose` 对象，导致所有规则默认被当作 "MainSession" 处理。
- `StartRecordingWindowAsync` 方法强制要求必须存在活跃 MainSession 才能创建 RecordingWindow，与需求不符（RecordingWindow 应可独立于主会话触发）。

### 修复与实现内容
- 在 `LoadTriggerRulesFromDatabaseAsync` 中添加 `RulePurpose = ruleEntity.RulePurpose ?? "MainSession"` 赋值，并补全 `TriggerOperator`、`TriggerThreshold` 等字段映射。
- 重构 `StartRecordingWindowAsync`：移除对 `activeSession` 的强制依赖；如果当前没有主会话，`SessionId` 留空字符串，RecordingWindow 仍可正常创建并写入 `event_snapshots` 表。
- 新增 `GetActiveRecordingWindows(string deviceName)` 方法，返回 `List<RecordingWindow>`，支持一设备同时存在多个并行的 Recording Window（通过 `DeviceName + TriggerSignalName` 作为 Key 区分）。
- 在 `FanucCollector` 的 `TimeSeriesPoint` 构建逻辑中，当检测到活跃 Recording Window 时，为数据点添加 `snapshot_id` 标策（当前策略：取第一个活跃窗口，后续可按需要扩展为多标策或最匹配窗口）。

### 当前状态
- RecordingWindow **可以独立于 MainSession 启动**。
- 一设备可以同时存在 **1 个 MainSession + 多个 RecordingWindow**（不同触发信号可并行）。
- 当 RecordingWindow 活跃时，InfluxDB 数据点会正确打上 `snapshot_id` 标策。
- 主会话（MainSession）和 RecordingWindow 可共存，互不干扰。
- 归档逻辑（`EndRecordingWindowAsync` 从 InfluxDB 查询窗口期间数据并写入 MySQL 的 `event_snapshots.snapshot_data`）**待实现**（下一阶段 A 阶段）。

### 相关文件变更
- `EventTriggerEngine.cs`
- `FanucCollector.cs`
- `TriggerRule.cs`
- `PROJECT_STATUS.md`（本节新增）

  ## 19. RecordingWindow 选择性归档实现（基于 record_signals）（2026-07-07 新增）

### 背景与目标
之前 RecordingWindow 在活跃期间会给设备所有信号都打上 `snapshot_id` 标签，导致归档时数据量过大，且无法按需控制。本次实现“只归档关键信号”的能力，符合实际生产中“过程记录窗口”只关心特定参数的需求。

### 核心实现内容

1. **TriggerRule 模型扩展**
   - 新增 `RecordSignals` 属性，对应数据库 `trigger_rules.record_signals` JSON 字段。

2. **RecordingWindow 类增强**
   - 新增 `RecordSignalConfigIds` 属性（`List<long>`），用于存储该 RecordingWindow 需要归档的信号配置 ID 列表。

3. **StartRecordingWindowAsync 逻辑更新**
   - 在创建 RecordingWindow 时，解析 `rule.RecordSignals`（JSON 数组），并赋值给 `window.RecordSignalConfigIds`。
   - 支持 `record_signals` 为空的情况（此时该窗口不主动打 `snapshot_id`）。

4. **FanucCollector 选择性打标签**
   - 修改 `snapshot_id` 附加逻辑：只有当当前信号的 `Id` 存在于活跃 RecordingWindow 的 `RecordSignalConfigIds` 中时，才添加 `snapshot_id` 标签。
   - 支持一个设备同时存在多个 RecordingWindow 时，各自只标记自己配置的信号。

5. **EndRecordingWindowAsync 归档优化**
   - 修复日志中 `DataPoints` 数量始终显示为 0 的问题，改为真实 `dataPoints.Count`。
   - 归档时只包含被打上对应 `snapshot_id` 的数据点，实现精准归档。

### 验证结果
- 通过 InfluxDB Flux 查询确认：只有 `record_signals` 中配置的信号带有 `snapshot_id` 标签。
- RecordingWindow 结束时，`event_snapshots.snapshot_data` 中仅包含配置的信号数据，数据量可控。
- 多 RecordingWindow 并行场景下，各自只归档自己配置的信号，互不干扰。

### 相关文件变更
- `Services/Events/TriggerRule.cs`
- `Services/Events/EventTriggerEngine.cs`（`RecordingWindow` 类、`StartRecordingWindowAsync`、`EndRecordingWindowAsync`）
- `Services/Fanuc/FanucCollector.cs`（`snapshot_id` 打标签逻辑）

### 阶段意义
本次修改标志着 **RecordingWindow 核心能力（A阶段）** 基本完成：
- 支持独立启动
- 支持多并行窗口
- 支持按配置选择性归档关键信号
- 归档数据可直接用于后续分析和追溯

为后续进入 C 阶段（系统稳定性与生产化）奠定了良好基础。

## 20. Monitoring 可观测性与稳定性增强（四项优化落地）（2026-07-08 更新）

本章记录近期针对系统“可观测性 + 稳定性 + 运维友好性”的四项关键优化，重点覆盖 Monitoring 模块及其配套文件（Worker / Program / Fanuc / TimeSeries / Events）。

### 20.1 健康检查与运行时指标增强（✅已完成）

**目标**：将原先“每 30 秒输出一次状态日志”升级为可用于现场长期运行的健康报告，覆盖连接、写入、异常、系统资源等关键指标，并且保证线程安全。

**实现内容**：

1. 新增 `HealthMetricsService`（BackgroundService），每 30 秒输出一次健康报告，并在服务停止时输出最终报告（`StopAsync`）。
2. 设备级指标：
   - 连接状态（是否连接、最近连接/断开时间）
   - 重连尝试次数、重连成功次数
   - 采集周期次数、采集点数
   - 写入点数、写入失败次数、写入成功率（`WriteSuccessRate`）
   - 异常总数、最近异常时间/消息
   - 会话统计：活跃主会话数、活跃 RecordingWindow 数
3. 系统级指标：
   - WorkingSet / PrivateMemory / GC Memory
   - CPU 使用率（基于 `TotalProcessorTime` 差值的简化计算）
   - 线程数、句柄数
   - GC Gen0/1/2 收集次数、运行时长（Uptime）
4. 线程安全与工程化：
   - `DeviceHealthMetrics` 使用 `Interlocked` 做计数原子更新，避免多设备并发采集下的竞态问题。
   - 会话统计补齐：`UpdateSessionStats()` 已落地配套更新逻辑，在 `EventTriggerEngine` 的会话/窗口创建与结束路径中更新健康指标，确保报告中的“活跃会话/窗口数”真实有效。

**相关文件**：
- `Services/Monitoring/HealthMetrics.cs`
- `Services/Monitoring/HealthMetricsService.cs`
- `Services/Events/EventTriggerEngine.cs`（配套更新）

### 20.2 优雅停止与资源释放（✅已完成）

**目标**：服务停止时做到“不留僵尸连接、不丢关键会话数据、资源可回收”，避免现场运行中频繁启停导致数据状态异常。

**实现内容**：

- `Worker.StopAsync()` 增强为完整的优雅停止流程（带超时保护）：
  - 触发链式取消令牌 `_linkedCts.Cancel()` 通知所有采集任务退出
  - 等待采集任务结束（设置最大等待时间，避免卡死）
  - 停止事件引擎并归档会话：调用 `EventTriggerEngine.StopAsync()`
  - 结束所有 Running 会话（写入 MySQL `production_cycle_sessions`）
  - 结束所有 RecordingWindow（归档到 `event_snapshots`）
  - 断开全部机器人连接：`FanucRobotManager.DisconnectAll()`
  - 等待写入队列处理（预留时间，避免最后一批数据丢失）
  - 调用基类 `base.StopAsync()` 完成 Host 清理

- InfluxDB 资源释放：
  - 新增 `InfluxDbCleanupService : IHostedService`，在 `StopAsync` 中 `Dispose` `InfluxDBClient`，确保进程退出时连接正确释放。

- `Program` 生命周期钩子修复：
  - `IHostApplicationLifetime.ApplicationStopping.Register(...)` 回调只能是同步 Action，不能直接用 `async () => await ...`。
  - 已改为同步等待方式（例如 `GetAwaiter().GetResult()`），确保停止流程真的执行完再退出。

**相关文件**：
- `Worker.cs`
- `Services/Events/EventTriggerEngine.cs`
- `Services/Fanuc/FanucRobotManager.cs`
- `Services/Fanuc/FanucCommunication.cs`
- `Services/TimeSeries/InfluxDbCleanupService.cs`
- `Program.cs`

### 20.3 异常分类与恢复策略优化（✅已完成）

**目标**：将“遇到异常只打日志”升级为“可恢复、可降级、可熔断”的生产级策略，满足长时间在线运行要求。

**实现内容**：

- 完整异常体系（带严重程度 `Severity` + 建议策略 `SuggestedRecovery`）：
  - 连接类：`InitialConnectionFailedException`、`ConnectionLostException`、`ConnectionTimeoutException`
  - 读取类：`SignalReadFailedException`、`DataValidationException`
  - 写入类：`InfluxDbUnreachableException`、`BatchTooLargeException`
  - 数据库类：`DatabasePoolExhaustedException`
  - 配置类：`ConfigurationException`

- `ExceptionHandlingService`：
  - 记录连续失败次数（按设备 + 异常类型）
  - 按严重程度触发不同阈值的熔断器（Circuit Breaker）
  - 指数退避（Exponential Backoff）统一计算重试等待时间
  - 将非分类异常 Wrap 为 `CollectorException`

- `FanucCollector` 中已接入不同策略：
  - 初始连接失败：可重试或停止（依策略）
  - 信号读取失败：可忽略/降级（跳过该信号）
  - InfluxDB 写入失败：按连续失败次数自动退避/降级，并记录健康指标

- 工程化修复：日志注入一致性
  - 修复 `FanucRobotManager` 手动 `new LoggerFactory()` 的做法，改为 DI 注入 `ILogger<FanucCommunication>`，保证日志统一走 Serilog 管线。

**相关文件**：
- `Exceptions/CollectorExceptions.cs`
- `Services/Monitoring/ExceptionHandlingService.cs`
- `Services/Fanuc/FanucCollector.cs`
- `Services/Fanuc/FanucRobotManager.cs`
- `Services/TimeSeries/InfluxDbWriter.cs`

### 20.4 结构化日志与上下文增强（✅已完成）

**目标**：让现场排障从“翻文本日志”升级为“按 `OperationId` / `Device` / `EventId` 精准追踪”，并为后续自动化分析打基础。

**实现内容**：

- `LogContextService` + `OperationContext`：
  - 自动生成 `OperationId`（取 GUID 前 12 位，便于人工阅读）
  - 支持嵌套上下文 `BeginNestedOperation`（带 `ParentOperationId`）
  - 关键路径覆盖：设备采集、采集周期、单信号读取、InfluxDB 写入、会话启动/结束、窗口启动/结束
  - 支持 Success/Failure 打点（`ElapsedMs`、`ErrorType`、`ErrorMessage`、业务指标等）

- `LogEvents` 常量（事件 ID）：
  - 连接、采集、写入、会话、异常、系统事件均有分类编号，便于过滤/统计

- Serilog 输出模板已包含关键字段：
  - 控制台模板包含 `{OperationId}`
  - 文件模板包含 `[OpId:{OperationId}] [Device:{DeviceName}]`

- 增加 JSON 日志文件（`CompactJsonFormatter`）：
  - 解决 `LogQueryHelper` 读取 JSON 日志的前置条件
  - 形成“一份可读文本日志 + 一份可机器分析 JSON 日志”的双轨方案

- 关键修复：Serilog 接入 DI
  - 之前出现“日志文件只有启动行”的根因是 Serilog 未接入 DI 容器。
  - 已在 `Program.cs` 中通过 `builder.Services.AddSerilog(...)` 完成统一集成，后续 `Worker` / `Collector` / `Engine` 的日志全部可落盘。

**相关文件**：
- `Services/Monitoring/LogContextService.cs`
- `Services/Monitoring/LogQueryHelper.cs`
- `appsettings.json`（新增 JSON Sink）
- `Program.cs`（`AddSerilog` 集成）
- `Services/Fanuc/FanucCollector.cs`、`Services/Events/EventTriggerEngine.cs`

### 20.5 本章对应的“完成确认清单”（用于验收）

- 健康报告 30 秒周期输出，包含写入成功率/异常/连接/系统资源等指标
- `StopAsync` 可优雅关闭：停止采集任务、停止事件引擎归档会话、断开机器人、释放 InfluxDB
- 异常分类与恢复策略：指数退避 + 熔断器 + 降级策略生效
- 结构化日志：`OperationId`/`DeviceName` 上下文贯穿关键路径；JSON 日志可供 `LogQueryHelper` 分析
- Serilog 统一接入 DI：不再出现“日志只有启动行”的问题

  
 ### 20.6 当前实际完成情况与待优化提醒（2026-07-08 补充）

**当前代码实际情况确认：**

经过对 GitHub 仓库最新代码的检查，C 阶段四项优化的实际落地情况如下：

- `HealthMetricsService` 已实现并正常运行，每 30 秒输出一次包含设备级和系统级指标的健康报告，格式清晰、内容丰富。
- 优雅停止（`Worker.StopAsync`）、异常分类处理框架、结构化日志（`OperationId` + `LogContext`）均已基本完成并集成。
- InfluxDB Client 的资源释放机制已通过 `InfluxDbCleanupService` 实现。

**待完善提醒（暴露健康指标接口）：**

目前健康指标主要通过日志输出，**尚未提供可供外部系统调用的接口**。为后续前端 Dashboard、Web API 或第三方监控系统使用，建议后续补充以下内容：

1. 新增 `IHealthMetricsService` 接口，定义获取当前健康指标的方法（例如 `GetSystemHealth()`、`GetDeviceHealth(string deviceName)`）。
2. 让 `HealthMetricsService` 实现该接口，并注册为 `Singleton`。
3. 在需要的地方（如未来新增的 Web API Controller）通过依赖注入获取健康数据。
4. 可考虑增加一个轻量级的 HTTP Endpoint（或通过 SignalR 推送），返回当前健康快照，方便前端实时展示系统状态。

此项工作不属于 C 阶段的必须完成项，但属于系统生产化后的重要可观测性增强，建议在进入 B 阶段（工件关联）前或 B 阶段中期安排实施。

## 21. B阶段规划：通用产品/工件管理与关联（2026-07-08 新增）

### 21.1 B阶段目标

B阶段的核心目标是构建一个**具备较强通用性和扩展性**的产品/工件管理模块，实现采集数据与生产对象的可追溯绑定。

**关键约束与设计原则：**
- 系统未来可能扩展到多条产线，不同产线对“产品/工件”的定义差异可能较大。
- 产品管理模块不能硬编码“批号-型号-焊缝号”这类固定字段，必须支持灵活扩展。
- 产品（工件）应能**独立于主会话存在**，RecordingWindow 和 EventSnapshot 也可以直接绑定产品，以应对未来业务的不确定性。

### 21.2 主会话策略确认

- **一个设备同一时间只允许存在一个活跃的主会话（MainSession）**。
- 不同设备之间可以同时存在多个主会话，互不影响。
- 该策略与当前 `EventTriggerEngine` 中的实现保持一致（按 `DeviceName` 维度判断）。

### 21.3 产品管理模块设计思路（通用性优先）

为支持多产线和未来扩展，产品管理模块采用以下设计思路：

#### 核心设计原则
- **产品类型与产品实例分离**：通过 `product_types` 定义不同产线的产品结构。
- **属性动态化**：使用 `product_attribute_definitions` + `product_attribute_values` 实现灵活属性存储，避免硬编码字段。
- **绑定关系轻量化**：`production_cycle_sessions` 和 `event_snapshots` 只存储 `product_id`，通过关联获取完整产品信息。
- **产品可独立绑定**：产品不仅可以绑定到主会话（ProductionCycleSession），也可以直接绑定到 RecordingWindow 和 EventSnapshot，满足未来复杂业务场景。

#### 推荐表结构思路

```sql
-- 产品类型定义（不同产线可定义不同产品结构）
product_types (
    id BIGINT PRIMARY KEY AUTO_INCREMENT,
    name VARCHAR(100) NOT NULL,
    description VARCHAR(500),
    line_name VARCHAR(100),           -- 所属产线
    created_at DATETIME DEFAULT CURRENT_TIMESTAMP
);

-- 产品属性定义（该产品类型包含哪些属性）
product_attribute_definitions (
    id BIGINT PRIMARY KEY AUTO_INCREMENT,
    product_type_id BIGINT NOT NULL,
    attribute_key VARCHAR(100) NOT NULL,     -- 如：batch_no, model, weld_seam_no, serial_no
    attribute_name VARCHAR(100) NOT NULL,    -- 中文展示名称
    data_type VARCHAR(50) DEFAULT 'string',  -- string/int/decimal/datetime
    is_required TINYINT(1) DEFAULT 0,
    display_order INT DEFAULT 0,
    created_at DATETIME DEFAULT CURRENT_TIMESTAMP
);

-- 产品实例（具体的一次生产工件）
products (
    id BIGINT PRIMARY KEY AUTO_INCREMENT,
    product_type_id BIGINT NOT NULL,
    product_code VARCHAR(100),               -- 可选的业务唯一编码
    status VARCHAR(50) DEFAULT 'Running',
    start_time DATETIME,
    end_time DATETIME,
    created_at DATETIME DEFAULT CURRENT_TIMESTAMP
);

-- 产品的动态属性值
product_attribute_values (
    id BIGINT PRIMARY KEY AUTO_INCREMENT,
    product_id BIGINT NOT NULL,
    attribute_definition_id BIGINT NOT NULL,
    attribute_value VARCHAR(500),
    created_at DATETIME DEFAULT CURRENT_TIMESTAMP
);
```

### 21.4 绑定关系设计

- `production_cycle_sessions` 增加 `product_id` 字段（可为空，支持产品独立存在）。
- `event_snapshots` 增加 `product_id` 字段（支持 RecordingWindow / EventSnapshot 直接绑定产品）。
- 一个产品可以同时被主会话和多个 RecordingWindow 引用。
- 通过 `product_id` 可向上追溯产品类型、属性定义和具体属性值。

### 21.5 B阶段实施计划（建议顺序）

| 子阶段 | 内容 | 说明 |
|--------|------|------|
| B1 | 产品管理基础表结构设计与 Entity 创建 | `product_types`、`product_attribute_definitions`、`products`、`product_attribute_values` |
| B2 | `ProductionCycleSession` 与产品关联 | 在 `production_cycle_sessions` 表增加 `product_id` 字段及相关逻辑 |
| B3 | RecordingWindow / EventSnapshot 支持直接绑定产品 | 修改 `EventSnapshotEntity` 及相关创建逻辑 |
| B4 | 产品属性读写服务封装 | 提供通用的产品属性查询与写入接口 |
| B5 | 主会话与 RecordingWindow 启动时产品绑定逻辑 | 在触发规则或业务事件中支持传入/创建产品 |
| B6 | 数据查询与追溯能力 | 支持按产品维度查询 InfluxDB 和 MySQL 中的历史数据 |

### 21.6 设计亮点与扩展性考虑

- 产品模型不绑定具体业务字段，未来无论产线使用“批号-型号-焊缝号”还是“工单号+序列号”，都能通过属性定义灵活支持。
- 支持产品独立于主会话存在，RecordingWindow 可直接绑定产品，满足复杂过程记录需求。
- 为后续多产线部署、产品追溯报表、焊缝级安全范围配置等功能奠定基础。


### 21.7 实际实现进展（2026-07-08 更新，对比规划与代码）

**对比说明**：
原第21章为规划设计，本次更新记录已实际落地到 GitHub 代码中的内容。

#### 已完成内容

- **B1 产品管理基础表结构**：已创建 `product_types`、`product_attribute_definitions`、`products`、`product_attribute_values` 四张表及对应 Entity（`ProductType`、`ProductAttributeDefinition`、`Product`、`ProductAttributeValue`）。
- **B2/B3 绑定字段添加**：已在 `production_cycle_sessions` 和 `event_snapshots` 表增加 `product_id` 字段（通过 ALTER TABLE + Entity `[Column("product_id")]` 映射完成）。
- **产品绑定服务**：已实现 `IProductBindingService` 接口及 `ProductBindingService` 实现，包含：
  - `BindProductToSessionAsync(string sessionId, long productId, string source)`
  - `BindProductToRecordingWindowAsync(long snapshotId, long productId, string source)`
  - `GetCurrentProductIdByDeviceAsync(string deviceName)`（支持从活跃主会话继承）
- **RecordingWindow 支持产品绑定**：
  - `RecordingWindow` 类新增 `ProductId` 属性。
  - `StartRecordingWindowAsync` 支持可选 `productId` 参数，并实现**自动继承主会话产品**逻辑。
  - RecordingWindow 可**独立于 MainSession** 启动，符合规划中“产品可独立绑定”的要求。
- **MainSession 支持产品绑定**：`CreateNewSessionAsync` 已支持 `long? productId` 参数，并在 `ProcessSignalChangedEventAsync` 调用处同步更新。
- **DI 与服务注册**：`IProductBindingService` 已注册为 Scoped 服务。

#### 重要决策记录（与原规划对比）

- 采用 `[Column("product_id")]` 特性快速映射列名（而非立即创建完整 Configuration 类），属于临时救急方案，后续建议补全 Fluent API Configuration。
- 产品绑定采用“延迟绑定 + 继承”策略：RecordingWindow 启动时若未传入 productId，则自动尝试从当前设备活跃 MainSession 继承，符合“支持独立存在 + 继承”双重需求。
- 引入 `IActiveSessionStore` 尝试进行内存优化（当前主要仍依赖数据库查询，后续可进一步完善）。

#### 待完成 / 规划中内容

- B4 产品属性读写服务封装（通用查询接口）
- B5 更完整的外部绑定调用示例（扫码枪、第三方系统 Web API Controller 示例）
- B6 数据查询与追溯能力（按 product_id 关联 InfluxDB + MySQL 历史数据）
- 产品创建逻辑（当外部未传入产品时是否自动创建占位产品）

#### 当前代码与规划一致性评估

- **高度一致**：产品独立绑定、RecordingWindow 继承主会话产品、一个设备只允许一个 MainSession 的策略均已落地。
- **部分差异**：原规划建议使用完整 Configuration 类 + Fluent API，目前为快速修复使用了 `[Column]` 特性，属于可接受的临时方案。
- **扩展性良好**：当前设计已为多产线、不同产品定义预留了空间，符合 B 阶段“通用性优先”的核心目标。

**建议下一步**：
1. 补全 `ProductionCycleSessionEntityConfiguration` 和 `EventSnapshotEntityConfiguration`（推荐做法）。
2. 实现外部产品绑定 Web API 示例（便于扫码枪 / MES 系统调用）。

可以，以下内容可直接追加到现有开发文档末尾。

---

## 22. B阶段产品关联能力阶段总结与下一步规划（2026-07-10 更新）

### 22.1 本阶段总体进展

在第21章原有设计基础上，当前已经完成产品管理基础模型、主会话与 RecordingWindow 产品绑定、动态属性查询、触发规则读取产品参数，以及外部 Web API 接入等核心工作。

当前产品关联能力已覆盖以下主要业务场景：

1. 扫码枪或第三方系统通过 Web API 创建/查询产品，并绑定到主会话或 RecordingWindow。
2. MainSession 启动时，从机器人信号中读取产品标识参数，查询数据库中的已有产品并绑定。
3. RecordingWindow 启动时，从机器人信号中读取产品标识参数，查询已有产品并绑定到窗口。
4. RecordingWindow 未配置产品获取策略时，自动继承当前活跃主会话的产品。

其中，场景2、场景3和场景4已经完成实际运行验证。

需要特别明确的是：**机器人信号触发后的默认行为是查询并匹配数据库中已有产品，而不是自动创建新产品。**

产品一般应由以下方式提前创建：

- MES系统提前下发；
- 扫码枪调用 Web API 创建或登记；
- 前端人工创建；
- 其他第三方生产管理系统导入。

机器人触发信号只负责提供批号、型号、工单号、焊缝号等产品识别信息，再根据这些动态属性查询并绑定已有产品，从而避免重复创建产品。

---

### 22.2 B1：产品管理基础表结构与 Entity（✅ 已完成）

已完成以下四张产品管理基础表：

- `product_types`
- `product_attribute_definitions`
- `products`
- `product_attribute_values`

已创建对应实体：

- `ProductType`
- `ProductAttributeDefinition`
- `Product`
- `ProductAttributeValue`

已创建并补充以下 Entity Framework Configuration：

- `ProductTypeConfiguration`
- `ProductAttributeDefinitionConfiguration`
- `ProductConfiguration`
- `ProductAttributeValueConfiguration`

Configuration 中已补充数据库下划线字段映射，例如：

- `CreatedAt` → `created_at`
- `ProductTypeId` → `product_type_id`
- `ProductCode` → `product_code`
- `AttributeDefinitionId` → `attribute_definition_id`

本次补充解决了 EF Core 查询时出现以下错误的问题：

```text
Unknown column 'p.CreatedAt' in 'field list'
```

当前产品实体与 MySQL 字段命名已经能够正确对应。

---

### 22.3 B2：ProductionCycleSession 与产品关联（✅ 已完成）

`production_cycle_sessions` 已增加可空字段：

```sql
product_id BIGINT NULL
```

`ProductionCycleSessionEntity` 已增加：

```csharp
public long? ProductId { get; set; }
public Product? Product { get; set; }
```

MainSession 创建方法已经支持传入产品：

```csharp
CreateNewSessionAsync(
    SignalChangedEvent signalEvent,
    TriggerRule rule,
    long? productId = null)
```

当前支持以下两种主会话绑定方式：

- 主会话创建时直接传入 `productId`；
- 主会话创建后，通过扫码枪、第三方系统或 RecordingWindow 延迟绑定产品。

一个设备同一时间仍然只允许存在一个活跃 MainSession，不同设备之间可以分别存在独立的 MainSession。

---

### 22.4 B3：RecordingWindow / EventSnapshot 产品绑定（✅ 已完成）

`event_snapshots` 已增加可空字段：

```sql
product_id BIGINT NULL
```

`EventSnapshotEntity` 已增加：

```csharp
public long? ProductId { get; set; }
public Product? Product { get; set; }
```

内存中的 `RecordingWindow` 已增加：

```csharp
public long? ProductId { get; set; }
```

`StartRecordingWindowAsync` 已支持可选的 `productId` 参数。

当前 RecordingWindow 支持以下产品绑定方式：

1. 调用方法时直接传入 `productId`；
2. 根据触发规则读取机器人参数并查询匹配产品；
3. 继承当前主会话的产品；
4. RecordingWindow 创建后，通过外部 API 延迟绑定产品；
5. 在不存在主会话时，独立绑定产品。

一个产品可以同时被一个或多个 MainSession、RecordingWindow 和 EventSnapshot 引用，符合复杂生产流程下的追溯要求。

---

### 22.5 B4：产品属性读写和匹配服务（✅ 核心功能已完成）

已新增：

- `IProductManagementService`
- `ProductManagementService`

当前已实现的主要能力包括：

```csharp
CreateProductAsync(...)
CreateOrGetByCodeAsync(...)
GetByCodeAsync(...)
GetByIdAsync(...)
GetAttributesAsync(...)
SetAttributesAsync(...)
UpdateStatusAsync(...)
FinishProductAsync(...)
FindByAttributesAsync(...)
FindSingleByAttributesAsync(...)
```

#### 产品创建与查询职责划分

当前明确区分两类业务：

**外部产品登记场景**

扫码枪、MES、前端或第三方系统可以调用：

```csharp
CreateProductAsync(...)
CreateOrGetByCodeAsync(...)
```

用于创建或幂等获取产品。

**设备触发匹配场景**

MainSession 或 RecordingWindow 被信号触发后调用：

```csharp
FindByAttributesAsync(...)
FindSingleByAttributesAsync(...)
```

根据机器人提供的产品属性查询已有产品，默认不自动创建新产品。

#### 动态属性匹配

当前支持使用任意属性组合查询产品，例如：

```json
{
  "TestNum": "1122334464"
}
```

或者：

```json
{
  "batch_no": "20260710",
  "model": "Model-A",
  "weld_seam_no": "001"
}
```

因此产品匹配逻辑没有硬编码批号、型号或焊缝号，仍然保持通用动态属性设计。

#### 多个产品匹配策略

当前支持以下匹配策略：

- `First`：取第一个匹配产品；
- `Latest`：取最新创建的匹配产品；
- `Error`：匹配到多个产品时拒绝绑定。

#### 未找到产品处理策略

当前触发规则支持以下处理策略：

- `Error`：记录错误，不绑定产品；
- `Ignore`：忽略并继续创建会话或窗口；
- `CreatePlaceholder`：创建占位产品。

对于正式生产环境，建议默认使用 `Error` 或 `Ignore`。除非业务明确允许，否则不建议由设备触发规则自动创建产品。

---

### 22.6 B5：产品注入与绑定场景（🔄 核心场景已完成）

#### 场景1：扫码枪或第三方系统绑定

已经新增 Web API 支持，并将项目从纯 Worker Service 调整为：

```text
ASP.NET Core Web API + BackgroundService
```

当前已提供以下接口：

```text
POST /api/products/bind-to-session
POST /api/products/bind-to-recording-window
GET  /api/products/{productCode}
```

该场景支持：

1. 根据产品编码查询或创建产品；
2. 写入动态产品属性；
3. 将产品绑定到 MainSession；
4. 将产品绑定到 RecordingWindow。

Web API 基础调用链已实现，后续仍需要补充正式的接口验收、参数校验、鉴权和幂等测试。

#### 场景2：MainSession 启动时查询并绑定产品（✅ 已测试）

触发流程如下：

```text
MainSession 触发信号上升沿
    ↓
读取 parameter_mapping 中配置的机器人信号
    ↓
生成动态属性查询条件
    ↓
在 products + product_attribute_values 中查询已有产品
    ↓
将匹配到的 product_id 写入 production_cycle_sessions
```

该场景已经完成实际运行验证。

#### 场景3：RecordingWindow 启动时查询并绑定产品（✅ 已测试）

触发流程如下：

```text
RecordingWindow 触发信号上升沿
    ↓
读取机器人中的产品标识参数
    ↓
查询已有产品
    ↓
将 product_id 写入 event_snapshots
    ↓
如果当前主会话尚未绑定产品，可选择回写主会话
```

该场景已经完成实际运行验证。

为了避免错误覆盖，建议仅在 MainSession 当前 `ProductId` 为空时执行回写。如果主会话已经绑定其他产品，应拒绝覆盖并记录异常。

#### 场景4：RecordingWindow 继承主会话产品（✅ 功能已测试，日志待优化）

当以下两个字段为 `NULL` 时：

```text
product_acquisition_strategy = NULL
parameter_mapping = NULL
```

RecordingWindow 不主动读取机器人参数，而是继承当前活跃 MainSession 的产品。

当前继承功能已经运行正常，但仍存在一条误导性警告：

```text
产品获取策略解析失败或未指定 ProductTypeId
```

该警告并不代表绑定失败，而是因为未配置产品获取策略时，代码仍进入了策略解析方法。

后续需要调整为：

```text
如果 ProductAcquisitionStrategy 为空：
    不调用 AcquireProductFromParametersAsync
    直接尝试继承 MainSession.ProductId
```

建议同时在日志中明确记录产品来源：

```text
ProductSource=外部绑定
ProductSource=主会话触发匹配
ProductSource=RecordingWindow触发匹配
ProductSource=继承主会话
ProductSource=未绑定
```

---

### 22.7 触发规则产品获取配置（✅ 已完成）

`trigger_rules` 已增加：

```sql
product_acquisition_strategy JSON NULL
parameter_mapping JSON NULL
```

配置示例：

```json
{
  "type": "ReadFromRobot",
  "onNotFound": "Error",
  "matchStrategy": "Latest",
  "productTypeId": 1
}
```

参数映射示例：

```json
[
  {
    "attributeKey": "TestNum",
    "signalConfigId": 96
  }
]
```

`TriggerRuleEntity` 和 `TriggerRule` 已增加对应属性，并在 `LoadTriggerRulesFromDatabaseAsync` 中完成字段加载。

参数映射反序列化时，已通过 `JsonPropertyName` 显式映射 JSON 字段：

```csharp
private class ParameterMapping
{
    [JsonPropertyName("attributeKey")]
    public string AttributeKey { get; set; } = string.Empty;

    [JsonPropertyName("signalConfigId")]
    public long SignalConfigId { get; set; }
}
```

该修改解决了 JSON 中 camelCase 字段无法正确映射到 C# PascalCase 属性的问题。

---

### 22.8 当前B阶段完成度评估

| 子阶段 | 内容 | 当前状态 |
|---|---|---|
| B1 | 产品基础表、Entity、Configuration | ✅ 已完成 |
| B2 | MainSession 与产品关联 | ✅ 已完成 |
| B3 | RecordingWindow / EventSnapshot 与产品关联 | ✅ 已完成 |
| B4 | 产品属性创建、读写和组合查询 | ✅ 核心功能已完成 |
| B5 | MainSession / RecordingWindow 产品注入和绑定 | 🔄 核心场景已完成，工程化收尾中 |
| B6 | 产品数据查询与完整追溯 | ❌ 尚未实现 |

当前B阶段核心业务链路已经基本打通，但尚未形成完整的产品追溯查询闭环。

---

### 22.9 当前待完成和待优化内容

#### 22.9.1 B5工程化收尾

需要继续完成：

1. 修复场景4未配置策略时产生的误导性警告；
2. 完整验收扫码枪和第三方系统 Web API；
3. 增加请求参数校验；
4. 增加重复绑定和覆盖绑定规则；
5. 明确已结束会话是否允许补绑定产品；
6. 明确已归档 RecordingWindow 是否允许补绑定产品；
7. 增加 Web API 鉴权、访问控制和调用审计；
8. 验证 `ActiveSessionStore` 与数据库之间的一致性。

#### 22.9.2 产品数据完整性

建议补充以下数据库约束：

```sql
-- 同一产品类型下，属性Key不能重复
UNIQUE KEY uk_product_type_attribute (
    product_type_id,
    attribute_key
);

-- 同一个产品的同一个属性只能有一条值
UNIQUE KEY uk_product_attribute_value (
    product_id,
    attribute_definition_id
);

-- 产品编码唯一性根据业务决定
UNIQUE KEY uk_product_type_code (
    product_type_id,
    product_code
);
```

还应逐步补充产品表之间的外键约束，并明确删除策略。

#### 22.9.3 产品属性校验

`SetAttributesAsync` 后续需要根据属性定义校验：

- `is_required` 是否满足；
- `data_type` 是否正确；
- 未定义属性是否允许写入；
- 字符串长度是否超过限制；
- 数字、日期等类型能否正确转换。

#### 22.9.4 产品状态机

当前产品状态仍然是普通字符串，建议统一定义：

```text
Created
Running
Finished
Aborted
Failed
Pending
```

并限制状态转换，例如：

```text
Created → Running
Running → Finished
Running → Aborted
Running → Failed
Pending → Created
```

#### 22.9.5 产品属性查询性能

当前动态属性匹配在数据量较小时可以正常工作，但如果 `FindByAttributesAsync` 先加载大量产品及属性到内存再匹配，后续数据量增大时会出现性能问题。

正式生产前应改为数据库端匹配，建议使用：

- 多个 `EXISTS` 子查询；
- `GROUP BY + HAVING COUNT`；
- 动态构建 EAV 查询条件；
- 对高频业务字段增加专用索引；
- 必要时增加产品检索索引表。

---

### 22.10 下一步工作：B6产品数据查询与追溯

下一阶段应优先实现 B6，使产品管理模块形成完整闭环。

#### B6.1 产品完整信息查询

支持根据以下条件查询产品：

- `product_id`
- `product_code`
- 产品类型
- 动态属性组合
- 创建时间范围
- 产品状态

返回内容包括：

- 产品基本信息；
- 产品类型；
- 动态属性；
- 关联主会话；
- 关联 RecordingWindow；
- 关联 EventSnapshot。

#### B6.2 MySQL业务数据追溯

根据 `product_id` 查询：

```text
products
    ↓
production_cycle_sessions
    ↓
event_snapshots
```

形成产品生命周期时间线：

```text
产品创建
→ 主会话启动
→ RecordingWindow开始
→ RecordingWindow结束
→ 告警或事件发生
→ 主会话结束
→ 产品完成
```

#### B6.3 InfluxDB时序数据追溯

InfluxDB 产品追溯需要同时考虑两类关联：

1. MainSession 数据通过 `session_id` 查询；
2. RecordingWindow 数据通过 `snapshot_id` 查询。

推荐查询流程：

```text
根据 product_id 查询 MySQL
    ↓
获取关联的 session_id 列表
    ↓
获取关联的 snapshot_id 列表
    ↓
根据 session_id / snapshot_id 查询 InfluxDB
    ↓
合并为产品完整时序数据
```

对于独立于 MainSession 存在的 RecordingWindow，必须使用 `snapshot_id` 查询，不能只依赖 `session_id`。

#### B6.4 建议新增服务

```csharp
public interface IProductTraceabilityService
{
    Task<ProductTraceReport> GetFullTraceAsync(
        long productId,
        CancellationToken cancellationToken = default);

    Task<List<ProductionCycleSessionEntity>> GetSessionsAsync(
        long productId,
        CancellationToken cancellationToken = default);

    Task<List<EventSnapshotEntity>> GetEventSnapshotsAsync(
        long productId,
        CancellationToken cancellationToken = default);

    Task<List<TimeSeriesDataPoint>> GetTimeSeriesDataAsync(
        long productId,
        List<string>? signalNames = null,
        CancellationToken cancellationToken = default);
}
```

#### B6.5 建议新增API

```text
GET /api/products/{productId}/trace
GET /api/products/{productId}/sessions
GET /api/products/{productId}/snapshots
GET /api/products/{productId}/time-series
```

查询时应支持：

- 时间范围；
- 信号名称过滤；
- 设备过滤；
- 分页；
- 最大返回点数限制；
- 聚合间隔；
- 是否包含完整 `snapshot_data`。

---

### 22.11 推荐实施顺序

下一步建议按以下顺序推进：

| 顺序 | 工作内容 | 优先级 |
|---|---|---|
| 1 | 修复场景4空策略产生的误导性警告 | P0 |
| 2 | 完成场景1外部API完整验收 | P0 |
| 3 | 增加重复绑定、覆盖绑定和已结束会话绑定规则 | P1 |
| 4 | 补充产品属性和数据库唯一性校验 | P1 |
| 5 | 实现 `IProductTraceabilityService` | P1 |
| 6 | 实现 MySQL 产品生命周期查询 | P1 |
| 7 | 实现基于 `session_id` 和 `snapshot_id` 的 InfluxDB 查询 | P1 |
| 8 | 新增产品追溯 Web API | P1 |
| 9 | 优化 EAV 属性匹配查询性能 | P2 |
| 10 | 增加产品状态机、审计记录和 API 鉴权 | P2 |

---

### 22.12 当前阶段结论

截至当前，B阶段已经完成产品管理与采集业务之间的核心关联能力：

- 产品结构支持动态定义；
- 产品可以独立存在；
- 产品可以绑定到 MainSession；
- 产品可以绑定到 RecordingWindow 和 EventSnapshot；
- 支持扫码枪和第三方系统外部绑定；
- 支持设备触发时读取参数并匹配已有产品；
- 支持 RecordingWindow 继承主会话产品；
- 不同产线可以通过产品类型和动态属性定义不同的产品结构。

当前主要缺失的是产品历史数据查询与完整追溯能力，即 B6。

因此，下一阶段应在完成 B5 工程化收尾后，立即开始实现：

```text
产品 → 主会话 → RecordingWindow / EventSnapshot → InfluxDB时序数据
```

的完整追溯查询链路。
4. 继续推进 B4~B6 子阶段。

---
（以上为新增内容，追加于原第21章末尾）
