using FanucDataCollector.Options;
using FanucDataCollector.Services;
using FanucDataCollector.Services.Fanuc;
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

                // 注册 Collector 配置（支持热更新）
                builder.Services.Configure<DeviceCollectionOptions>(builder.Configuration.GetSection("DeviceCollection"));

                // 注册数据采集服务（单例模式）
                builder.Services.AddSingleton<DeviceCollectorFactory>();
                builder.Services.AddSingleton<FanucCollector>();

                // 注册 Worker 服务
                builder.Services.AddHostedService<Worker>();

                var host = builder.Build();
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