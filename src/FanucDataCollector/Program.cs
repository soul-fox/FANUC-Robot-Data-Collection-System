using FanucDataCollector.Data;
using FanucDataCollector.Hosting;
using FanucDataCollector.Options;
using FanucDataCollector.Services;
using FanucDataCollector.Services.Events;
using FanucDataCollector.Services.Events.ActionFlows;
using FanucDataCollector.Services.Events.Actions;
using FanucDataCollector.Services.Events.Actions.Handlers;
using FanucDataCollector.Services.Fanuc;
using FanucDataCollector.Services.Siemens;
using FanucDataCollector.Services.Monitoring;
using FanucDataCollector.Services.Product;
using FanucDataCollector.Services.Session;
using FanucDataCollector.Services.TimeSeries;
using FanucDataCollector.Services.Write;
using FanucDataCollector.Services.WorkOrder;
using FanucDataCollector.Services.ProductMatch;
using FanucDataCollector.Services.WorkIntake;
using FanucDataCollector.Services.Recipe;
using FanucDataCollector.Services.Sheets;
using FanucDataCollector.Services.SegmentProcessNs;
using FanucDataCollector.Services.Lookup;
using FanucDataCollector.Services.SubFrontendNs;
using FanucDataCollector.Services.BigScreenNs;
using FanucDataCollector.Services.Files;
using FanucDataCollector.Services.Upstream;
using FanucDataCollector.Services.AdminAuth;
using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Serilog;
using FanucDataCollector.Hubs;

namespace FanucDataCollector
{
    public class Program
    {
        public static async Task Main(string[] args)
        {
            // 使用WebApplication.CreateBuilder创建应用程序构建器
            var builder = WebApplication.CreateBuilder(args);

            // Windows 服务：对接 SCM 生命周期，并把工作目录设为 BaseDirectory（Serilog 相对路径才稳）。
            // 控制台 / dotnet run 下为无操作，不影响现有开发调试。
            builder.Host.UseWindowsService();

            // 关键 BackgroundService（Worker/采集/队列等）未捕获异常时：停止整个宿主。
            // 不要配 Ignore（假活）+ 全局 Environment.Exit(1)（误杀）这一对矛盾策略；
            // 停机后由 Windows 服务 failure 策略 / 看门狗拉起即可。
            builder.Services.Configure<HostOptions>(options =>
            {
                options.BackgroundServiceExceptionBehavior =
                    BackgroundServiceExceptionBehavior.StopHost;
            });

            // StopHost 时 RunAsync 往往正常返回且默认 ExitCode=0，SCM failure 不触发；
            // 用 Host 故障日志把 ExitCode 标为 1（正常停机不会打该日志）。
            builder.Logging.AddProvider(new BackgroundServiceFaultExitCodeLoggerProvider());

            // ==================== Serilog 配置 ====================
            // 从 appsettings.json 读取 Serilog 配置
            builder.Services.AddSerilog((services, loggerConfiguration) =>
            {
                loggerConfiguration
                    .ReadFrom.Configuration(builder.Configuration)
                    .Enrich.FromLogContext();
            });
            // ✅ DI 容器中的 ILogger<T> 现在使用 Serilog

            try
            {
                Log.Information("=== FanucDataCollector 服务启动 ===");

                // ==================== ✅ 新增：Web API 支持 ====================
                builder.Services.AddControllers();
                builder.Services.AddEndpointsApiExplorer();
                builder.Services.AddSwaggerGen(c =>
                {
                    c.SwaggerDoc("v1", new Microsoft.OpenApi.Models.OpenApiInfo
                    {
                        Title = "FANUC 数据采集系统 API",
                        Version = "v1",
                        Description = "产品绑定、数据查询等接口"
                    });
                });

                // ==================== SignalR配置 ====================
                builder.Services.AddSignalR(Options =>
                {
                    Options.EnableDetailedErrors = builder.Environment.IsDevelopment();
                    Options.KeepAliveInterval = TimeSpan.FromSeconds(15);
                    Options.ClientTimeoutInterval = TimeSpan.FromSeconds(30);
                });




                // ==================== 注册服务 ====================

                // ==================== 事件总线注册 ====================
                builder.Services.AddSingleton<IEventPublisher, InMemoryEventPublisher>();
                builder.Services.AddSingleton<EventTriggerEngine>();

                // ==================== InfluxDB 配置 ====================
                builder.Services.Configure<InfluxDBOptions>(builder.Configuration.GetSection("InfluxDB"));

                // ==================== 注册 InfluxDBClient（供 EventTriggerEngine 查询 Recording Window 数据使用） ====================
                var influxOptions = builder.Configuration.GetSection("InfluxDB").Get<InfluxDBOptions>();
                if (influxOptions != null && !string.IsNullOrEmpty(influxOptions.Url))
                {
                    var clientOptions = new InfluxDB.Client.InfluxDBClientOptions(influxOptions.Url)
                    {
                        Token = influxOptions.Token,
                        Org = influxOptions.Organization
                    };
                    var influxClient = new InfluxDB.Client.InfluxDBClient(clientOptions);
                    builder.Services.AddSingleton(influxClient);   // 注册为 Singleton，供查询使用
                    builder.Services.AddSingleton(influxOptions);  //把InfluxDBOptions注册为单例，供其他服务使用

                    builder.Services.AddHostedService<InfluxDbRetentionEnsureService>();
                    builder.Services.AddHostedService<InfluxDbCleanupService>();
                }

                // 注册时序数据写入：底层写 + 异步队列（失败重入队/熔断降采样）+ 本地 spool 回灌
                builder.Services.AddSingleton<InfluxDbWriter>();
                builder.Services.AddSingleton<InfluxWriteSpool>();
                builder.Services.AddSingleton<QueuedTimeSeriesWriter>();
                builder.Services.AddSingleton<ITimeSeriesWriter>(sp => sp.GetRequiredService<QueuedTimeSeriesWriter>());
                builder.Services.AddHostedService(sp => sp.GetRequiredService<QueuedTimeSeriesWriter>());

                // ==================== 数据库配置 ====================
                var connectionString = builder.Configuration.GetConnectionString("DefaultConnection");
                // 固定版本，避免启动时 AutoDetect 偶发连不上导致整站起不来；并开启瞬断重试
                var serverVersion = new MySqlServerVersion(new Version(8, 0, 36));

                builder.Services.AddDbContext<DeviceCollectionDbContext>(options =>
                    options.UseMySql(connectionString, serverVersion, mySql =>
                    {
                        mySql.CommandTimeout(300);
                        mySql.EnableRetryOnFailure(
                            maxRetryCount: 5,
                            maxRetryDelay: TimeSpan.FromSeconds(10),
                            errorNumbersToAdd: null);
                    }));

                // ==================== 注册服务 ====================
                builder.Services.AddScoped<IDeviceConfigurationService, DeviceConfigurationService>();

                // 注册发那科机器人管理器（单例模式，确保长期持有连接）
                builder.Services.AddSingleton<FanucRobotManager>();
                builder.Services.AddSingleton<SiemensPlcManager>();

                // 注册数据采集服务
                // FanucCollector / SiemensCollector 必须 Transient：每台设备独立采集循环
                builder.Services.AddSingleton<DeviceCollectorFactory>();
                builder.Services.AddTransient<FanucCollector>();
                builder.Services.AddTransient<SiemensCollector>();
                builder.Services.AddSingleton<DeviceCollectionOrchestrator>();

                // ==================== 新增：注册健康监控服务 ====================
                // 说明：
                // 1. AddSingleton 注册为单例，让 FanucCollector 等其他服务可以注入
                // 2. AddHostedService 让它作为后台服务运行（每30秒输出健康报告）
                // 3. 使用 provider.GetRequiredService 确保两次注册使用同一个实例
                builder.Services.AddSingleton<HealthMetricsService>();
                builder.Services.AddHostedService(provider =>
                    provider.GetRequiredService<HealthMetricsService>());
                // ================================================================

                // ==================== 新增：注册异常处理服务 ====================
                builder.Services.AddSingleton<ExceptionHandlingService>();
                // ================================================================

                // ==================== 新增：上下文日志 ====================
                builder.Services.AddSingleton<LogContextService>();

                // ==================== 新增：注册报警服务 ====================
                builder.Services.AddSingleton<AlarmService>();
                // ================================================================

                // ==================== 机器人写入（FANUC 完整类型 · 限流/审计） ====================
                builder.Services.Configure<RobotWriteOptions>(
                    builder.Configuration.GetSection(RobotWriteOptions.SectionName));
                builder.Services.AddSingleton<IRobotWriteService, RobotWriteService>();

                // 工艺表/分段库：期望侧为空/0/9999 等占位则跳过该条件；实际侧 null/空不整列放行
                var matchPlaceholders = builder.Configuration
                    .GetSection("MatchIgnore:Placeholders")
                    .Get<string[]>();
                FanucDataCollector.Services.Sheets.MatchPlaceholder.Configure(matchPlaceholders);
                // ================================================================

                // ==================== 可选模块开关（阶段 0） ====================
                builder.Services.Configure<ModulesOptions>(
                    builder.Configuration.GetSection(ModulesOptions.SectionName));
                builder.Services.Configure<UpstreamOptions>(
                    builder.Configuration.GetSection(UpstreamOptions.SectionName));
                builder.Services.Configure<FileStorageOptions>(
                    builder.Configuration.GetSection(FileStorageOptions.SectionName));
                builder.Services.AddSingleton<IFileStorageService, FileStorageService>();
                // ================================================================

                // ==================== 阶段1：工单管理 ====================
                builder.Services.AddScoped<IWorkOrderManagementService, WorkOrderManagementService>();
                builder.Services.AddScoped<IWorkExecutionService, WorkExecutionService>();
                builder.Services.AddScoped<IWorkOrderReceiveService, WorkOrderReceiveService>();
                builder.Services.AddScoped<IWorkOrderPlanService, WorkOrderPlanService>();
                builder.Services.AddScoped<IWorkOrderImportMappingService, WorkOrderImportMappingService>();
                builder.Services.AddScoped<IWorkOrderQueueCleanupService, WorkOrderQueueCleanupService>();
                builder.Services.AddScoped<IProductMatchService, ProductMatchService>();
                builder.Services.AddScoped<IWorkIntakeService, WorkIntakeService>();

                // 总后台登录（默认 EnforceAllApi=false，不影响线边/大屏/上游）
                builder.Services.Configure<AdminAuthOptions>(builder.Configuration.GetSection(AdminAuthOptions.SectionName));
                builder.Services.AddScoped<IAdminAuthService, AdminAuthService>();
                builder.Services.AddHttpClient("WorkIntakePull", client =>
                {
                    client.Timeout = TimeSpan.FromSeconds(60);
                });
                builder.Services.AddHostedService<WorkOrderPullHostedService>();
                builder.Services.AddSingleton<DeviceHeartbeatChannelService>();
                builder.Services.AddHostedService<DeviceHeartbeatHostedService>();

                // 规则联动：Dispatcher + 可插拔 Handlers（新模块只注册 Handler）
                builder.Services.AddSingleton<ITriggerActionHandler, UpdateEntityActionHandler>();
                builder.Services.AddSingleton<ITriggerActionHandler, NotifyUiActionHandler>();
                builder.Services.AddSingleton<ITriggerActionHandler, WriteSignalActionHandler>();
                builder.Services.AddSingleton<ITriggerActionHandler, WriteSignalRangeActionHandler>();
                builder.Services.AddSingleton<ITriggerActionHandler, WriteWorkOrderInfoActionHandler>();
                builder.Services.AddSingleton<ITriggerActionHandler, WriteContextToDeviceActionHandler>();
                builder.Services.AddSingleton<ITriggerActionHandler, ReadSignalsActionHandler>();
                builder.Services.AddSingleton<ITriggerActionHandler, ComposeMatchAttributesActionHandler>();
                builder.Services.AddSingleton<ITriggerActionHandler, LookupEnrichActionHandler>();
                builder.Services.AddSingleton<ITriggerActionHandler, StringSplitActionHandler>();
                builder.Services.AddSingleton<HttpNotifyActionQueue>();
                builder.Services.AddHostedService(sp => sp.GetRequiredService<HttpNotifyActionQueue>());
                builder.Services.AddSingleton<ITriggerActionHandler, HttpNotifyUpstreamActionHandler>();
                builder.Services.AddSingleton<ITriggerActionHandler, RaiseAlarmActionHandler>();
                builder.Services.AddSingleton<ITriggerActionHandler, DownloadProcessSheetActionHandler>();
                builder.Services.AddSingleton<ITriggerActionHandler, CollectSegmentGapsActionHandler>();
                builder.Services.AddSingleton<ITriggerActionHandler, DownloadSegmentProcessActionHandler>();
                builder.Services.AddSingleton<ITriggerActionHandler, PublishSubFrontendContextActionHandler>();
                builder.Services.AddSingleton<ITriggerActionHandler, StartWorkOrderActionHandler>();
                builder.Services.AddSingleton<ITriggerActionHandler, ReportWorkActionHandler>();
                builder.Services.AddSingleton<ITriggerActionHandler, ResolveWorkIntakeActionHandler>();
                builder.Services.AddSingleton<ITriggerRuleActionExecutor, TriggerActionDispatcher>();
                builder.Services.AddSingleton<IActionFlowExecutor, ActionFlowExecutor>();
                builder.Services.AddSingleton<FanucDataCollector.Services.Events.Attributes.IStagedFilterStore,
                    FanucDataCollector.Services.Events.Attributes.StagedFilterStore>();
                builder.Services.AddScoped<IActionFlowService, ActionFlowService>();
                // ================================================================

                // ==================== 阶段2：工艺配方与下发 ====================
                builder.Services.AddScoped<IRecipeManagementService, RecipeManagementService>();
                builder.Services.AddScoped<IRecipeDownloadService, RecipeDownloadService>();
                builder.Services.AddMemoryCache();
                builder.Services.AddSingleton<FanucDataCollector.Services.Caching.IProcessDataMatchCache,
                    FanucDataCollector.Services.Caching.ProcessDataMatchCache>();
                builder.Services.AddScoped<IProcessSheetService, ProcessSheetService>();
                builder.Services.AddScoped<ISegmentProcessService, SegmentProcessService>();
                builder.Services.AddScoped<ILookupTableService, LookupTableService>();
                builder.Services.AddScoped<FanucDataCollector.Services.Common.IMySqlAutoIncrementReseedService,
                    FanucDataCollector.Services.Common.MySqlAutoIncrementReseedService>();
                builder.Services.AddScoped<ISubFrontendService, SubFrontendService>();
                builder.Services.AddScoped<ISubFrontendWidgetStateService, SubFrontendWidgetStateService>();
                builder.Services.AddScoped<IBigScreenConfigService, BigScreenConfigService>();
                builder.Services.AddScoped<IProductionStatService, ProductionStatService>();
                builder.Services.AddScoped<IBigScreenProductionCycleService, BigScreenProductionCycleService>();
                builder.Services.AddScoped<IBigScreenInspectionService, BigScreenInspectionService>();
                builder.Services.AddScoped<IBigScreenActionLogService, BigScreenActionLogService>();
                builder.Services.AddScoped<IBigScreenWidgetStateService, BigScreenWidgetStateService>();
                builder.Services.AddScoped<IBigScreenWidgetValueDailyService, BigScreenWidgetValueDailyService>();
                builder.Services.AddScoped<IBigScreenMaintenanceService, BigScreenMaintenanceService>();
                builder.Services.AddScoped<IBigScreenRecordQueryService, BigScreenRecordQueryService>();
                builder.Services.AddHostedService<BigScreenRecordEngine>();
                builder.Services.AddHostedService<BigScreenProductionEngine>();
                // ================================================================

                // ==================== 新增：产品绑定服务 ====================
                builder.Services.AddScoped<IProductBindingService, ProductBindingService>();

                // ==================== 新增：产品管理服务 ====================
                builder.Services.AddScoped<IProductManagementService, ProductManagementService>();

                // ==================== 新增：注册产品追溯服务 ====================
                builder.Services.AddScoped<IProductTraceabilityService, ProductTraceabilityService>();


                // ==================== 在 Program.cs 中添加 ====================

                // 添加 Controller 支持
                builder.Services.AddControllers();

                // 添加 Swagger（可选，便于测试）
                builder.Services.AddEndpointsApiExplorer();
                builder.Services.AddSwaggerGen();

                // ==============================================================

                builder.Services.AddSingleton<IActiveSessionStore, ActiveSessionStore>();
                // 注册 Worker 服务
                builder.Services.AddHostedService<Worker>();

                var host = builder.Build();
                var lifetime = host.Services.GetRequiredService<IHostApplicationLifetime>();

                // ==================== 等待 MySQL 就绪（开机慢几秒不至于 fail-fast 整站退出）====================
                await WaitForDatabaseReadyAsync(
                        host.Services,
                        lifetime.ApplicationStopping,
                        TimeSpan.FromSeconds(60))
                    .ConfigureAwait(false);

                // ==================== 启动事件触发引擎（fail-fast）====================
                var triggerEngine = host.Services.GetRequiredService<EventTriggerEngine>();
                try
                {
                    // 必须 await 启动阶段（加载规则/恢复会话）；失败则整站不进入 Run
                    await triggerEngine.StartAsync(lifetime.ApplicationStopping).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    Log.Fatal(
                        ex,
                        "事件触发引擎启动失败（Status={Status}，LastError={LastError}），fail-fast 退出",
                        triggerEngine.Status,
                        triggerEngine.LastError);
                    Environment.ExitCode = 1;
                    throw;
                }

                //注册停止时的清理逻辑
                lifetime.ApplicationStopping.Register(() =>
                {
                    Log.Warning("应用程序正在停止，触发事件引擎清理...");
                    // 同步等待（Register 只接受 Action，不接受 Func<Task>）
                    triggerEngine.StopAsync().GetAwaiter().GetResult();
                });


                // ==================== 配置 HTTP 管道 ====================
                // 如果需要 Swagger UI
                if (builder.Environment.IsDevelopment())
                {
                    host.UseSwagger();
                    host.UseSwaggerUI();
                }

                host.UseRouting();
                host.UseMiddleware<FanucDataCollector.Middleware.UpstreamApiKeyMiddleware>();
                host.UseMiddleware<FanucDataCollector.Middleware.AdminAuthMiddleware>();

                // 本地媒体文件（点检示意图等）
                var fileStorageOpt = host.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<FileStorageOptions>>().Value;
                var mediaRoot = Path.IsPathRooted(fileStorageOpt.RootPath)
                    ? Path.GetFullPath(fileStorageOpt.RootPath)
                    : Path.GetFullPath(Path.Combine(host.Environment.ContentRootPath, fileStorageOpt.RootPath ?? "App_Data/media"));
                Directory.CreateDirectory(mediaRoot);
                var mediaReq = string.IsNullOrWhiteSpace(fileStorageOpt.RequestPath) ? "/media" : fileStorageOpt.RequestPath.Trim();
                if (!mediaReq.StartsWith('/')) mediaReq = "/" + mediaReq;
                host.UseStaticFiles(new StaticFileOptions
                {
                    FileProvider = new Microsoft.Extensions.FileProviders.PhysicalFileProvider(mediaRoot),
                    RequestPath = mediaReq.TrimEnd('/')
                });

                host.MapControllers();  // ✅ 映射 Controller 路由
                host.MapHub<DataCollectionHub>("/hubs/datacollection");  // ✅ 映射 SignalR Hub

                await host.RunAsync();
            }
            catch (Exception ex)
            {
                Log.Fatal(ex, "服务发生致命错误并终止");
                // 设置退出码供服务管理器/看门狗重启；勿在此处 Environment.Exit(1)，
                // 否则会跳过 finally 里的日志刷盘与优雅清理。
                Environment.ExitCode = 1;
            }
            finally
            {
                Log.CloseAndFlush(); // 确保日志全部写入
            }
        }

        /// <summary>
        /// 开机时 MySQL/依赖服务可能晚几秒就绪；在触发引擎 fail-fast 之前重试探测。
        /// </summary>
        private static async Task WaitForDatabaseReadyAsync(
            IServiceProvider services,
            CancellationToken cancellationToken,
            TimeSpan timeout)
        {
            var deadline = DateTime.UtcNow + timeout;
            Exception? last = null;
            var attempt = 0;

            Log.Information("等待 MySQL 就绪（最长 {Seconds}s）…", timeout.TotalSeconds);

            while (DateTime.UtcNow < deadline)
            {
                cancellationToken.ThrowIfCancellationRequested();
                attempt++;
                try
                {
                    using var scope = services.CreateScope();
                    var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
                    if (await db.Database.CanConnectAsync(cancellationToken).ConfigureAwait(false))
                    {
                        Log.Information("MySQL 已就绪（第 {Attempt} 次探测）", attempt);
                        return;
                    }

                    last = new InvalidOperationException("Database.CanConnectAsync 返回 false");
                    Log.Warning("MySQL 尚未可连接（第 {Attempt} 次），2s 后重试", attempt);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    last = ex;
                    Log.Warning(ex, "等待 MySQL 就绪失败（第 {Attempt} 次），2s 后重试", attempt);
                }

                var remain = deadline - DateTime.UtcNow;
                if (remain <= TimeSpan.Zero)
                    break;

                var delay = remain < TimeSpan.FromSeconds(2) ? remain : TimeSpan.FromSeconds(2);
                await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            }

            throw new TimeoutException(
                $"等待 MySQL 就绪超时（{timeout.TotalSeconds:0}s，共探测 {attempt} 次）。" +
                "请确认数据库已启动，或配置 Windows 服务依赖（sc config depend=）。",
                last);
        }
    }
}