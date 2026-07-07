using FanucDataCollector.Data;
using FanucDataCollector.Options;
using FanucDataCollector.Services;
using FanucDataCollector.Services.Events;
using FanucDataCollector.Services.Fanuc;
using FanucDataCollector.Services.TimeSeries;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Serilog;

namespace FanucDataCollector
{
    public class Program
    {
        public static void Main(string[] args)
        {

            var builder = Host.CreateApplicationBuilder(args);


            // ==================== Serilog 配置 ====================
            // 从 appsettings.json 读取 Serilog 配置
            Log.Logger = new LoggerConfiguration()
                .ReadFrom.Configuration(builder.Configuration)
                .Enrich.FromLogContext()
                .CreateLogger();

            try
            {
                Log.Information("=== FanucDataCollector 服务启动 ===");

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
                }

                // 注册时序数据写入服务（单例，InfluxDB Client 建议长期持有）
                builder.Services.AddSingleton<ITimeSeriesWriter, InfluxDbWriter>();

                // ==================== 数据库配置 ====================
                var connectionString = builder.Configuration.GetConnectionString("DefaultConnection");

                builder.Services.AddDbContext<DeviceCollectionDbContext>(options =>
                    options.UseMySql(connectionString,
                        ServerVersion.AutoDetect(connectionString)));

                // ==================== 注册服务 ====================
                builder.Services.AddScoped<IDeviceConfigurationService, DeviceConfigurationService>();

                // 注册发那科机器人管理器（单例模式，确保长期持有连接）
                builder.Services.AddSingleton<FanucRobotManager>();

                // 注册数据采集服务（单例模式）
                builder.Services.AddSingleton<DeviceCollectorFactory>();
                builder.Services.AddSingleton<FanucCollector>();

                // 注册 Worker 服务
                builder.Services.AddHostedService<Worker>();

                var host = builder.Build();

                // ==================== 启动事件触发引擎 ====================
                var triggerEngine = host.Services.GetRequiredService<EventTriggerEngine>();
                var lifetime = host.Services.GetRequiredService<IHostApplicationLifetime>();
                _ = triggerEngine.StartAsync(lifetime.ApplicationStopping);
                host.Run();
            }
            catch (Exception ex)
            {
                Log.Fatal(ex, "服务发生致命错误并终止");
            }
            finally
            {
                Log.CloseAndFlush(); // 确保日志全部写入
            }
        }
    }
}