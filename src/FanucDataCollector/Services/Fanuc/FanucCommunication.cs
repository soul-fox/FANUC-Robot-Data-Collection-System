using FanucDataCollector.Options.Fanuc;
using FRRJIf;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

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


        private Thread? _workerThread;
        private BlockingCollection<Action> _workQueue = new BlockingCollection<Action>();
        private CancellationTokenSource? _workerCts;


        // ==================== DataTable 相关（用于 R 和 PR） ====================
        private FRRJIf.DataTable? _dataTable;

        // 缓存已注册的寄存器对象（参考你提供的示例代码）
        private FRRJIf.DataNumReg? _dataNumReg;           // 用于读取 R
        private FRRJIf.DataPosReg? _dataPosReg_Joint;     // 用于读取 PR Joint
        private FRRJIf.DataPosReg? _dataPosReg_World;     // 用于读取 PR World
        private readonly Dictionary<int, FRRJIf.DataNumReg> _numRegs = new();
        private readonly Dictionary<int, FRRJIf.DataPosReg> _posRegs = new();

        private readonly IConfiguration _configuration;

        public FanucCommunication(ILogger<FanucCommunication> logger, IConfiguration configuration)
        {
            _logger = logger;
            _configuration = configuration;
        }

        /// <summary>
        /// 连接机器人（真实连接代码，参考官方示例）
        /// </summary>
        public async Task<bool> ConnectAsync(string ip)
        {
            lock (_lock)
            {
                if (_isConnected) return true;

                // 清理上次失败连接残留的 Core，防止 FRRJIf 连接槽被占用
                if (_core != null)
                {
                    ReleaseCoreResources();
                }
            }

            _ip = ip;

            var tcs = new TaskCompletionSource<bool>();

            _staThread = new Thread(() =>
            {
                try
                {
                    _core = new FRRJIf.Core();

                    // 先获取 DataTable（必须在注册前做）
                    _dataTable = _core.get_DataTable();

                    // ==================== 按照示例代码注册范围 ====================
                    int rStart = _configuration.GetValue<int>("FanucRegistration:R_Start", 1);
                    int rCount = _configuration.GetValue<int>("FanucRegistration:R_Count", 200);

                    int prJointStart = _configuration.GetValue<int>("FanucRegistration:PR_Joint_Start", 1);
                    int prJointCount = _configuration.GetValue<int>("FanucRegistration:PR_Joint_Count", 100);

                    int prWorldStart = _configuration.GetValue<int>("FanucRegistration:PR_World_Start", 1);
                    int prWorldCount = _configuration.GetValue<int>("FanucRegistration:PR_World_Count", 100);

                    _dataNumReg = _dataTable.AddNumReg(
                        FRRJIf.FRIF_DATA_TYPE.NUMREG_REAL,
                        rStart, rCount);

                    _dataPosReg_Joint = _dataTable.AddPosReg(
                        FRRJIf.FRIF_DATA_TYPE.POSREG,
                        prJointStart, 1, prJointCount);

                    _dataPosReg_World = _dataTable.AddPosReg(
                        FRRJIf.FRIF_DATA_TYPE.POSREG,
                        prWorldStart, 1, prWorldCount);

                    // ==================== 官方真实连接代码 ====================
                    bool connected = _core.Connect(ip);

                    if (connected)
                    {
                        _isConnected = true;
                        _logger.LogInformation("【真实连接成功】机器人已连接 → IP: {IP}", ip);

                        

                        StartWorkerThread();

                        tcs.SetResult(true);
                    }
                    else
                    {
                        _logger.LogWarning("【真实连接失败】机器人连接失败 → IP: {IP}", ip);
                        lock (_lock)
                        {
                            ReleaseCoreResources();
                        }
                        tcs.SetResult(false);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "【真实连接异常】IP: {IP}", ip);
                    lock (_lock)
                    {
                        ReleaseCoreResources();
                    }
                    tcs.SetResult(false);
                }
            });

            _staThread.SetApartmentState(ApartmentState.STA);
            _staThread.IsBackground = true;
            _staThread.Start();


            return await tcs.Task;
        }

        private void StartWorkerThread()
        {
            _workerCts = new CancellationTokenSource();

            _workerThread = new Thread(() =>
            {
                try
                {
                    foreach (var work in _workQueue.GetConsumingEnumerable(_workerCts.Token))
                    {
                        try { work(); } catch (Exception ex) { _logger.LogError(ex, "STA工作项执行异常"); }
                    }
                }
                catch (OperationCanceledException) { }
            });

            _workerThread.SetApartmentState(ApartmentState.STA);
            _workerThread.IsBackground = true;
            _workerThread.Start();
        }

        /// <summary>
        /// 断开连接（含连接失败后的残留资源清理）
        /// </summary>
        public void Disconnect()
        {
            lock (_lock)
            {
                if (_core == null && !_isConnected)
                    return;

                try
                {
                    if (_isConnected && _core != null)
                    {
                        _core.Disconnect();
                        _logger.LogInformation("【已断开】机器人连接已关闭 → IP: {IP}", _ip);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "断开机器人连接时发生异常");
                }
                finally
                {
                    ReleaseCoreResources();
                }
            }
        }

        /// <summary>
        /// 释放 FRRJIf Core 及相关缓存，避免失败重连时占用连接槽
        /// </summary>
        private void ReleaseCoreResources()
        {
            _core = null;
            _dataTable = null;
            _dataNumReg = null;
            _dataPosReg_Joint = null;
            _dataPosReg_World = null;
            _numRegs.Clear();
            _posRegs.Clear();
            _isConnected = false;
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
            try
            {
                _logger.LogInformation("FanucCommunication 正在释放资源 → {IP}", _ip);

                // 停止 Worker 线程
                if (_workerCts != null)
                {
                    _workerCts.Cancel();
                    _workQueue.CompleteAdding();
                    _workerThread?.Join(3000);
                    _workerCts.Dispose();
                }

                // 断开连接
                Disconnect();

                // 等待 STA 线程结束
                _staThread?.Join(3000);

                // 清理资源
                _workQueue?.Dispose();

                _logger.LogInformation("FanucCommunication 资源已释放 → {IP}", _ip);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "释放资源时发生异常");
            }
        }


        /// <summary>
        /// 在 STA 线程上执行操作（解决 FRRJIF 多线程限制）
        /// </summary>
        private async Task<T> RunOnStaThreadAsync<T>(Func<T> func)
        {
            var tcs = new TaskCompletionSource<T>();

            _workQueue.Add(() =>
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


        /// <summary>
        /// 读取 R (Numeric Register) - 支持从 MySQL 配置的地址读取
        /// </summary>
        public async Task<double> ReadRAsync(int index)
        {
            return await RunOnStaThreadAsync(() =>
            {
                if (!_isConnected || _dataTable == null || _dataNumReg == null)
                {
                    return 0.0;
                }

                try
                {
                    _dataTable.Refresh();           // 先刷新
                    _dataTable.Refresh();           // 再刷新一次（加强）

                    object buff = new float();
                    bool ret = _dataNumReg.GetValue(index, ref buff);

                    if (ret)
                    {
                        return Math.Round(Convert.ToSingle(buff), 3,MidpointRounding.AwayFromZero);  // 保留四位小数
                    }
                    return 0.0;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "读取 R[{Index}] 失败", index);
                    return 0.0;
                }
            });
        }

        /// <summary>
        /// 读取 PR Joint 坐标
        /// </summary>
        public async Task<double[]> ReadPR_JointAsync(int index)
        {
            return await RunOnStaThreadAsync(() =>
            {
                if (!_isConnected || _dataTable == null || _dataPosReg_Joint == null)
                {
                    return new double[6];
                }

                try
                {
                    _dataTable.Refresh();

                    Array joints = new float[9];
                    short ut = 0, validJ = 0;

                    bool ret = _dataPosReg_Joint.GetValueJoint(index, ref joints, ref ut, ref validJ);

                    if (ret)
                    {
                        double[] result = new double[6];
                        for (int i = 0; i < 6; i++)
                        {
                            result[i] = Convert.ToDouble(joints.GetValue(i));
                            result[i] = Math.Round(result[i], 3, MidpointRounding.AwayFromZero);  // 保留三位小数
                        }
                        return result;
                    }
                    return new double[6];
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "读取 PR_Joint[{Index}] 失败", index);
                    return new double[6];
                }
            });
        }

        /// <summary>
        /// 读取 PR World 坐标
        /// </summary>
        public async Task<double[]> ReadPR_WorldAsync(int index)
        {
            return await RunOnStaThreadAsync(() =>
            {
                if (!_isConnected || _dataTable == null || _dataPosReg_World == null)
                {
                    return new double[6];
                }

                try
                {
                    _dataTable.Refresh();

                    Array world = new float[9];
                    Array config = new short[7];
                    short ut = 0, uf = 0, validC = 0;

                    bool ret = _dataPosReg_World.GetValueXyzwpr(index, ref world, ref config, ref uf, ref ut, ref validC);

                    if (ret)
                    {
                        double[] result = new double[6];
                        for (int i = 0; i < 6; i++)
                        {
                            result[i] = Convert.ToDouble(world.GetValue(i));
                            result[i] = Math.Round(result[i], 3, MidpointRounding.AwayFromZero);  // 保留三位小数
                        }
                        return result;
                    }
                    return new double[6];
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "读取 PR_World[{Index}] 失败", index);
                    return new double[6];
                }
            });
        }


        /// <summary>
        /// 根据 MySQL 配置的信号动态注册 R 和 PR
        /// 注意：目前 R 和 PR 已在 ConnectAsync 中通过范围注册完成，此方法仅做占位
        /// </summary>
        public async Task<bool> RegisterSignalsAsync(List<FanucSignalConfig> signals)
        {
            // PR 已经在 ConnectAsync 中通过范围注册完成（使用 _dataPosReg_Joint 和 _dataPosReg_World）
            // R 也已通过范围注册完成（使用 _dataNumReg）
            // 此方法目前无需再执行单独注册逻辑，保留是为了后续扩展（如支持动态增减信号）

            _logger.LogInformation("寄存器范围注册已在连接时完成，无需重复注册");
            return true;
        }
    }
}
