# FANUC 机器人数据采集系统（后端）

一套面向焊装/机加车间的机器人数据采集与产线执行系统。后端负责设备通信、实时数据、报警、工艺下发与工单执行，前端 `fanuc-dashboard`（Vue 3）负责监控、配置与现场看板。

系统在同一进程里跑两件事：ASP.NET Core Web API（配置、查询、写入、鉴权）和后台采集宿主（每台设备一个采集循环、事件触发引擎、时序写入、心跳、大屏统计）。对外是一个 HTTP 服务，可由 Windows 服务管理器托管。

## 能力范围

| 域 | 已实现 |
|----|--------|
| 设备采集 | FANUC（FRRJIF，STA 线程）、SIEMENS S7（S7netplus）；设备级热启停；断线指数退避重连；采集任务异常自动拉起 |
| 信号配置 | 设备与信号全部落库，前端可改；信号按设备类型分表（`signal_fanucconfigs` / `signal_siemens_configs`） |
| 实时推送 | SignalR `/hubs/datacollection`，按设备分组推送信号批次、连接状态、报警、规则事件 |
| 时序存储 | InfluxDB bucket `robot_data`，measurement `robot_signal`；异步队列 + 失败重入队 + 熔断降采样 + 本地 spool 落盘回灌 |
| 事件触发 | `TriggerRule` 三种用途：主会话（MainSession）、记录窗口（RecordingWindow）、即时事件（InstantEvent），外加 RecordingWindowAlarm；按设备分片并行处理 |
| 规则动作 | 19 种内置动作处理器 + 可视化动作流（条件分支、引用子流、试跑） |
| 产品与追溯 | EAV 产品模型、产品匹配规则、时序追溯查询；`traceMode` 支持 Product / WorkOrder 两种追溯口径 |
| 工艺 | 工艺参数表（条件列 + 参数列）、分段工艺库、Excel 导入、多拍编排下发 |
| 工单 | 工单类型/属性（含属性计算规则）、产线工位、计划规则、导入映射、四类收单通道、开工/报工/暂停 |
| 机器人写入 | 白名单 + 值域校验 + 每设备限流 + 自动拆批 + 审计日志；写入调试页 |
| 展示 | 数据大屏（Widget 引擎 / 记录 / 点检 / 保养 / KPI）、子前端工作台、线边操作台 |
| 运维 | 健康指标接口、Serilog 双通道日志、Windows 服务安装/升级脚本、数据库增量迁移 |

## 技术栈

- .NET 8（`Microsoft.NET.Sdk.Web`），ASP.NET Core Web API + `BackgroundService` 同进程
- MySQL 8.0（Pomelo 8.0.2），InfluxDB 2.x（InfluxDB.Client 5.1.0）
- S7netplus 0.20.0（西门子）、FRRJIF（`Lib/RobotInterfaceDotNet.dll`，发那科官方接口）
- SignalR、JWT（`System.IdentityModel.Tokens.Jwt`）、Serilog（控制台 + 文本 + JSON）
- `Microsoft.Extensions.Hosting.WindowsServices`（Windows 服务托管）
- Swagger 仅在 Development 下开启

## 目录结构

```text
src/FanucDataCollector/
├── Program.cs                    # 依赖注册、中间件、启动/停机顺序（fail-fast）
├── Worker.cs                     # 保活循环 + 每 30s 设备差集巡检
├── Hosting/                      # 后台任务故障时把进程退出码置 1 的 LoggerProvider
├── Controllers/                  # 24 个 API 控制器
├── Hubs/DataCollectionHub.cs     # SignalR，按设备分组
├── Middleware/                   # 上游 API Key、管理端鉴权
├── Data/                         # DbContext + 实体 + EF 配置
├── Options/                      # 设备/信号/写入/鉴权/模块开关等配置模型
├── Services/
│   ├── Fanuc/                    # FRRJIF 通信、机器人管理、采集循环
│   ├── Siemens/                  # S7 通信与采集
│   ├── Events/                   # 事件总线、触发引擎、动作处理器、动作流、属性映射
│   ├── TimeSeries/               # Influx 写入、队列、spool、保留期
│   ├── Monitoring/               # 健康指标、异常分类与恢复策略、日志上下文
│   ├── Product*/ ProductMatch/   # 产品 EAV、匹配、追溯
│   ├── WorkOrder/ WorkIntake/    # 工单、报工、收单、计划、导入
│   ├── Sheets/ SegmentProcess/   # 工艺参数表、分段工艺库、占位符规则
│   ├── Lookup/ Write/ Files/     # 中间表、机器人写入、媒体文件
│   ├── SubFrontendNs/ BigScreenNs/ # 子前端、大屏
│   └── AdminAuth/ Upstream/      # 管理端登录、上游推送
├── SQL/                          # DB.sql + 47 个增量脚本（schema_version 驱动）
└── appsettings.json
deploy/                           # 迁移、安装、升级、卸载脚本与实施手册
```

## 快速开始（开发环境）

前置：MySQL 8.0、InfluxDB（默认 `http://localhost:8899`，org `fanuc`，bucket `robot_data`）、.NET 8 SDK。

```powershell
# 1. 建库与增量迁移
.\deploy\db-migrate.ps1                # 首次用 -BaselineExisting，见 deploy/README.md

# 2. 跑后端
cd src\FanucDataCollector
dotnet run                              # 监听 http://0.0.0.0:5000

# 3. 跑前端（另一个仓库）
cd D:\nodeJSProject\robotGetValue\fanuc-dashboard
pnpm install
pnpm dev                                # http://localhost:5173，代理 /api /hubs /media 到 5000
```

首次访问前端会引导创建超级管理员（`POST /api/auth/bootstrap`，仅当 `admin_users` 为空时可用）。

## 部署为 Windows 服务

```powershell
# 安装（自动写入失败重启策略，可指定依赖服务）
.\deploy\install-service.ps1 -ServiceName "FanucDataCollector" `
    -ExePath "D:\App\FanucDataCollector\FanucDataCollector.exe" `
    -DependOn "MySQL80"

.\deploy\upgrade-service.ps1   # 升级：替换文件、补齐 failure 策略、重启
.\deploy\uninstall-service.ps1 # 卸载
```

生产配置用 `deploy/appsettings.Production.template.json` 覆盖连接串、JWT 密钥与上游 API Key。日志默认落在程序目录上两级的 `Logs/`，由 `UseWindowsService()` 把工作目录固定为程序目录，因此相对路径稳定。

## 关键配置（`appsettings.json`）

| 节 | 作用 | 当前默认 |
|----|------|----------|
| `ConnectionStrings:DefaultConnection` | MySQL | `device_collection`，命令超时 300s |
| `InfluxDB` | 时序库与写入策略 | 8899 端口；`QueueCapacity=256`、`MaxPendingPoints=150000`、`MaxRequeueAttempts=3`、熔断 5 次/30s、降采样 1/5、spool 目录 `App_Data/influx_spool` |
| `InfluxDB:RetentionApply` | 是否按 `RetentionHours` 改写 bucket 保留期 | `false`（只告警不改桶） |
| `FanucRegistration` | R / PR 注册范围 | R 200~1099，PR 1~100 |
| `RobotWrite` | 写入限流与校验 | 每设备 8 个挂起、单批 50 条、超时 5~15s，强制已配置信号与值域校验 |
| `MatchIgnore:Placeholders` | 工艺匹配视为空的值 | `"" / null / 0 / 9999 / - / --` |
| `Modules` | 模块开关 | 写入调试、大屏、工单、配方、上游全开 |
| `AdminAuth` | 管理端鉴权 | 启用；`EnforceAllApi=false`（仅 `/api/admin/**` 强制） |
| `FileStorage` | 媒体文件 | `App_Data/media`，`/media`，单文件 8MB |
| `Upstream` | 上游接口鉴权 | `ApiKey`，为空时不校验 |

## API 概览

统一前缀 `/api`，响应体为 `{ success, data, message }`。

| 前缀 | 说明 |
|------|------|
| `/api/config` | 设备、信号、触发规则、报警阈值、重载规则 |
| `/api/config/action-flows` | 动作流 CRUD、试跑、暂存筛选目录 |
| `/api/config/{product-match-profiles,work-intake-profiles,work-order-import-profiles,work-order-plan-profiles,lookup-tables,big-screens}` | 各类配置对象 |
| `/api/products`、`/api/traceability/products` | 产品 EAV、绑定、追溯查询 |
| `/api/work-orders`、`/api/upstream/work-orders` | 工单执行与外部收单 |
| `/api/process-sheets`、`/api/segment-process-libraries` | 工艺参数表、分段工艺库 |
| `/api/devices/{deviceName}/write` | 机器人写入与写入能力查询 |
| `/api/alarms`、`/api/health`、`/api/auth`、`/api/admin/users`、`/api/modules`、`/api/files`、`/api/big-screen*` | 报警、健康、登录、账号、模块开关、文件、大屏 |
| `/hubs/datacollection` | SignalR 实时通道 |

## 关键约定

- **多设备优先**：新增设备类型必须走"设备主表 + 按类型分信号表 + Collector + Factory 分支 + API 分支"，禁止把逻辑写死成 FANUC。详见 `PROJECT_STATUS.md` 第 8 节。
- **采集开关**：当前 FANUC 采集以信号上的 `EnableAlarm` 作为参与采集的标记（历史遗留，见 PROJECT_STATUS 第 27 节已知问题）。
- **信号 ID 会被重建**：`replace` 整表替换与自增归零都会改变信号 ID，而触发规则/工艺表等只存裸 ID、无外键。改动前务必确认引用。
- **单进程故障语义**：关键后台任务抛未捕获异常时宿主停止，进程退出码置 1，由 SCM 的 failure 策略拉起；采集任务异常由 `DeviceCollectionOrchestrator` 在 5s 后自动重建，连续 10 次失败后放弃并记录。

## 相关文档

- [`PROJECT_STATUS.md`](PROJECT_STATUS.md)：架构决策、模块清单、历史开发日志、已知问题
- [`deploy/实施手册.md`](deploy/实施手册.md)：现场实施步骤
- [`deploy/部署说明.md`](deploy/部署说明.md)：部署参数与脚本说明
- 前端仓库 `fanuc-dashboard`

## 许可

内部项目，未经授权不得传播。
