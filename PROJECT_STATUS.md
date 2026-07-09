（请将下面新增内容追加到原 Section 21 末尾）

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
3. 继续推进 B4~B6 子阶段。

---
（以上为新增内容，追加于原第21章末尾）