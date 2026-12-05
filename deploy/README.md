# deploy 工具包（后台采集服务）

## 文档

| 文档 | 说明 |
|------|------|
| **[部署说明.md](./部署说明.md)** | **总部署说明**：后台步骤、克隆迁移、**第 8 节脚本何时跑/怎么跑/改哪里** |
| [实施手册.md](./实施手册.md) | 升级测试时鉴权 / License 等行为开关约定 |

前端自启脚本在 **`fanuc-dashboard/deploy/`**（见该目录 README）；总流程以《部署说明》为准。

## 脚本与模板

- `db-migrate.ps1` — 数据库增量迁移（`schema_version`）
- `install-service.ps1` / `upgrade-service.ps1` / `uninstall-service.ps1` — Windows 服务
- `appsettings.Production.template.json` — 外置配置模板

升级勿覆盖现场 `appsettings.Production.json`。
