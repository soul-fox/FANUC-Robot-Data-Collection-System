# FANUC 机器人数据采集系统

本系统用于稳定高可靠地采集发那科机器人生产数据，支持工件批号-型号-焊缝号关联、前端动态配置、多设备类型扩展以及长期数据存储。

## 核心需求

- 高可靠采集发那科机器人数据
- 支持前端界面动态修改采集配置
- 系统具备良好扩展性，可支持多种设备类型（FANUC 机器人 + PLC 等）
- 工件数据与批号-型号-焊缝号关联
- 安全范围超限报警与归档
- 数据保存半年以上

## 技术栈

- **.NET 8** Worker Service
- **FRRJIF.DLL** 发那科机器人官方接口
- **MySQL 8.0**
- **Serilog** 日志
- **Vue 3** 前端（本地 Kiosk 模式）
- **SignalR** 实时通信

## 项目结构

```text
FANUC-Robot-Data-Collection-System/
├── .gitignore
├── README.md
├── PROJECT_STATUS.md
├── FANUC-Robot-Data-Collection-System.sln
├── src/
│   └── FanucDataCollector/
│       ├── FanucDataCollector.csproj
│       ├── Program.cs
│       ├── Worker.cs
│       ├── appsettings.json
│       ├── appsettings.Development.json
│       ├── Properties/
│       ├── Options/
│       │   ├── DeviceCollectionOptions.cs
│       │   ├── DeviceConfigDto.cs
│       │   └── Fanuc/
│       │       └── FanucConfig.cs
│       └── Services/
│           ├── IDeviceCollector.cs
│           ├── DeviceCollectorFactory.cs
│           └── Fanuc/
│               └── FanucCollector.cs
└── Logs/                    # 运行时自动生成
```

## 开发路线

详细开发路线请参看 [`PROJECT_STATUS.md`](PROJECT_STATUS.md) 中的「开发路线规划」章节。

## 如何运行

1. 使用 Visual Studio 2022 打开解决方案
2. 确保已安装 .NET 8 SDK
3. 按 F5 运行 Worker Service
4. 查看 `Logs` 文件夹中的日志输出

## 许可

内部项目，未经授权不得传播。