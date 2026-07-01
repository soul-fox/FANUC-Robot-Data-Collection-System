using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using FRRJIf;

namespace FanucDataCollector.Services.Fanuc
{
    /// <summary>
    /// 单台发那科机器人通信类（基于官方 FRRJIf.Core）
    /// 支持真实连接 + 自动重连 + 长期稳定运行
    /// </summary>
    public class FanucCommunication : IDisposable
    {
        private readonly ILogger<FanucCommunication> _logger;
        private FRRJIf.Core? _core;
        private Thread? _staThread;
        private bool _isConnected = false;
        private readonly object _lock = new();

        private string _ip = string.Empty;

        public bool IsConnected => _isConnected;
        public string Ip => _ip;

        public FanucCommunication(ILogger<FanucCommunication> logger)
        {
            _logger = logger;
        }

        /// <summary>
        /// 连接机器人（真实连接代码，参考官方示例）
        /// </summary>
        public async Task<bool> ConnectAsync(string ip)
        {
            if (_isConnected) return true;

            _ip = ip;

            var tcs = new TaskCompletionSource<bool>();

            _staThread = new Thread(() =>
            {
                try
                {
                    _core = new FRRJIf.Core();

                    // ==================== 官方真实连接代码 ====================
                    bool connected = _core.Connect(ip);

                    if (connected)
                    {
                        _isConnected = true;
                        _logger.LogInformation("【真实连接成功】机器人已连接 → IP: {IP}", ip);
                        tcs.SetResult(true);
                    }
                    else
                    {
                        _logger.LogWarning("【真实连接失败】机器人连接失败 → IP: {IP}", ip);
                        tcs.SetResult(false);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "【真实连接异常】IP: {IP}", ip);
                    tcs.SetResult(false);
                }
            });

            _staThread.SetApartmentState(ApartmentState.STA);
            _staThread.IsBackground = true;
            _staThread.Start();

            return await tcs.Task;
        }

        /// <summary>
        /// 断开连接
        /// </summary>
        public void Disconnect()
        {
            lock (_lock)
            {
                if (!_isConnected || _core == null) return;

                try
                {
                    _core.Disconnect();
                    _core = null;
                    _isConnected = false;
                    _logger.LogInformation("【已断开】机器人连接已关闭 → IP: {IP}", _ip);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "断开机器人连接时发生异常");
                }
            }
        }

        /// <summary>
        /// 自动重连（推荐在采集循环中使用）
        /// </summary>
        public async Task<bool> ReconnectAsync()
        {
            Disconnect();
            await Task.Delay(3000);
            return await ConnectAsync(_ip);
        }

        public void Dispose()
        {
            Disconnect();
            _staThread?.Join(3000);
        }


        /// <summary>
        /// 在 STA 线程上执行操作（解决 FRRJIF 多线程限制）
        /// </summary>
        private async Task<T> RunOnStaThreadAsync<T>(Func<T> func)
        {
            var tcs = new TaskCompletionSource<T>();

            var thread = new Thread(() =>
            {
                try
                {
                    var result = func();
                    tcs.SetResult(result);
                }
                catch (Exception ex)
                {
                    tcs.SetException(ex);
                }
            });

            thread.SetApartmentState(ApartmentState.STA);
            thread.IsBackground = true;
            thread.Start();

            return await tcs.Task;
        }



        // ==================== 真实读取方法 ====================
        /// <summary>
        /// 读取 DI (Digital Input)
        /// </summary>
        public async Task<bool> ReadDIAsync(int index)
        {
            return await RunOnStaThreadAsync(() =>
            {
                if (!_isConnected || _core == null)
                {
                    _isConnected = false;
                    return false;
                }

                try
                {
                    System.Array buffer = new int[1];
                    bool result = _core.ReadSDI(index, ref buffer, 1);   // 注意：用 ReadDI
                    if (!result)
                    {
                        _isConnected = false;
                        return false;
                    }

                    return Convert.ToInt32(buffer.GetValue(0)) != 0;
                }
                catch (Exception ex)
                {
                    _isConnected = false;
                    _logger.LogError(ex, "读取 DI[{Index}] 失败", index);
                    return false;
                }
            });
        }

        /// <summary>
        /// 读取 DO (Digital Output)
        /// </summary>
        public async Task<bool> ReadDOAsync(int index)
        {
            return await RunOnStaThreadAsync(() =>
            {
                if (!_isConnected || _core == null)
                {
                    _isConnected = false;
                    return false;
                }

                try
                {
                    System.Array buffer = new int[1];
                    bool result = _core.ReadSDO(index, ref buffer, 1);   // 注意：用 ReadDO
                    if (!result)
                    {
                        _isConnected = false;
                        return false;
                    }

                    return Convert.ToInt32(buffer.GetValue(0)) != 0;
                }
                catch (Exception ex)
                {
                    _isConnected = false;
                    _logger.LogError(ex, "读取 DO[{Index}] 失败", index);
                    return false;
                }
            });
        }

        /// <summary>
        /// 读取 GI (Group Input)
        /// </summary>
        public async Task<int> ReadGIAsync(int index)
        {
            return await RunOnStaThreadAsync(() =>
            {
                if (!_isConnected || _core == null)
                {
                    _isConnected = false;
                    return 0;
                }

                try
                {
                    System.Array buffer = new int[1];
                    bool result = _core.ReadGI(index, ref buffer, 1);
                    if (!result)
                    {
                        _isConnected = false;
                        return 0;
                    }

                    return Convert.ToInt32(buffer.GetValue(0));
                }
                catch (Exception ex)
                {
                    _isConnected = false;
                    _logger.LogError(ex, "读取 GI[{Index}] 失败", index);
                    return 0;
                }
            });
        }

        /// <summary>
        /// 读取 GO (Group Output)
        /// </summary>
        public async Task<int> ReadGOAsync(int index)
        {
            return await RunOnStaThreadAsync(() =>
            {
                if (!_isConnected || _core == null)
                {
                    _isConnected = false;
                    return 0;
                }

                try
                {
                    System.Array buffer = new int[1];
                    bool result = _core.ReadGO(index, ref buffer, 1);
                    if (!result)
                    {
                        _isConnected = false;
                        return 0;
                    }

                    return Convert.ToInt32(buffer.GetValue(0));
                }
                catch (Exception ex)
                {
                    _isConnected = false;
                    _logger.LogError(ex, "读取 GO[{Index}] 失败", index);
                    return 0;
                }
            });
        }

        /// <summary>
        /// 读取 UI (User Input)
        /// </summary>
        public async Task<bool> ReadUIAsync(int index)
        {
            return await RunOnStaThreadAsync(() =>
            {
                if (!_isConnected || _core == null)
                {
                    _isConnected = false;
                    return false;
                }

                try
                {
                    System.Array buffer = new int[1];
                    bool result = _core.ReadUI(index, ref buffer, 1);
                    if (!result)
                    {
                        _isConnected = false;
                        return false;
                    }

                    return Convert.ToInt32(buffer.GetValue(0)) != 0;
                }
                catch (Exception ex)
                {
                    _isConnected = false;
                    _logger.LogError(ex, "读取 UI[{Index}] 失败", index);
                    return false;
                }
            });
        }

        /// <summary>
        /// 读取 UO (User Output)
        /// </summary>
        public async Task<bool> ReadUOAsync(int index)
        {
            return await RunOnStaThreadAsync(() =>
            {
                if (!_isConnected || _core == null)
                {
                    _isConnected = false;
                    return false;
                }

                try
                {
                    System.Array buffer = new int[1];
                    bool result = _core.ReadUO(index, ref buffer, 1);
                    if (!result)
                    {
                        _isConnected = false;
                        return false;
                    }

                    return Convert.ToInt32(buffer.GetValue(0)) != 0;
                }
                catch (Exception ex)
                {
                    _isConnected = false;
                    _logger.LogError(ex, "读取 UO[{Index}] 失败", index);
                    return false;
                }
            });
        }
    }
}
