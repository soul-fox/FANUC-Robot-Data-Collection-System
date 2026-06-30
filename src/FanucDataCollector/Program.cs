using FanucDataCollector.Data;
using FanucDataCollector.Options;
using FanucDataCollector.Services;
using FanucDataCollector.Services.Fanuc;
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

                // ==================== 数据库配置 ====================
                var connectionString = builder.Configuration.GetConnectionString("DefaultConnection");

                builder.Services.AddDbContext<DeviceCollectionDbContext>(options =>
                    options.UseMySql(connectionString,
                        ServerVersion.AutoDetect(connectionString)));

                // ==================== 注册服务 ====================
                builder.Services.AddScoped<IDeviceConfigurationService, DeviceConfigurationService>();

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