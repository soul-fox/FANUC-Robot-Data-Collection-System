# FANUC 机器人数据采集系统 - 项目状态

> 阅读说明：第 1~8 节是"当前状态"，随代码同步更新；第 9 节起是历史开发日志，按时间累积，保留当时的决策与结论，**不代表当前实现**。最近一次全局对账见第 27 节。

## 1. 架构决策（已锁定）

- 单机 Windows 工控机（Windows 10/11 IoT Enterprise LTSC），一个进程同时承担 Web API 与采集宿主。
- 后端：.NET 8（`Microsoft.NET.Sdk.Web`），两种运行形态——开发用 `dotnet run`，生产装成 Windows 服务（`builder.Host.UseWindowsService()`）。
- 前端：Vue 3 + Vite，独立仓库 `fanuc-dashboard`，单独静态托管并反代 `/api`、`/hubs`、`/media`；**后端不托管 SPA**。
- 存储分工：MySQL 8.0 存配置、事件、工单、工艺与人员；InfluxDB 2.x 存时序（measurement `robot_signal`，bucket `robot_data`）。
- 机器人通信：FANUC 走 FRRJIF（`Lib/RobotInterfaceDotNet.dll`，STA 线程串行），西门子走 S7netplus。
- 实时通道：SignalR `/hubs/datacollection`，按 `device:{设备名大写}` 分组推送。
- 鉴权：管理端 JWT（`admin_users`），上游接口 `Upstream.ApiKey`，`AdminAuth.EnforceAllApi` 默认 `false`，仅 `/api/admin/**` 强制。
- 多设备优先：禁止把界面、API、表、采集逻辑写死成 FANUC，约束见 `.cursor/rules/multi-device-architecture.mdc`。

## 2. 进程模型与后台任务

`Program.cs` 的启动顺序：构建宿主 → 注册依赖 → `WaitForDatabaseReadyAsync`（最长 60s 探 MySQL）→ `await triggerEngine.StartAsync`（失败 fail-fast，退出码 1）→ 启动 HTTP 管道。

| 后台任务 | 职责 |
|----------|------|
| `Worker` | 保活循环；每 30s 对比"启用设备"与"运行中设备"做差异补启 |
| `DeviceCollectionOrchestrator` | 每设备一个采集任务，热启停；异常退出后 5s 重建，连续 10 次失败标记放弃 |
| `QueuedTimeSeriesWriter` | 有界队列落 Influx；失败重入队、熔断、降采样、spool 落盘与回灌；停机排空 |
| `InfluxDbRetentionEnsureService` | 按配置校准 bucket 保留期（`RetentionApply=false` 时只告警不改桶） |
| `InfluxDbCleanupService` | 停机时释放 Influx 客户端 |
| `HealthMetricsService` | 30s 汇总一次设备与系统指标 |
| `DeviceHeartbeatHostedService` | 按设备写心跳信号（墙钟对齐、跳拍、独立连接通道） |
| `WorkOrderPullHostedService` | 定时从上游拉工单 |
| `HttpNotifyActionQueue` | 规则动作里的 HTTP 通知异步队列 |
| `BigScreenRecordEngine` / `BigScreenProductionEngine` | 大屏记录采样、产量统计与日结 |

故障语义：关键后台任务抛未捕获异常 → `HostOptions.BackgroundServiceExceptionBehavior=StopHost` → 宿主停止；`BackgroundServiceFaultExitCodeLoggerProvider` 依据 Host 的故障日志把退出码置 1，供 SCM 的 failure 策略拉起（`sc failure ... actions= restart/5000/restart/30000/restart/60000`，装服务脚本已内置）。

## 3. 模块清单

| 域 | 控制器（`/api/...`） | 关键服务 | 主要表 |
|----|----------------------|----------|--------|
| 设备与信号 | `config` | `DeviceConfigurationService`、`DeviceCollectionOrchestrator`、`DeviceSignalMapper` | `device_configs`、`signal_fanucconfigs`、`signal_siemens_configs` |
| 采集 | —（无 HTTP） | `FanucCollector`、`FanucCommunication`、`SiemensCollector` | —（读配置写 Influx） |
| 事件与联动 | `config/trigger-rules`、`config/action-flows` | `EventTriggerEngine`、`TriggerActionDispatcher`、19 个 `ITriggerActionHandler`、`ActionFlowExecutor` | `trigger_rules`、`action_flows` |
| 会话与快照 | —（由引擎写入） | `EventTriggerEngine`、`AlarmService` | `production_cycle_sessions`、`event_snapshots` |
| 产品与追溯 | `products`、`traceability/products`、`config/product-match-profiles` | `ProductManagementService`、`ProductBindingService`、`ProductMatchService`、`ProductTraceabilityService` | `product_types`、`product_attribute_definitions`、`products`、`product_attribute_values`、`product_match_profiles`、`product_match_rules` |
| 工单 | `work-orders`、`upstream/work-orders`、`config/work-order-*` | `WorkOrderManagementService`、`WorkExecutionService`、`WorkOrderReceiveService`、`WorkOrderPlanService`、`WorkOrderImportMappingService`、`WorkIntakeService`、`WorkOrderAttributeCompute` | `work_orders`、`work_order_attribute_values`、`work_order_reports`、`work_order_types`、`stations`、`production_lines`、`work_order_plan_*`、`work_intake_profiles`、`work_order_import_profiles` |
| 工艺 | `config/process-sheets`、`config/segment-process-libraries`、`config/lookup-tables` | `ProcessSheetService`、`SegmentProcessService`、`LookupTableService`、`MatchPlaceholder` | `process_sheets`、`process_sheet_*`、`segment_process_*`、`lookup_tables`、`lookup_*` |
| 机器人写入 | `devices/{deviceName}/write` | `RobotWriteService` | —（审计走日志） |
| 报警 | `alarms` | `AlarmService` | `event_snapshots`（`is_alarm` 标记） |
| 大屏 | `config/big-screens`、`big-screen/*` | `BigScreenConfigService`、`BigScreenRecordQueryService`、`BigScreenInspectionService`、`BigScreenMaintenanceService`、`ProductionStatService`、`BigScreenProductionCycleService` | `big_screens`、`big_screen_widget_states`、`big_screen_record_sessions`、`big_screen_record_samples`、`big_screen_inspection_records`、`big_screen_maintenance_records`、`big_screen_action_logs`、`big_screen_production_cycles`、`production_stat_dailies`、`big_screen_widget_value_dailies` |
| 子前端 / 线边 | `config/sub-frontends`、`sub-frontends/*` | `SubFrontendService`、`SubFrontendWidgetStateService` | `sub_frontends`、`sub_frontend_widget_states` |
| 人员与运维 | `auth`、`admin/users`、`health`、`modules`、`files` | `AdminAuthService`、`HealthMetricsService`、`FileStorageService` | `admin_users`；配置与结果见接口 |

## 4. 配置与数据库

- 建库脚本：`src/FanucDataCollector/SQL/DB.sql`（核心表）+ 47 个 `20*.sql` 增量脚本，由 `deploy/db-migrate.ps1` 按 `schema_version` 顺序执行；首次接管既有库用 `-BaselineExisting`。
- 根目录 `SQL/` 另存若干历史脚本（大屏相关），**不在迁移扫描路径内**，新库请以 `src/FanucDataCollector/SQL` 为准。
- `op_log`（操作审计）、`admin_users.capabilities_json`、`admin_users.allowed_device_names_json` 已建表/建列，**代码尚未接线**，属预留。

## 5. 完成度（2026-12-05）

| 模块 | 状态 |
|------|------|
| 采集（FANUC / S7）、断线重连、热启停、心跳、看门狗 | ✅ 完成 |
| 时序写入可靠性（队列/重入队/熔断/降采样/spool/停机排空） | ✅ 完成 |
| 事件触发（三类用途 + 报警阈值 + 动作流 + 按设备分片） | ✅ 完成 |
| 产品 EAV、匹配、追溯、`traceMode` | ✅ 完成（产品类型编辑/删除为前端空实现） |
| 工艺参数表、分段工艺、中间表、暂存筛选 | ✅ 完成 |
| 工单、收单四通道、报工、计划、导入映射 | ✅ 完成（开工不下发工艺、报工无并发控制，见第 27 节） |
| 大屏、子前端、线边操作台 | ✅ 完成 |
| 管理端登录与页面权限 | ✅ 完成（接口级权限位未接线） |
| Windows 服务化与自愈 | ✅ 完成（新增包 + failure 策略 + 退出码） |
| 可观测性 | 🟡 接口齐全（`/api/health/system` 已含 writer 与引擎状态），无外发告警 |
| 全局 API 鉴权 | ⚠️ 默认关闭（`EnforceAllApi=false`），业务 API 内网可匿名调用 |
| 多品牌扩展 | 🟡 FANUC + SIEMENS_S7 已落地；Modbus 未实现 |

## 6. 开放问题

- FRRJIF 正版授权、现场信号清单、批号/焊缝号来源仍按项目逐台确认。
- 内网匿名可写：`EnforceAllApi=false` 时 `/api/devices/{name}/write` 无鉴权，需按现场网络策略决定是否开启。
- 信号 ID 无外键：整表替换与自增归零会静默打断触发规则/工艺表引用。
- 无进程级 hang 探测：`sc failure` 只在进程退出时触发，采集线程卡死需外部探针配合 `/api/health/quick-check`。

## 7. 新设备扩展原则

新增设备类型（已在西门子 S7 上验证过一遍完整路径），要动的地方固定为：

1. `Options/<类型>/<类型>Config.cs` 与 `<类型>SignalConfig.cs`（设备主表复用 `device_configs`，信号单独建表）。
2. `Data/Configurations/` 补 EF 配置，`DeviceCollectionDbContext` 补 `DbSet`。
3. `Services/DeviceSignalMapper.cs` 补 `From*` / `ApplyTo*` 两个方向。
4. `Services/<类型>/` 实现通信与 `IDeviceCollector`，在 `DeviceCollectorFactory` 分支。
5. `ConfigController` 的设备/信号 CRUD 按 `DeviceType` 路由到对应 DbSet，不支持的类型返回明确错误。
6. 前端 `src/constants/deviceAddressTypes.ts` 补地址类型、数据类型、端口默认值与写入白名单。
7. `SQL/` 补建表脚本；日志与 API 响应标注设备类型。

## 8. 如何添加新设备（西门子 S7 为参照实现）

西门子 S7 的落地顺序就是标准模板，照抄即可：

| 步骤 | 落点 | 说明 |
|------|------|------|
| 1 | `Options/Siemens/SiemensConfig.cs`、`SiemensSignalConfig.cs` | 设备继承 `DeviceConfigDto`，信号含 `DbNumber/StartByte/BitIndex/DataType/Length/Enable` |
| 2 | `Data/Configurations/SiemensSignalConfigConfiguration.cs` | `ToTable("signal_siemens_configs")`，列名与实体一一对应 |
| 3 | `DeviceCollectionDbContext` | 加 `DbSet<SignalSiemensConfig>` |
| 4 | `Services/DeviceSignalMapper.cs` | `FromSiemens` / `ApplyToSiemens`（`Enable` 在西门子侧是真字段） |
| 5 | `Services/Siemens/SiemensCommunication.cs` + `SiemensCollector.cs` | 连接、批量读、写入、超时与重连 |
| 6 | `Services/DeviceCollectorFactory.cs` | 按 `DeviceType` 返回对应 Collector |
| 7 | `ConfigController` | 信号 CRUD 按设备类型分流；单条删改要求带 `deviceType` |
| 8 | 前端 | `deviceAddressTypes.ts` 补枚举，信号编辑弹窗补字段 |
| 9 | `SQL/` | 建表脚本 + 必要索引 |

约定：不在 FANUC 信号实体上堆其它品牌专用字段；触发规则、会话、产品通过设备名与信号 ID 关联，不感知品牌。

### 8.1 西门子 S7 落地说明（2026-08-11 MVP 已完成）

| 项 | 说明 |
|----|------|
| 库 | **S7netplus**（纯托管） |
| 设备类型 | `device_configs.deviceType = SIEMENS_S7`；可空列 `rack` / `slot`（默认 0/1） |
| 信号表 | `signal_siemens_configs`（独立表，勿混入 Fanuc） |
| 地址区 | DB / I / Q / M |
| 数据类型 | Bool / Int / DInt / Real |
| SQL | `SQL/20260811_siemens_s7_signals.sql` |
| 采集 | `SiemensPlcManager` + `SiemensCollector`；多 PLC 按 `deviceName` 隔离连接 |
| 写入 | `/api/devices/{deviceName}/write` 按类型分发；capabilities 返回 DB/I/Q/M + 数据类型 |
| 配置 API | 信号 CRUD 按 `DeviceType` 路由 Fanuc / Siemens；统一 DTO `DeviceSignalDto` |
| 触发规则 | 加载时 Join Fanuc 或 Siemens 信号表（`DeviceType=SIEMENS_S7`） |
| 工艺 | 参数可绑定 Siemens `signalConfigId`；下发写走 S7 分支 |
| 前端 | `constants/deviceAddressTypes.ts` + `useDeviceAddressOptions`；信号/写入/工艺/报警按设备类型切换地址下拉 |

**部署注意：** 执行 SQL 脚本后重启采集服务；西门子默认端口 **102**。

### 8.2 工艺参数表（按设备表格 · 2026-08-13 主路径）

| 项 | 说明 |
|----|------|
| 定位 | **工艺主路径**：按设备维护多张表；列=参数名+写入地址；行=产品属性全等条件+数值 |
| SQL | `SQL/20260813_process_sheets.sql`（`process_sheets` / columns / rows / conditions / cells） |
| API | `/api/config/process-sheets`、`.../grid`；运行时 `/api/process-sheets/match`、`/download` |
| 服务 | `IProcessSheetService`（命名空间 `Services.Sheets`） |
| 匹配 | 启用表按 `priority` 降序；行条件全部 AND 全等；多命中取最高优先级并打日志 |
| 触发动作 | `DownloadProcessSheet`：用工单/产品属性匹配后写入设备（失败策略 AlarmOnly / Interlock） |
| 前端 | 配置 → **工艺参数表**；旧「工艺配方」标为(旧) |
| 工单来源 | 配置页改为「推送 / 拉取 / 文件 / 设备信号」一体；JSON 映射必选（收单类） |
| 入口下发 | Resolve/Receive/开工：**优先工艺参数表**，未命中回退旧配方 |
| 子前端 | `sub_frontends` + 配置页；运行 `/shopfloor/console/{code}`（text/signal/writeButton） |

**下一步：** 图纸本地上传；拉取 URL 参数模板可视化。


---

> **以下第 9~26 节为历史开发日志**：按时间顺序累积，保留当时的规划、试错与结论。
> 其中提到的"待办/未完成"多数已落地，当前实现以第 1~8 节与第 27 节为准。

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


## 23. B阶段收尾与C阶段规划（2026-07-11 更新）

### 23.1 本次开发内容总结

本次开发集中完成了以下工作，标志着 **B阶段（产品关联与追溯）正式收尾**：

---

#### 23.1.1 EventTriggerEngine 系列 Bug 修复

**已修复的问题：**

| 编号 | 问题描述 | 严重程度 |
|------|----------|----------|
| Bug1 | `EndSession` 日志参数数量不匹配，ProductId 未输出 | 中 |
| Bug2 | `EndRecordingWindowAsync` 日志参数数量不匹配 | 中 |
| Bug3 | 服务重启后 `_lastTriggerValues` 未同步，可能误判上升沿 | 高 |
| Bug4 | `StopAsync` 中 RecordingWindow 与 Session 并发归档，顺序错误 | 中 |
| Bug5 | `RecoverRunningSessionsAsync` 未处理未结束的 RecordingWindow | 中 |
| Bug6 | 非布尔值触发条件（GreaterThan/LessThan等）未实现 | 中 |
| 额外 | 主会话信号变 false 后无法关闭主会话 | 高 |

**核心修复：`ProcessSignalChangedEventAsync` 重构**

修复前的错误逻辑：
- 使用 `EvaluateTriggerCondition` 统一拦截，信号变为 false 时直接 return，导致结束会话逻辑永远无法执行。

修复后的正确逻辑：
- `isRisingEdge` / `isFallingEdge` 独立判断
- 启动逻辑：由 `TriggerCondition` 配置决定
- 结束逻辑：固定检测 `isFallingEdge`，与启动条件无关
- 两者独立判断，互不干扰

```csharp
// 修复后的核心逻辑
bool isRisingEdge  = isBoolSignal && !lastBoolValue && currentBoolValue;
bool isFallingEdge = isBoolSignal && lastBoolValue  && !currentBoolValue;

// 启动：由规则配置决定
bool shouldStart = rule.TriggerCondition switch
{
    "RisingEdge"  => isRisingEdge,
    "FallingEdge" => isFallingEdge,
    _             => numericTriggered
};

// 结束：固定检测下降沿（与启动条件独立）
if (isFallingEdge)
{
    await EndSession(sessionToEnd.SessionId, "SignalReturnedFalse");
}
```

**新增风险修复：**

| 编号 | 风险描述 | 修复方式 |
|------|----------|----------|
| 风险1 | LoadTriggerRules N+1 查询 | 改为 Join 一次查询 |
| 风险2 | 策略注释混乱 | 统一为策略1/2/3命名 |
| 风险3 | Scope 双层嵌套 | existingScope 参数传递复用 |
| 风险4 | RecordingWindow 无超时保护 | CheckTimeoutSessionsAsync 增加窗口超时检查 |
| 风险5 | ProcessSession.ProductId 非线程安全 | 增加 lock 保护 |
| 风险6 | Flux 查询时间格式不精确 | 统一使用 yyyy-MM-ddTHH:mm:ss.fffZ |

#### 23.1.2 P0-1：场景4误导性警告修复

**问题：** `StartRecordingWindowAsync` 在未配置产品获取策略时，仍然进入 `AcquireProductFromParametersAsync` 方法，导致日志输出：

```text
产品获取策略解析失败或未指定 ProductTypeId
```

**修复方案：**

- 在 `StartRecordingWindowAsync` 中通过 else if 链提前判断，无策略时直接走继承逻辑，不进入获取方法
- `AcquireProductFromParametersAsync` 开头增加双重防护：策略为空 → 直接返回 null（Debug 级日志）；参数映射为空 → 直接返回 null（Debug 级日志）
- 引入明确的 `productSource` 变量替代 `DetermineProductSource()` 方法，日志可精确显示产品来源

**修复后产品来源日志：**

```text
机器人参数匹配   → 策略1：有配置，从机器人读取参数查询产品
继承主会话       → 策略2：无配置，从活跃主会话继承产品
主会话未绑定产品 → 策略2降级：主会话存在但未绑定
无策略无主会话   → 策略3：两者都没有，不绑定产品
```

#### 23.1.3 P0-2：ProductBindingController 完整重写

**原版本问题：** 无参数校验、无重复绑定规则、错误响应不统一。

**新版本改进：**

新增统一响应模型：

```csharp
ApiResponse<T>         // 带数据的响应
ApiResponse            // 无数据的响应
ErrorCodes             // 错误码常量
```

新增完整请求模型（含 DataAnnotations 校验）：

```csharp
BindProductToSessionRequest  // 含 OverrideStrategy + FinishedSessionStrategy
BindProductToWindowRequest   // 含 OverrideStrategy
```

**新增业务规则：**

| 规则 | 默认策略 | 可配置策略 |
|------|----------|------------|
| 重复绑定（会话已有产品） | Reject（409） | Override（允许覆盖） |
| 已结束会话绑定 | Reject（409） | Allow（允许补绑） |
| 会话不存在 | 404 | - |
| 快照不存在 | 404 | - |

**新增接口：**

```text
POST /api/products/bind-to-session          → 绑定到主会话
POST /api/products/bind-to-recording-window → 绑定到录制窗口
GET  /api/products/{productCode}            → 查询产品详情
POST /api/products/search                   → 按属性组合搜索产品
```

#### 23.1.4 B6：产品追溯系统（核心功能完成）

新增服务：`IProductTraceabilityService` / `ProductTraceabilityService`

**核心能力：**

1. **GetFullTraceAsync**：产品全生命周期追溯报告
   - 产品基本信息 + 动态属性
   - 关联主会话列表（SessionSummaryDto，纯 DTO，无循环引用）
   - 关联快照/录制窗口列表（SnapshotSummaryDto，纯 DTO）
   - 完整时间线（按时间升序，包含所有关键事件节点）
   - 统计摘要（会话数/录制窗口数/报警次数）

2. **GetTimeSeriesDataAsync**：InfluxDB 时序数据查询
   - 自动根据时间跨度推荐聚合窗口
   - 支持手动指定聚合窗口（5s/10s/30s/1m/5m/10m/30m/1h）
   - 支持信号名称过滤
   - 30 秒查询超时保护，超时返回 408
   - 最大返回 20,000 条数据，防止内存溢出
   - 时间范围不超过 24 小时限制

**关键技术决策：**

- 永远不将 EF 实体直接暴露给 API 层（防止循环引用）
- 统一使用 DTO 映射，`AsNoTracking()` 提升查询性能
- InfluxDB 追溯：先查 MySQL 获取 sessionIds + snapshotIds，再用 OR 条件拼装 Flux 查询，覆盖主会话和录制窗口两种数据

**聚合窗口自动推荐规则：**

| 查询时间跨度 | 自动推荐窗口 | 预计返回点数（10信号） |
|--------------|--------------|------------------------|
| ≤ 2 分钟 | 原始数据 | ~2,400 条 |
| ≤ 10 分钟 | 5s | ~1,200 条 |
| ≤ 30 分钟 | 10s | ~1,800 条 |
| ≤ 1 小时 | 30s | ~1,200 条 |
| ≤ 4 小时 | 1m | ~2,400 条 |
| ≤ 12 小时 | 5m | ~1,440 条 |
| > 12 小时 | 10m | ~1,440 条 |

**新增追溯 API：**

```text
GET /api/traceability/products/{productId}/report
    → 产品全生命周期追溯报告（MySQL）

GET /api/traceability/products/{productId}/timeseries
    ?startTime=2026-07-11T00:00:00Z
    &endTime=2026-07-11T04:00:00Z
    &aggregateWindow=1m
    &signalNames=R1,R2
    &maxPoints=5000
    → 产品时序数据（InfluxDB）
```

### 23.2 当前各模块完成度（2026-07-11 更新）

| 模块 | 完成度 | 说明 |
|------|--------|------|
| 设备采集（FANUC 全信号类型） | ✅ 100% | DI/DO/GI/GO/UI/UO/R/PR 全覆盖 |
| STA 线程 + FRRJIF | ✅ 100% | 稳定运行 |
| 重连机制（指数退避） | ✅ 100% | 最大 60 秒 |
| InfluxDB 写入（批量+重试） | ✅ 100% | 稳定 |
| 事件触发引擎 | ✅ 95% | Bug 全部修复，非布尔触发已支持 |
| 会话管理（主会话+录制窗口） | ✅ 95% | 含重启恢复、超时检查 |
| 选择性归档（record_signals） | ✅ 95% | 精准归档配置信号 |
| 健康监控（4项优化） | ✅ 100% | 完整 |
| 优雅停止 | ✅ 100% | 先归档窗口再结束会话 |
| 产品基础表结构与 Entity | ✅ 100% | EAV 模型 |
| 产品与会话绑定 | ✅ 100% | 含继承、回写 |
| 产品属性读写服务 | ✅ 100% | CRUD + 动态属性 |
| 产品注入与绑定（B5） | ✅ 95% | 三种策略均已验证 |
| 产品追溯系统（B6） | ✅ 90% | 核心功能完成 |
| Web API（产品绑定+追溯） | ✅ 90% | 含参数校验、统一响应 |
| 前端 Dashboard | ❌ 0% | C 阶段目标 |
| SignalR 实时推送 | ❌ 0% | C 阶段目标 |
| 报警展示 | ❌ 0% | C 阶段目标 |

### 23.3 B 阶段遗留待优化项（P2，不阻塞 C 阶段）

以下内容暂缓，在 C 阶段开发过程中视情况补充：

1. **产品属性唯一性数据库约束**

```sql
-- 同一产品的同一属性只能有一条值
UNIQUE KEY uk_product_attribute_value (product_id, attribute_definition_id);
-- 同一产品类型下属性 Key 不重复
UNIQUE KEY uk_product_type_attribute (product_type_id, attribute_key);
```

2. **EAV 属性匹配查询性能优化**  
   当前 `FindByAttributesAsync` 先加载全部产品到内存再过滤，数据量增大后需改为 SQL 端 EXISTS 子查询。

3. **产品状态机**  
   当前状态为普通字符串，后续建议限制合法转换路径：

```text
Created → Running → Finished
                  → Aborted
                  → Failed
```

4. **API 鉴权与调用审计**

### 23.4 C 阶段规划：前端 Web Dashboard

B 阶段完成后，系统已具备完整的数据采集、事件触发、产品追溯后端能力。C 阶段的目标是将这些能力可视化，构建本地 Kiosk 模式的 Web Dashboard。

#### 23.4.1 技术选型（已在架构决策中锁定）

- 前端框架：Vue 3 + Element Plus + ECharts
- 实时通信：SignalR（.NET 8 内置）
- 部署模式：本地 Kiosk（浏览器全屏，随系统自启动）

#### 23.4.2 C 阶段功能模块

**C1：SignalR 实时数据推送（后端）**

在现有 `FanucCollector` 采集循环中，每个采集周期结束后，通过 SignalR Hub 向前端推送实时信号数据。

```csharp
// 需新增
public class DataCollectionHub : Hub { }

// 在 FanucCollector 中注入并推送
await _hubContext.Clients.All.SendAsync("SignalUpdated", new {
    DeviceName = ...,
    Timestamp  = ...,
    Signals    = pointsToWrite
});
```

**C2：前端页面规划**

| 页面 | 核心内容 |
|------|----------|
| 实时监控页 | 各机器人连接状态、当前信号值、实时趋势图（ECharts） |
| 报警页 | 实时报警列表、历史报警查询、报警确认 |
| 产品追溯页 | 按产品编码/属性搜索、生命周期时间线、时序数据图表 |
| 配置管理页 | 设备配置、信号配置、触发规则配置（动态修改不重启） |
| 系统健康页 | CPU/内存/GC、采集成功率、重连次数等健康指标展示 |

**C3：配置动态加载（热更新）**

当前触发规则在启动时一次性从数据库加载到内存。前端修改配置后，需要触发 `EventTriggerEngine.LoadTriggerRulesFromDatabaseAsync()` 重新加载，无需重启服务。

新增 API：

```text
POST /api/config/reload-trigger-rules → 热重载触发规则
POST /api/config/reload-device-config → 热重载设备配置（可能需要重连）
```

#### 23.4.3 C 阶段实施顺序

| 子阶段 | 内容 | 预估工作量 |
|--------|------|------------|
| C1 | SignalR Hub + 后端实时推送 | 1天 |
| C2 | Vue 3 项目初始化 + 路由 + 布局 | 0.5天 |
| C3 | 实时监控页（SignalR 接收 + ECharts） | 2天 |
| C4 | 产品追溯页（调用 B6 API + 时间线展示） | 2天 |
| C5 | 报警页（实时 + 历史） | 1天 |
| C6 | 配置管理页（设备/信号/触发规则 CRUD） | 2天 |
| C7 | 系统健康页 | 1天 |
| C8 | Kiosk 模式自启动配置 | 0.5天 |

### 23.5 下一步立即行动

根据以上规划，建议下一步按以下顺序推进：

1. **C1：SignalR 后端集成（1天）**
   - 在 `Program.cs` 注册 SignalR
   - 新建 `DataCollectionHub`
   - 在 `FanucCollector` 中注入 `IHubContext` 并推送数据
   - 验证：用 Postman WebSocket 客户端验收推送效果

2. **C2~C3：实时监控前端（2~3天）**
   - Vue 3 项目初始化
   - 连接 SignalR，接收实时数据
   - ECharts 实时趋势图

3. **C4：产品追溯前端（2天）**
   - 调用 `/api/traceability/products/{id}/report`
   - 时间线可视化组件
   - 调用 `/api/traceability/products/{id}/timeseries`
   - ECharts 历史趋势图（含聚合选择）

后续 C5~C8 按顺序推进。

---

## 24. C 阶段落地进展与业务能力增强（2026-07-20 新增 / 同日续写）

> 本章为增量记录，不修改前文历史章节。覆盖 2026-07 中下旬：前端 Dashboard 主链路落地、动态报警阈值模型重构、产品追溯与报警体验修复、配置页产品字段补齐、数据导出、**机器人写入**、**设备采集热启停**、**可配置数据大屏**等。

### 24.1 总体结论

- **C 阶段前端主链路已基本可用**：Vue 3 + Element Plus + ECharts + SignalR 的本地 Dashboard 已对接后端 API。
- **报警阈值运行模型已按现场语义重构**：捕获（更新设定值）与监控开启（开始比对）分离，且二者可绑定同一触发规则。
- **产品追溯时序空曲线问题已定位并修复**（UTC 时间无 `Z` 被按本地时区二次转换）。
- **触发规则页已补齐产品获取配置 UI**（`product_acquisition_strategy` / `parameter_mapping`）。
- **产品追溯页、报警页已支持多格式导出**（Excel/CSV/JSON）。
- **机器人写入全链路已通**：后端 STA 批量写 + 限流/超时/审计；前端「写入调试」页可单条/批量验证。
- **设备启用状态可热启停采集**：改 `enable` 后由 `DeviceCollectionOrchestrator` 立即启停，无需重启服务。
- **可配置数据大屏已落地（前端本地配置）**：自由拖拽布局、20 种组件、计算公式、JSON 导入导出；配置存浏览器 `localStorage`，预留后期后端落库。

配套前端仓库：`fanuc-dashboard`（与本后端通过 `/api`、`/hubs` 联调）。

### 24.2 前端 Dashboard（C 阶段）落地范围

| 页面 | 状态 | 说明 |
|------|------|------|
| 实时监控 | ✅ | SignalR 接收信号；信号卡片限流展示；趋势下拉可选**全部**实时信号（可搜索） |
| 报警管理 | ✅ | 实时/历史/统计；详情含报警前后信号趋势 |
| 产品追溯 | ✅ | 按产品 ID + 可选时间筛主会话；过程时间线 + 记录窗口归档 + 过程曲线 |
| 写入调试 | ✅ | `#/write`：capabilities + 单条/批量写入，对接 `RobotWrite` API |
| 数据大屏 | ✅ | `#/big-screen` 管理；`#/screen-editor/:id` 编辑；`#/screen/:id` 全屏展示 |
| 配置管理 | ✅ | 设备 / 信号 / 触发规则 / 报警阈值 / 产品类型；设备列表展示「采集中/未采集」 |
| 系统健康 | ✅ | 对接健康指标接口展示 |

相关后端支撑（此前规划中标为未完成、现已落地的部分）：

- `DataCollectionHub` + 采集侧推送
- `AlarmController` + `AlarmService` 查询/确认/统计/趋势/`{id}/signal-trend`
- `ProductTraceabilityController` 报告与时序
- `ConfigController` 设备/信号/触发规则 CRUD + 热重载 + 报警阈值专用接口 + 设备启停联动
- `RobotWriteController` + `RobotWriteService` + `FanucCommunication` 写入
- `DeviceCollectionOrchestrator` 按设备热启停

### 24.3 动态报警阈值：捕获与监控开启分离（重要）

#### 24.3.1 现场语义（已对齐）

```text
A 信号（瞬时事件 / 记录窗口）
  → 仅更新阈值设定值（CaptureOnly）
  → 该过程不报警

B 信号（记录窗口，如焊接开始）
  → 作为「监控开启」窗口
  → 窗口活跃期间才比对过程量并报警

A 与 B 可以是同一条触发规则（同一信号既更新设定值又开启监控）
```

#### 24.3.2 配置模型变更

`AlarmConfiguration`（`trigger_rules.alarm_config` JSON）新增：

| 字段 | 含义 |
|------|------|
| `AlarmRole` | `Monitor` / `CaptureOnly` |
| `AlarmEnableTriggerRuleId` | 监控开启所绑定的 **RecordingWindow** 触发规则 ID |
| `ThresholdSourceSignalConfigId` | 多设备友好的阈值来源信号 ID（优先于 FANUC 地址回退字段） |
| `ThresholdOffsetMode` | `Absolute` / `Percent` |
| `ThresholdOffset` | 绝对值带宽或百分比带宽 |

设备级监控项存放于 `RulePurpose = RecordingWindowAlarm` 的规则中；捕获项写入被绑定的瞬时/记录触发规则的 `AlarmConfig`（`CaptureOnly`）。

#### 24.3.3 运行时行为（`EventTriggerEngine` + `FanucCollector`）

1. 捕获规则触发 → `CapturePendingThresholdsFromRuleAsync` 写入设备级暂存中心值 `_pendingThresholdCenters`，**不锁存 Monitor、不报警**。
2. 监控开启规则对应的 RecordingWindow 启动 → 仅当 Monitor 配置的 `AlarmEnableTriggerRuleId == 当前窗口规则 Id` 时，才 `LatchThresholdsAsync`。
3. 采集循环中仅对活跃窗口的 `LatchedThresholds` 做比对；边沿去重后写入报警快照（`AlarmService.RecordAlarmSnapshotAsync`）。
4. 若捕获与开启为同一规则：窗口启动时先捕获再锁存，随后在该窗口内监控。

#### 24.3.4 配置热加载注意点

- 报警阈值页保存后必须热加载触发规则，否则引擎仍使用旧 `AlarmConfig`（表现为「怎么都不报警」）。
- 已处理：
  - 后端触发规则创建/更新/删除、以及 `PUT .../alarm-thresholds` 保存后调用 `EventTriggerEngine.NotifyRulesChanged()`（**非阻塞合并重载**，避免前端串行等待整表 Reload）
  - 前端报警阈值页改为调用专用接口 `saveAlarmThresholds`，保存后刷新列表即可，不再死等完整热加载接口
  - 兼容路径：`POST /api/config/reload-trigger-rules` 仍可用
- MySQL JSON 列不可写入空字符串：`record_signals` / `alarm_config` 等需写合法 JSON 或 `null`（已在前后端做规范化）。
- 报警阈值页若无可绑定的 RecordingWindow 规则，保存按钮应禁用并提示（否则无法选择「监控开启规则」）。

### 24.4 子事件产品继承策略（已落地）

RecordingWindow / InstantEvent 产品解析统一为：

1. **优先继承**活跃主会话的 `ProductId`
2. 若主会话未绑定，再按本规则的 `product_acquisition_strategy` + `parameter_mapping` 匹配（并可回写主会话）

避免子事件各自抢绑导致主会话产品不一致。

### 24.5 产品追溯时序曲线修复（时区）

#### 问题

- 会话时间从 MySQL/API 返回常为 `2026-07-18T04:09:22`（无时区后缀）。
- 前端原样传入 `timeseries` 查询时，ASP.NET 按本地时区解析后再转 UTC，查询窗口偏移（例如 +6h / +8h），Influx 返回 0 点。
- 同窗口带 `Z` 查询可正常返回数千点。

#### 修复

- 后端：`timeseries` 的 `startTime`/`endTime` 改为字符串入参，无时区时按 **UTC** 解析（`AssumeUniversal`）。
- 前端追溯页：请求时序时对无 `Z` 的会话时间补 `Z` / 按 UTC ISO 发送。
- 标签查不到时，仍保留按设备名 + 时间窗回退查询（采集点未必带 `session_id`）。

### 24.6 触发规则页：产品字段 UI（前端）

触发规则配置页已支持编辑并回写：

- `product_acquisition_strategy`：获取方式、产品类型、匹配策略、未找到策略、编码模板
- `parameter_mapping`：属性键 ↔ 信号配置 ID 映射表

列表增加「产品获取」状态列；详情抽屉展示 JSON。对应后端字段此前已存在，本章补齐的是**前端可配置能力**。

### 24.7 数据导出（前端）

产品追溯页、报警页支持用户自选格式导出：

| 格式 | 说明 |
|------|------|
| Excel (.xls) | SpreadsheetML，多工作表，Excel 可直接打开 |
| CSV | UTF-8 + BOM |
| JSON | 多表结构 |

追溯可选范围：产品信息 / 主会话 / 过程时间线 / 记录与瞬时事件 / 报警 / 归档明细 / 过程曲线点。  
报警可选范围：实时全部 / 勾选 / 未确认；历史为当前查询结果。

实现为浏览器端导出，不依赖新增后端导出接口。

### 24.8 多设备架构约束（持续有效）

前后端共用约定（见仓库 `.cursor/rules/multi-device-architecture.mdc`）：

- 设备主配置通用（`device_configs` + `DeviceType`）
- 信号地址按设备类型分表（**已实现 FANUC + SIEMENS_S7**；Modbus 等仍预留）
- 触发规则 / 会话 / 产品尽量通过信号配置 ID 关联，避免写死 FANUC 地址语义
- 报警阈值来源优先 `ThresholdSourceSignalConfigId`

### 24.9 建议验收清单（上传 GitHub 后联调）

1. 报警阈值页配置 Monitor + 监控开启规则（AUTO）+ 可选捕获规则（ESTOP）→ 保存 → 确认热加载成功。
2. ESTOP 触发仅见「阈值暂存」，`LatchedThresholds=0`；AUTO 窗口启动见「启用监控 / 阈值锁存」，超限出现报警。
3. 产品追溯：查询有会话的产品 ID，过程曲线非空；导出 Excel/CSV/JSON 可下载。
4. 报警页：历史查询后导出；详情趋势图有数据（注意 UTC）。
5. 触发规则主会话：编辑产品获取策略与参数映射，热重载后主会话可正确匹配产品。
6. 写入调试：选设备 → capabilities 正常 → 写 R/DO 等白名单地址成功；队列满时返回明确错误码。
7. 设备配置：切换 `enable` 后列表 `isCollecting` 随之变化，无需重启服务。
8. 数据大屏：新建 → 拖入组件并绑定信号 → 保存 → 全屏展示有实时数据；JSON 导出再导入可恢复。

### 24.10 机器人写入能力（2026-07-20 新增）

完整 REST 写入（通信层 + 限流编排 + API），覆盖官方 Demo 可写类型：

| 类型 | FRRJIF | 说明 |
|------|--------|------|
| R | `DataNumReg.SetValuesReal` | 实数寄存器 |
| DI / DO | `WriteSDI` / `WriteSDO` | 数字量 |
| UO | `WriteUO` | UI 不可写（Demo 标注无 WriteUI） |
| GI / GO | `WriteGI` / `WriteGO` | 组输入/输出 |
| PR_JOINT | `SetValueJoint` | 关节坐标 |
| PR_WORLD | `SetValueXyzwpr` | 直角坐标 |

**防丢包 / 防卡顿要点**

- 读写共用 STA `_workQueue`；写入**不** `Refresh`，批量一次入队减少往返。
- 按设备限流：`MaxPendingPerDevice` 满返回 `WRITE_QUEUE_FULL`（明确失败，不静默丢包）。
- 按设备互斥写批 + 超时，避免短时间写请求挤占采集周期。
- 默认白名单：仅允许信号配置表中的地址；可用 `allowUnconfiguredAddresses=true` 工程绕过。
- 单次写入失败**不**翻转连接标志，避免拖垮采集重连。

**API**

- `GET  /api/devices/{deviceName}/write/capabilities`
- `POST /api/devices/{deviceName}/write`（单条）
- `POST /api/devices/{deviceName}/write/batch`（批量，推荐）

配置节：`RobotWrite`（`appsettings.json`）。

**前端写入调试页（已落地）**

- 路由：`#/write`（侧栏「写入调试」）
- 能力：拉取 `capabilities`、按类型表单录入、单条/批量提交、展示逐条结果与错误码（含 `WRITE_QUEUE_FULL`）
- API 封装：`src/api/write.ts`

### 24.11 设备采集热启停（2026-07-20 新增）

#### 问题

此前前端切换设备 `enable` 仅改数据库，采集 Worker 仍按启动时快照运行，需重启服务才生效。

#### 方案

引入 `DeviceCollectionOrchestrator`：

| 能力 | 说明 |
|------|------|
| `StartAllEnabledAsync` | 服务启动时按库中 `enable=true` 设备启动 |
| `StartDeviceAsync` / `StopDeviceAsync` | 单设备热启停；停止时断开 `FanucRobotManager` 对应连接 |
| `ApplyEnableStateAsync` | 配置变更后按目标 enable 对齐运行态 |
| `IsRunning` / `GetRunningDeviceNames` | 供列表 API 返回 `isCollecting` |

配套调整：

- `FanucCollector` 注册为 **Transient**（每设备独立实例）
- `Worker` 仅作为宿主，委托 Orchestrator 管理生命周期
- `ConfigController` 创建设备 / 更新 `enable` / 删除设备时联动启停
- 设备列表 DTO 增加 `isCollecting`；前端设备配置页展示「采集中/未采集」，切换启用需确认

> 注意：若运行中的进程仍加载旧 DLL，需重启一次后端以加载 Orchestrator 相关程序集。

### 24.12 报警阈值专用保存接口（2026-07-20 新增）

| 项 | 说明 |
|----|------|
| 接口 | `PUT /api/config/devices/{deviceId}/alarm-thresholds` |
| 目的 | 只改 `RecordingWindowAlarm` 规则的 `alarm_config`（及关联捕获项），避免前端对多条规则串行 CRUD + 多次全量 Reload |
| 热加载 | 保存后 `NotifyRulesChanged()` 合并异步重载 |
| 前端 | `api/triggerRule.ts` → `saveAlarmThresholds()`；`AlarmThresholdConfig.vue` |

规则变更路径统一改为通知式重载，减少配置页「保存很慢 / 偶发超时」体验问题。

### 24.13 可配置数据大屏（前端，2026-07-20 新增）

#### 设计取舍（已确认）

1. **配置存储：前端本地**（`localStorage` + JSON 导入/导出）；后期可迁后端 CRUD，Schema 已预留。
2. **布局：自由拖拽**（绝对坐标 `x/y/w/h` + 右下角缩放），非栅格吸附。

#### 路由与页面

| 路由 | 作用 |
|------|------|
| `#/big-screen` | 大屏列表：新建/复制/删除/导入导出/打开展示与编辑 |
| `#/screen-editor/:id` | 全屏编辑器（组件库 + 画布 + 属性面板），不嵌套主布局侧栏 |
| `#/screen/:id` | 全屏展示：按设计分辨率等比缩放；`F` 全屏、`H` 隐藏工具栏 |

数据源复用现有 Pinia（`realtimeStore` / `connectionStore` / `alarmStore` / `deviceStore`），**不新增 Hub 订阅**（App 启动已全局连接并订阅设备）。

#### 配置模型（摘要）

- `BigScreenConfig`：`id/name/designWidth/designHeight/background/widgets[]`
- `BigScreenWidget`：`type/rect/zIndex/style/binding/formula/props`
- 信号绑定使用 `deviceName + signalName`（设备无关，符合多设备约束）
- 存储键：`fanuc-dashboard-big-screens`；Schema version = 1

#### 组件库（20 种，编辑器左侧分组）

| 分组 | 组件 |
|------|------|
| 数据指标 | KPI、信号数值、计算公式、仪表盘、进度条、状态指示灯 |
| 图表分析 | 趋势图、柱状对比、报警饼图、信号表格 |
| 设备与报警 | 设备状态、报警列表、连接状态 |
| 展示装饰 | 文本、实时时钟、滚动字幕、图标、图片、装饰形状、视频占位 |

**计算公式**：变量别名映射实时信号；表达式支持 `+ - * / ()` 及 `abs/min/max/round/floor/ceil/sqrt/pow`（安全求值，非任意 JS）。

#### 后期扩展方向（未做）

- 大屏配置后端落库与多终端共享
- 历史统计分析类 Widget（依赖追溯/聚合 API）
- 真实视频流替换「视频占位」
- 更复杂的数据分析管线（前端可配置计算链）

### 24.14 仍待后续项（不阻塞本批提交）

- Siemens / Modbus 等设备采集实现（仍为扩展预留）
- 产品 EAV 查询性能与唯一性约束（前文 P2）
- API 鉴权与调用审计（写入已有操作人/原因日志；全局鉴权仍待）
- 前端多语言（评估可做，建议独立迭代）
- Kiosk 自启动与正式工控机部署固化
- 数据大屏配置后端持久化与权限
- 大屏历史统计 / 视频流等增强组件

### 24.15 本章涉及的主要文件（便于 Code Review）

**后端（本仓库）**

- `Services/Events/TriggerRule.cs`（`AlarmConfiguration` 扩展）
- `Services/Events/EventTriggerEngine.cs`（捕获/锁存/开启规则过滤/产品继承/`NotifyRulesChanged`）
- `Services/Fanuc/FanucCollector.cs`（窗口内动态阈值比对；Transient）
- `Services/Fanuc/FanucCommunication.cs`（全类型写入 + STA 批处理）
- `Services/Fanuc/FanucRobotManager.cs`（单设备断开）
- `Services/Write/RobotWriteService.cs` + `Controllers/RobotWriteController.cs` + `Options/RobotWriteOptions.cs`
- `Services/DeviceCollectionOrchestrator.cs` + `Worker.cs`（热启停宿主）
- `Services/Monitoring/AlarmService.cs` + `Controllers/AlarmController.cs`
- `Services/Product/ProductTraceabilityService.cs` + `Controllers/ProductTraceabilityController.cs`
- `Controllers/ConfigController.cs`（JSON 规范化、规则通知重载、`SaveAlarmThresholds`、设备启停联动、`isCollecting`）

**前端（`fanuc-dashboard`）**

- `views/Config/AlarmThresholdConfig.vue`、`TriggerRuleConfig.vue`、`DeviceConfig.vue`
- `views/Write/index.vue`、`api/write.ts`
- `views/Monitor/index.vue`（趋势信号全量可选）
- `views/Traceability/index.vue`、`views/Alarm/index.vue`
- `components/ExportDialog.vue`、`utils/exportFile.ts`
- **数据大屏**：`types/bigScreen.ts`、`stores/bigScreenStore.ts`、`utils/bigScreenFormula.ts`
  - `views/BigScreen/Manage.vue` / `Editor.vue` / `View.vue` / `ScreenCanvas.vue` / `PropertyPanel.vue`
  - `views/BigScreen/widgets/*`（20 种 Widget + `WidgetRenderer.vue`）
  - `router/index.ts`（`/screen/:id`、`/screen-editor/:id`、`/big-screen`）

---

（第 24 章完 · 2026-07-20 续写：写入前端、热启停、报警阈值专用保存、可配置大屏）

## 25. 下一阶段开发计划：产线执行层（L4）与规则动作化（2026-07-24 固化 / 07-25 调整）

> 本章为计划固化。含拍板：开工三入口、写失败策略可配、双前端报工、**工艺数据库与参数下发**；阶段 0 仅开关「写入调试 / 大屏」。  
> 定位：L3 底座之上建设可开关的 **产线执行中枢（MES Lite / L4）**。

### 25.1 总目标与原则

**总目标**

> 工单（可配结构）→ **工艺匹配与参数下发** → 开工报工（主前端 + 子系统）→ 触发规则（条件 + 动作）→ 按工艺/设备看计划

```text
上游/导入工单
  → 解析待产产品（产品类型 / 属性）
  → 工艺数据库匹配配方与参数
  → 写入通讯设备（机器人 / PLC / …，统一 Write 管道）
  → 开工报工 + 过程采集 / 追溯
```

**原则**

1. 工单 / 产品 / 工艺均配置化（类型 + 动态参数），不写死产线字段。  
2. 可选模块可关；底座不依赖可选模块。  
3. 联动进触发规则 `actions[]`；工艺下发为独立领域服务，可被收单、开工、规则调用。  
4. 参数目标用 `deviceName` + `signalConfigId`，多设备（FANUC / PLC…）共用下发管道。

### 25.2 当前基线

| 能力 | 状态 |
|------|------|
| 采集、热启停、SignalR、触发 Purpose、产品追溯、写入、大屏 | ✅ |
| 模块开关 / 工单 / **工艺库** / 规则 actions / **上游对接** | 开关+工单+工艺+开工报工+规则 actions+上游收单 MVP ✅ |

### 25.3 已拍板决策

#### 25.3.1 开工三入口

人工（主前端+子系统）/ 上游 / 规则动作 → 同一 `WorkStartService`（可调工艺下发）。无工单时信号开会话仍可用。

#### 25.3.2 写设备失败策略

前端可选：**仅告警**（建议默认）/ **互锁**；适用于规则动作与工艺下发任务。

#### 25.3.3 阶段 0 可开关模块

仅 **写入调试**、**数据大屏**。工单/工艺/动作等落地后再挂 flag。

#### 25.3.4 开工报工双前端（2026-07-25）

主前端（管理总览）与子系统（线边操作）**都必须有**开工报工；同一 API；可共享组件；关模块则两处隐藏。

#### 25.3.5 工艺数据库与参数下发（2026-07-25 新增）

- **做什么**：收单（或开工等时机）后，按待产产品从工艺库筛参数，下发到机器人/PLC 等设备。  
- **模型**：工艺配方（版本、匹配键：`productTypeId` + 可选属性条件）→ 参数项（→ `signalConfigId` + 值）→ 下发任务（审计明细）。  
- **时机（可配）**：工单接收/释放时；开工时（或校验已下发）；人工预览/重试；规则动作 `DownloadRecipe`。  
- **管道**：匹配 → 写命令批 → Write 服务（先 FANUC，抽象预留 PLC）。

### 25.4 分阶段计划

| 阶段 | 内容 | 约周期 |
|------|------|--------|
| **0** | 模块开关（写入调试、大屏） | 3～5 天 |
| **1** | 组织 + 工单 EAV | 2～3 周 |
| **2** | **工艺数据库 + 按产品匹配 + 参数下发设备** | 2～3 周 |
| **3** | 开工报工（主前端 + 子系统）+ 与工艺下发联动 | 1～2 周 |
| **4** | 触发规则 When + Purpose + `actions[]`（含 DownloadRecipe） | 2～4 周 |
| **5** | 上游对接（收单可自动下发工艺） | 2～4 周 |
| **6** | 子系统壳与双端体验打磨、鉴权 | 并行收尾 |

### 25.5 未来开发计划总览（罗列）

```text
[0] 模块开关（写入调试、大屏）
[1] 组织模型 + 工单 EAV
[2] 工艺数据库 + 产品匹配 + 参数下发（机器人/PLC…）
[3] 开工报工（主前端 + 子系统）+ 下发联动
[4] 触发规则 = 条件 + Purpose + actions[]
[5] 上游工单对接（收单 → 可自动下发工艺）
[6] 子系统壳与体验打磨
    → L4 产线执行中枢
```

| 交付档 | 阶段 | 能力 |
|--------|------|------|
| A 开关就绪 | 0 | 现有可选功能可关 |
| B 计划可管 | 0～1 | 多结构工单 |
| C 参数能下发 | 0～2 | 工艺库 + 写设备 |
| D 执行闭环 | 0～3 | 双端报工 + 下发 |
| E 规则自动化 | +4 | 信号驱动动作/下发 |
| F 接真上游 | +5 | 收单自动下发 |
| G 现场体验完整 | +6 | Shopfloor 打磨 |

### 25.6 职责边界

| 能力 | 职责 |
|------|------|
| 工艺数据库 | 产什么 → 写哪些参数 |
| RecipeDownloadService | 匹配 + 组批量写 |
| RobotWrite / 未来 PlcWrite | 发到设备 |
| 触发规则 actions | 何时调用下发/写/通知/报工 |
| 工单收单 / 开工 | 业务时机调用同一下发服务 |

### 25.7 模块开关演进

| 模块 | 阶段 0 | 落地后 |
|------|--------|--------|
| 采集/规则/报警/追溯/配置 | 底座 | 底座 |
| 写入调试、数据大屏 | 可开关 | 可开关 |
| 工单与报工 | — | **可开关（`Modules.WorkOrder`，阶段 1 已挂）** |
| **工艺数据库与下发** | — | **可开关（`Modules.Recipe`，阶段 2 已挂）** |
| 规则扩展动作 / 上游同步 | — | 按依赖裁剪 |

### 25.8 并行项

Siemens/Modbus 采集与 Write；EAV 查询 SQL 化；大屏落库；鉴权与 Kiosk（见 24.14）。

### 25.9 本章状态

- **性质**：计划固化；阶段 0 / 1 / 2 / 3 / **4** MVP 已落地（2026-07-28）
- **阶段 0**：`Modules` + `GET /api/modules`；前端按 `writeDebug` / `bigScreen` / `workOrder` / `recipe` 过滤
- **阶段 1（组织 + 工单 EAV）**：见既有交付；SQL `20260728_stage1_work_orders.sql`
- **阶段 2（工艺库 + 匹配 + 下发 MVP）**：见既有交付；含通用/特定配方继承
- **阶段 3（开工报工 + 工艺联动 MVP）**：
  - 服务：`WorkExecutionService`（`StartAsync` / `ReportAsync` / `PauseAsync`）
  - API：`POST /api/work-orders/{id}/start|report|pause`、`GET .../reports`
  - 开工可选联动 `RecipeDownloadService`（`TriggerSource=start`，AlarmOnly/Interlock）
  - SQL：`SQL/20260728_stage3_work_execution.sql`（`actual_start_at/end`、`work_order_reports`）
  - 前端：工单页开工/报工/暂停；线边页 `#/shopfloor`
- **阶段 4（触发规则 When + Purpose + `actions[]` · 可插拔编排 MVP）**：
  - SQL：`SQL/20260728_stage4_trigger_rule_actions.sql`（`trigger_rules.actions` JSON）
  - **Dispatcher + Handler**：`TriggerActionDispatcher` + `ITriggerActionHandler`（新模块只注册 Handler，不改引擎）
  - MVP 动作：`UpdateEntity`（白名单 WorkOrder/Product/Session）、`NotifyUi`（SignalR `ReceiveRuleEvent`）、`WriteSignal`、`RaiseAlarm`、`DownloadRecipe`、`StartWorkOrder`、`ReportWork`
  - 模板：`{{context.*}}` / `{{var.*}}` / `{{nowUtc}}`
  - 引擎：Purpose 成功后调用执行器（失败不回滚 Purpose）
  - 前端：触发规则页动态动作编辑；工单页订阅 `workOrder.list` 自动刷新
  - 领域动作仍受 `Modules.Recipe` / `Modules.WorkOrder` 控制
- **阶段 5（上游收单 MVP）**：
  - SQL：`SQL/20260728_stage5_upstream_receive.sql`（`source_system`/`external_id`、`work_order_receive_logs`）
  - 模块：`Modules.Upstream`（依赖 WorkOrder；自动下发再依赖 Recipe）
  - 服务：`WorkOrderReceiveService`（幂等收单、可选 `AutoDownloadRecipe` / `AutoStart`）
  - API：`POST /api/upstream/work-orders/receive|receive-batch`、`GET .../receive-logs`
  - 前端：工单页「上游收单 / 收单日志」
- **阶段 6（线边壳 + 双端打磨 + 上游轻鉴权 MVP）**：见既有交付
- **线边独立入口 + 工艺覆盖双端编辑（2026-07-28）**：
  - 同仓第二入口：`shopfloor.html` / `src/shopfloor-main.ts`（操作员不进管理菜单）
  - 共享组件：`RecipeEffectiveParamsPanel`（match → 确保 Specific → 有效参数覆盖编辑）
  - 线边选中工单后按产品展示工艺并可覆盖；主工单详情同样可编辑
  - 覆盖写入工艺库 Specific（`source_parameter_id`），与配置页「覆盖值」同一模型
- **工单计划规则：筛选脏数据 + 队列排序（2026-07-28）**：
  - SQL：`SQL/20260728_work_order_plan_rules.sql`（`queue_eligible` / `sort_order` + profile/filter/sort_keys）
  - 规则：`Template` 通用（全局/产线）+ `Specific` 工位特定；匹配顺序：工位特定 → 产线通用 → 全局通用
  - 筛选条件不满足 → `queue_eligible=0` + 原因；满足 → 多键排序写 `sort_order`
  - 收单/创建/更新后自动重算；配置页可手动「重算队列」
  - 线边只展示已入队工单（按 `sort_order`）；主工单列表可见筛除原因
  - 修复：主前端「线边操作台」改为独立入口打开（不走错误 menu index）
- **工单导入映射适配器（2026-08-04）**：见既有交付
- **工艺配方职责拆分（2026-08-05）**：
  - **工艺配方菜单**：只维护参数模板（信号/地址结构 + 模板默认值）
  - **产品类型 → 工艺数值**：维护取值方案（产品属性匹配条件 + 各参数数值覆盖）
  - 后端收紧：Specific 禁止新增独立参数；Template 禁止配匹配条件；条件属性 Key 必须来自产品类型属性定义
  - 线边/工单覆盖：优先复用已有取值方案，必要时仅建「默认取值-xxx」
- **下一步**：Excel/CSV 共用映射；工单 attributes 与产品属性 Key 对齐辅助；鉴权 / 队列自动开工
- **决策日期**：2026-07-24；**调整至 2026-08-05**（工艺职责拆分）
- **前置章节**：第 24 章

---

（第 25 章完 · 2026-08-05：工艺模板与产品数值方案职责拆分）

---

## 26. 工单/工艺通用重构（2026-08-06 已拍板）

### 26.1 总目标

```text
多入口 Adapter → 标准 WorkContext（带设备范围）
  → 可配置产品匹配
  → 可配置工艺匹配
  → 按设备 Scoped Download（只写目标设备）
```

同一产线可并存：上游推送/拉取/Excel、设备地址信号；入口不同，匹配与下发引擎一套。

### 26.2 配置对象清单（前端可配）

| 配置对象 | 职责 | 关键字段 |
|----------|------|----------|
| **WorkIntakeProfile（工单入口）** | 定义一种进单通道并绑定设备范围 | `name`, `channelType`(PushApi/PullApi/FileImport/DeviceSignal), `productionLineId?`, **`deviceName` 或 `stationId`（必填其一）**, `enable`, 关联 `importMappingId?` / `pullConfig?` / `signalConfigId?`, 关联 `productMatchProfileId`, `recipeMatchProfileId?` |
| **ImportMapping（已有）** | 客户 JSON/表头 → 标准字段 | 源路径 → 目标字段；编码转 ID |
| **PullAdapterConfig（新增）** | 主动调客户 API | `baseUrl`, 鉴权, 轮询间隔, 响应映射→标准/WorkContext |
| **ProductMatchProfile（新增）** | 原始值 → 产品 | 规则数组：`sourceField`, `target`(Product.Name/Code/Attr:key/Type.Name), `operator`, `priority`, `onMulti`, `onNotFound` |
| **RecipeMatchProfile / 取值方案（演进）** | 产品 → 工艺 | 按产品类型/属性/编号名称等；与现有 Template+Specific 取值方案对齐 |
| **Scoped Download** | 下发过滤 | `deviceScope`（设备名）；无则兼容旧「全量」行为（逐步弃用） |

### 26.3 WorkContext（运行时标准上下文）

```text
SourceChannel, IntakeProfileId
DeviceName / StationId          // 执行边界
RawPayload / RawValue           // 原始 JSON 或信号值
ParsedFields                    // 映射后的字典
ProductId / ProductTypeId / Attributes
RecipeId / RecipeKind
DownloadTaskId, Status
```

### 26.4 分阶段落地

| 阶段 | 内容 | 状态 |
|------|------|------|
| **R0** | 文档与配置对象清单 | ✅ |
| **R1** | 工艺下发 `deviceScope`（只写目标设备） | ✅ API/预览/下发页可选设备范围 |
| **R2** | ProductMatchProfile 配置 + 匹配服务 | ✅ 前后端：`/api/config/product-match-profiles` + 配置页「产品匹配」+ 试匹配 |
| **R3** | WorkIntakeProfile（推送/信号/文件挂设备范围） | ✅ SQL/服务/API + 配置页「工单入口」+ 试跑；触发动作 `ResolveWorkIntake` |
| **R3.5** | Push/File 经入口收单（设备范围下发） | ✅ `ReceiveViaIntake` + `/receive-via-intake`；工单页「映射导入 → 工单入口」 |
| **R4** | PullAdapter（主动拉取上游） | ✅ `pull_config_json` + `pull-now` + `WorkOrderPullHostedService` 轮询 |
| **R5** | 工艺匹配配置与取值方案统一；旧全量下发收敛 | ✅ 见 §26.8 |

### 26.5 原则

1. 产品模块继续作为主数据真相源（前端可配）。  
2. 不猜客户字段：匹配一律可配置。  
3. 下发必须可带设备范围；产线多设备互不抢写。  
4. Adapter 可插拔；Match / Download 不被入口污染。

### 26.6 2026-08-10 落地说明

- SQL：`SQL/20260806_product_match_profiles.sql`、`SQL/20260810_work_intake_profiles.sql`（需执行）
- 入口试跑：`POST /api/config/work-intake-profiles/{id}/resolve`
- 触发规则动作 `ResolveWorkIntake`：信号值 → 产品匹配 → `deviceScope` 工艺下发；可显式 `intakeProfileId` 或按 `signalConfigId`/设备名自动找入口
- `DownloadRecipe` 动作支持可选 `deviceScope`；也可消费前置动作写入的 `var.deviceScope`

### 26.7 2026-08-11 落地说明（R3.5 / R4）

- 入口收单：`POST /api/config/work-intake-profiles/{id}/receive`、`POST /api/upstream/work-orders/receive-via-intake[-batch]`
  - 流程：导入映射 → 收单 →（可选）产品匹配 → **设备范围**工艺下发 / 开工（`WorkStartRequest.DeviceScope`）
- PullAdapter：入口 `channelType=PullApi` 的 `pullConfig`（baseUrl/path/鉴权/轮询/itemsJsonPath）
  - 立即拉取：`POST /api/config/work-intake-profiles/{id}/pull-now`
  - 后台：`WorkOrderPullHostedService`（按各入口 `pollIntervalSeconds`，最短 10s）
- 前端：工单入口页 Pull 表单 + 立即拉取；工单「映射导入」可选工单入口模式

### 26.8 2026-08-11 落地说明（R5）

**工艺匹配 = 取值方案组（Template）**
- `recipe_match_profile_id` / `TemplateRecipeId`：绑定 **Template** 配方 ID
- `MatchAsync(..., templateRecipeId)`：只在该模板下的 Specific 取值方案中匹配，模板自身作回退
- 工单入口可配置「工艺模板」；入口收单/信号 Resolve 下发时带上该范围

**旧全量下发收敛**
- SQL：`SQL/20260811_recipe_download_device_scope.sql`（任务表 `device_scope`）
- 重试保留原 `DeviceScope`（缺省时单设备明细可推断）
- `Modules.RecipeRequireDeviceScope`（默认 false）：为 true 时无 scope 拒绝下发
- 入口路径强制 `RequireDeviceScope=true`
- 多设备且无 scope：打 Warning 日志；人工下发页二次确认；旧上游收单提示改用 `receive-via-intake`

### 26.9 2026-08-13 落地说明（工艺参数表主路径）

- SQL：`SQL/20260813_process_sheets.sql`（需执行）
- 触发规则动作 `DownloadProcessSheet`：属性匹配 → 写设备；前端触发规则可选「下发工艺参数表」
- 配置页「工艺参数表」表格编辑；工单入口 UX 改为四种来源一体（推/拉/导/信号）
- 旧 Template/Specific 配方保留，菜单标「工艺配方(旧)」
- **入口/开工下发**：`WorkIntake` / `WorkStart` **优先工艺参数表**，未命中再回退旧配方

### 26.10 2026-08-13 子前端 MVP

- SQL：`SQL/20260813_sub_frontends.sql`（`sub_frontends`：code/nav_mode/layout_json）
- API：`/api/config/sub-frontends` CRUD；运行时 `GET /api/sub-frontends/by-code/{code}`
- 布局控件：`text` / `signal` / `writeButton`（写入+可选恢复）；导航 `sidebar` | `bottom`
- 前端：配置 → **子前端**；运行 `/shopfloor/console/{code}` 或 `shopfloor.html#/console/{code}`
- 布局编辑：全屏拖拽画布（对齐大屏编辑器交互：移动/缩放/属性面板）；创建后进入编辑器
- 线边入口：Shopfloor 首页列出已启用操作台；「打开操作台」即现场界面
- **2026-08-15**：左侧面板可拖放到画布；新增 `image`（图纸 URL）、`workOrderPanel`（开工/报工）控件；工单入口试跑文案对齐工艺参数表优先下发
- **2026-08-15（简便操作）**：
  - 写入按钮：`点按`（可设 N ms 自动恢复）/ `长按`（按下写、松开恢复）
  - 图纸控件：开启「跟随产品切图」后按产品类型映射 URL
  - 触发动作「子前端显示产品/图纸」`PublishSubFrontendContext`（建议：解析工单入口 → 本动作）
- 后续：图纸本地上传、拉取 URL 参数模板可视化

### 26.11 2026-08-15 信号联动 UX 简化

- 触发规则页改为「选信号名 → 点常用场景 → 保存热重载」主路径
- **即时联动（InstantEvent）** 默认；支持边沿（开关量）与数值两种触发方式
- 常用场景一键填动作；列表展示信号名称与动作摘要

### 26.12 2026-08-15 移除旧工艺配方（Template/Specific）

- **前端**：删除「工艺配方(旧)」配置页、工艺下发菜单、产品类型「工艺数值」、线边/工单页旧配方面板；触发动作不再提供 `DownloadRecipe`
- **后端**：入口/开工/上游收单 **只走工艺参数表**；取消 `DownloadRecipe` 动作注册；旧 Recipe 服务/表保留（历史数据与 API 暂留，默认不再被业务路径调用）
- 工艺主路径唯一：**配置 → 工艺参数表**

### 26.13 2026-08-29 分段工艺库（库2）

- SQL：先执行 `20260829_segment_process.sql` 可跳过；**请执行升级脚本** `SQL/20260829_segment_process_v2.sql`
- **表现对齐库1**：列=参数（焊接速度/电流等）+ 组内偏移；行=键值条件 + 单元格；写入组=每组起点（组内连续、组间可断）
- 条件键来源：`SegmentGap`（本段缝隙）/ `ProductAttribute` / `Signal` / `Custom`；运算符含 `Between`（首档双侧闭，其后左开右闭）
- 两拍动作不变：`CollectSegmentGaps` → `DownloadSegmentProcess`
- **不再手写 writeConfig JSON**
- 写入组按 `deviceType` 适配 FANUC（R/PR/DI…）与西门子（DB/I/Q/M）
- PR 单元格支持 6 轴值（与写入调试一致）

### 26.14 2026-09-01 条件选择器 + Excel 导入

- 工艺参数表条件：可选 **产品属性 / 信号 / 自定义**（非纯手写键）；匹配时信号条件读实时值
- SQL：`SQL/20260901_process_sheet_condition_sources.sql`（`source_type` / `signal_config_id`）
- 工艺参数表、分段工艺库均支持：**下载导入模板** → 填 Excel → **导入**（导入后需点保存表格落库）

### 26.15 2026-09-04 追溯模式 + 工艺多拍编排（决策锁定）

**追溯 `traceMode`（与工艺编排正交）**

| 值 | 含义 |
|----|------|
| `Product`（默认） | 现有路子：可匹配/占位创建产品；会话可绑 productId |
| `WorkOrder` | **禁止创建产品**（含 CreatePlaceholder）；追溯以 workOrderId 为主 |

挂载：工单入口 `work_intake_profiles.trace_mode`；触发规则产品策略 JSON 可带 `traceMode`。

**工艺编排（触发规则一条条动作拼，非入口写死流水线）**

典型顺序：① 写工单信息到设备（**映射必须配齐，否则失败**）→ ② 可读多次信号/握手 → ③ 合成匹配条件（**同键信号优先于工单属性**）→ ④ 下发工艺参数表 / 分段工艺。

实施切片：S1 TraceMode 禁建产品 → S2 WriteWorkOrderInfo → S3 ReadSignals+Compose → S4 会话/追溯挂 ID。

**S1（已落地）**：`TraceModes`；入口 `trace_mode`（SQL `20260904_trace_mode.sql`）；工单模式跳过产品匹配/禁建；规则产品策略 `traceMode` + CreatePlaceholder 拦截；前端入口/触发规则可选。

**S2（已落地）**：规则动作 `WriteWorkOrderInfo`：`mappings[]`（Field/Attribute → signalConfigId）必配，缺映射/缺源值失败；支持 FANUC/西门子信号表解析后批量写入。

**S3（已落地）**：`ReadSignals`（读信号→MatchAttributes）、`ComposeMatchAttributes`（工单属性打底 + 信号同键覆盖）。

**S4（已落地）**：`DownloadProcessSheet` 优先用动作链 `MatchAttributes`；主会话可挂 `work_order_id`（SQL `20260904_session_work_order_id.sql`）；WorkOrder TraceMode 跳过产品获取；动作产出的 productId/workOrderId 回写会话。

---

---

## 27. 2026-09-05 → 2026-12-05 增量对账（以代码为准）

本章是最近一次"代码 vs 文档"的对账，补齐第 26 节之后的落地项，并记录代码审查发现的现存缺陷。

### 27.1 自愈链（进程级）

| 项 | 落点 | 现状 |
|----|------|------|
| Windows 服务托管 | `Program.cs:46` `builder.Host.UseWindowsService()`；csproj 引入 `Microsoft.Extensions.Hosting.WindowsServices 8.0.1` | 对接 SCM 生命周期，工作目录固定为程序目录 |
| 后台任务故障语义 | `HostOptions.BackgroundServiceExceptionBehavior = StopHost`（`Program.cs:51-55`） | 关键后台任务抛未捕获异常即停宿主 |
| 退出码 | `Hosting/BackgroundServiceFaultExitCodeLoggerProvider.cs`（`EventId` 命中 `BackgroundServiceFaulted` / `BackgroundServiceStoppingHost` 即置 `Environment.ExitCode=1`），顶层 catch 同样置 1 | SCM 才会触发 failure 重启 |
| 服务恢复策略 | `deploy/install-service.ps1`：`sc failure reset= 3600 actions= restart/5000/restart/30000/restart/60000` + `failureflag 1`；`upgrade-service.ps1` 升级时补齐 | 需管理员执行 |
| 依赖与启动等待 | `install-service.ps1 -DependOn "MySQL80"`；`Program.cs` `WaitForDatabaseReadyAsync`（60s，2s 一次重试） | 开机 MySQL 慢不再导致整站自杀 |
| 设备级看门狗 | `DeviceCollectionOrchestrator`：`RestartDelay=5s`、`MaxRestartAttempts=10`、`ScheduleAutoRestart`、`IsAbandoned`；`Worker` 每 30s `ReconcileEnabledDevicesAsync` 补差集 | 采集任务异常退出自动重建，连续失败标记放弃 |

### 27.2 时序写入链路（重做）

`Services/TimeSeries/`：

- `QueuedTimeSeriesWriter`：有界 channel（`QueueCapacity=256` 批、`MaxPendingPoints=150000` 点双重限制）；写入失败**有限重入队**（`MaxRequeueAttempts=3`）；连续 5 次失败熔断 30s 并**降采样**（`DownsampleEveryN=5`）；队列满或熔断期间落本地 spool；空闲与写通后回灌。
- `InfluxWriteSpool`：单批一个 JSON 文件，tmp + move 原子写，上限 5000 文件 / 512MB，超限删最旧。
- `InfluxDbWriter`：底层 3 次重试，退避 1s/2s/4s。
- 停机：`StopAsync` → 完成写入 → 排空 channel → 等 worker ≤10s → `DrainRemainingToSpool()`，不再丢最后一批。
- 保留期：`InfluxDbRetentionEnsureService` 按 `RetentionHours=720` 校准 bucket；**`RetentionApply` 默认 `false`，只告警不改桶**（避免静默删历史数据）。
- 指标：`/api/health/system` 暴露 `writer{pendingBatches,pendingPoints,queueCapacity,maxPendingPoints,spoolFiles,spoolEnabled,dropped,spooled,downsampled,circuitOpen}`。

### 27.3 事件引擎

- 单读者 → **按设备分片**：`DispatchToDeviceShard` 为每台设备建独立 channel + worker，`RunDeviceShardAsync` 内 FIFO 串行；一台设备的慢动作不再阻塞其它设备。
- 状态可观测：`TriggerEngineStatus`（Starting/Running/Failed）+ `LastError`，`StartAsync` 失败 fail-fast，`ObserveBackgroundTask` 用 `ContinueWith(OnlyOnFaulted)` 标记 Failed，`/api/health/system` 的 `triggerEngine` 字段可读。
- 启动：`Program.cs` 改为 `await triggerEngine.StartAsync(...)`，规则加载/会话恢复失败直接退出且退出码 1。

### 27.4 采集侧

- `DeviceHeartbeatHostedService` + `DeviceHeartbeatChannelService`：设备心跳写值（`交替翻转`/`固定值`），墙钟对齐、错拍跳过、在途跳拍，独立连接通道与采集隔离；配置 3s 同步，周期/信号变化热更新。
- 采集参数：`FanucRegistration` 的 R/PR 注册范围从配置读取（R 200~1099、PR 1~100）；`RegisterSignalsAsync` 为空实现并返回 true（日志"注册成功"并不代表真的注册，超出范围无数据）。
- 采集守护与重启见 27.1；周期仍为"读完一周期后固定延时"，不补偿采集耗时。

### 27.5 业务增量

| 功能 | 落点 |
|------|------|
| 工单属性计算规则 | `work_order_attribute_definitions.compute_rule_json` + `Services/WorkOrder/WorkOrderAttributeCompute.cs`（拓扑排序、依赖求值、`Enabled` 开关） |
| 暂存筛选（staged filters） | `Services/Events/Attributes/StagedFilterStore.cs`、`AttributeMappingEngine` 注册暂存名；`GET /api/config/action-flows/staged-filters` 提供下拉目录；工艺下发/读缝隙动作可指定 `stagedFilterNames` |
| 异步 HTTP 通知 | `HttpNotifyActionQueue`（后台队列 + `HttpNotifyUpstreamActionHandler`） |
| 媒体文件 | `FileStorageService`，`/api/files/upload`、`/media/*` 静态目录，单文件 8MB，扩展名白名单 |
| 管理端权限 | `admin_users.allowed_pages_json` 驱动前端菜单与配置子页；`capabilities_json`、`allowed_device_names_json` 已建列但代码未接线 |
| 操作审计 | `op_log` 表已建，代码未写入，属预留 |

### 27.6 部署与迁移

- `deploy/db-migrate.ps1`：按 `schema_version` 增量执行 `src/FanucDataCollector/SQL/20*.sql`；`-BaselineExisting` 用于接管已有库；`-FromScript` 可从指定脚本续跑。
- 根目录 `SQL/` 下的大屏历史脚本（`20261002_*`、`20261005_*`）不在扫描范围内，新环境需手工执行。
- 服务脚本：`install-service.ps1`（`-ExePath` 必填、`-DependOn` 可选、内置 failure 策略）、`upgrade-service.ps1`、`uninstall-service.ps1`。
- 日志：Serilog 写 `../../Logs/log-.txt` 与 `log-json-.json`，按天滚动、保留 7 天、单文件 100MB。生产若改目录，需同步改 `appsettings.Production.json`。

### 27.7 已知缺陷（静态审查，未修复）

按影响排序，均为"界面能配、运行不报错、结果不对"的静默类：

1. **R 寄存器数值触发失效**：`EventTriggerEngine.ProcessSignalChangedEventAsync` 用 `Convert.ToBoolean(double)` 判定信号类型，非 0 值得到 `true` 而不抛异常，`isBoolSignal` 恒为真，`numericTriggered` 分支（`!isBoolSignal`）永不进入 → 数值条件（GreaterThan/LessThan/Equals/Between）规则全部不触发，且无日志。
2. **报工无上限、无并发控制**：`WorkExecutionService.ReportAsync` 只挡负数，`wo.CompletedQty += req.Qty` 读改写，无并发令牌；`ReportWorkActionHandler` 默认数量 1 且不校验结果。
3. **工艺条件列 "0" 被当占位符**：`ProcessSheetService` 保存时空单元格写 `"0"`，而 `MatchPlaceholder` 把 `"0"` 当忽略值 → 条件列为 0 的行整列不参与匹配，命中错行。
4. **分段工艺布尔列解析过窄**：`SegmentProcessService` 只认 `1/true/True/TRUE/ON/on`，其余（`Y`、`是`、空）静默写 `false`。
5. **FANUC 信号的"启用"是死字段**：`DeviceSignalDto.Enable` 在 FANUC 实体与表里都不存在，`DeviceSignalMapper.FromFanuc` 硬编码 `Enable=true`；Excel 导入的"启用=否"对 FANUC 无效，而 `EnableAlarm` 又被采集循环当作"参与采集"的开关。
6. **信号 ID 无外键**：`signal_config_id` 在 `trigger_rules`、工艺表、分段工艺、收单入口等表都是裸列；`replace` 整表替换与自增归零会让规则指向死 ID 或错绑到别的信号。
7. **开工不下发工艺**：页面开工弹窗不传 `deviceScope`，`WorkExecutionService` 仅在 DeviceScope 非空时下发工艺，且无论成败都把工单置 Active。
8. **写入超时不可取消**：`FanucCommunication` 的写入委托在 STA 线程执行，超时只取消 Task，机器人仍会被写入，前端重试即重复写。
9. **工艺下发无回读校验**：`RobotWriteService` 拆批后中途异常，已写批次结果丢失，工单仍可能置 Active。
10. **产品类型编辑/删除为空实现**：前端 `ProductTypeConfig.vue` 编辑与删除仅 `// TODO`。

### 27.8 后续待办

- P0：修 27.7 的 1、2、3、5、6、7 六条；对 8、9 增加"写入前预检 + 幂等键 + 失败回滚/补偿"。
- P1：`EnforceAllApi` 按现场启用；`op_log` 接线并记录配置变更、写入、登录；信号 ID 增加引用校验（删除/替换前提示影响面）。
- P2：`capabilities_json` / `allowed_device_names_json` 落地为接口级权限与设备范围；采集周期补偿；hang 探针（计划任务每 3 分钟探 `/api/health/quick-check`，`connectedDeviceCount < totalDeviceCount` 连续 3 次即重启服务）。
