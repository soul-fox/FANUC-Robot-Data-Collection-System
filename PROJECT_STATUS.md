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

## 4. 当前状态（2026-06-29）
- 代码结构优化已完成
- Worker 与数据采集逻辑已解耦
- Serilog 日志系统已通过 appsettings.json 配置
- 基础 Worker Service 已可正常运行
- 采用 **DeviceConfigDto + DeviceCollectorFactory** 架构（放弃复杂多态模型）
- 目录结构按设备分类（Options/、Services/ 下按设备建子文件夹）
- `IDeviceCollector` 接口已稳定，接口方法为 `StartAsync(DeviceConfigDto config, CancellationToken)`
- **2026-06-29 决策**：采用简化的 DeviceConfigDto + 工厂模式架构，保持核心接口稳定性，为后续多设备扩展做准备

## 5. 开放问题 / 待办
- FRRJIF 正版授权是否已购买？
- 具体要采集的信号清单（地址 + 安全范围）还未提供
- 工件批号-焊缝号获取方式需确认
- 配置数据是否需要存储到 MySQL（还是保留在 JSON 文件）
- 前端配置界面的技术选型

## 6. 最近决策记录
- 2026-06-28：重新整理项目结构，删除旧仓库后重建
- 2026-06-28：完成代码结构优化（引入 IDeviceCollector 和 RobotDataCollector）
- 2026-06-29：完成 Serilog 配置迁移到 appsettings.json
- 2026-06-29：新增需求 - 支持前端动态修改采集配置、系统需支持多种设备类型
- **2026-06-29**：采用简化架构 - 放弃复杂多态模型，改为 DeviceConfigDto + DeviceCollectorFactory
- **2026-06-29**：目录结构调整为按设备分类（Options/ 和 Services/ 下按设备建子文件夹）
- **2026-06-29**：架构基础已完成并测试通过，准备进入 FRRJIF 集成阶段

## 7. 开发路线规划

### 阶段 1：配置系统与可扩展架构构建（已基本完成）
- 采用 `DeviceConfigDto` + `DeviceCollectorFactory` 架构
- `IDeviceCollector` 接口已稳定（`StartAsync(DeviceConfigDto config, CancellationToken)`）
- 目录结构按设备分类（Options/Fanuc/ 、 Services/Fanuc/ 等）

### 阶段 2：FANUC 机器人采集实现（当前推荐）
- FRRJIF.DLL 引用与 STA 线程处理
- 实现 FANUC 机器人连接、数据读取、状态监控
- 将采集逻辑集成到 `FanucCollector`

### 阶段 3：PLC 采集模块开发
- 实现各种 PLC 协议支持

### 阶段 4：前端配置界面开发
- 开发 Web API 和前端配置页面

### 阶段 5：业务逻辑完善
- 报警引擎、工件关联等

## 8. 开发原则
- 优先保证核心接口稳定性
- 采用简化的 DTO + 工厂模式，避免过度设计
- 目录结构按设备分类，便于扩展
- 阶段性开发，每个阶段结束后更新文档