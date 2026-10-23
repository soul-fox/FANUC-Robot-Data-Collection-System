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
            // 重连时必须先停旧 Worker，否则多 STA 消费者抢同一队列导致读写异常
            StopWorkerThread();

            if (_workQueue.IsAddingCompleted)
                _workQueue = new BlockingCollection<Action>();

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

        private void StopWorkerThread()
        {
            if (_workerCts == null && _workerThread == null)
                return;

            try
            {
                _workerCts?.Cancel();
                _workerThread?.Join(2000);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "停止 STA Worker 时异常 → IP: {IP}", _ip);
            }
            finally
            {
                _workerCts?.Dispose();
                _workerCts = null;
                _workerThread = null;
            }
        }

        /// <summary>
        /// 标记通信已断开（不释放 Core；由后续 ReconnectAsync → Disconnect 清理）。
        /// 采集主路径读失败时必须调用，否则 IsConnected 一直为 true，永不进入重连。
        /// </summary>
        public void MarkDisconnected(string reason)
        {
            lock (_lock)
            {
                if (!_isConnected)
                    return;

                _isConnected = false;
                _logger.LogWarning("【标记断线】{Reason} → IP: {IP}", reason, _ip);
            }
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
        /// 在 STA 线程上执行操作（解决 FRRJIF 多线程限制）。
        /// 读写共用同一队列，保证 COM/STA 安全；写入应尽量短（勿 Refresh）。
        /// </summary>
        private async Task<T> RunOnStaThreadAsync<T>(Func<T> func, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);

            try
            {
                _workQueue.Add(() =>
                {
                    try
                    {
                        if (ct.IsCancellationRequested)
                        {
                            tcs.TrySetCanceled(ct);
                            return;
                        }

                        var result = func();
                        tcs.TrySetResult(result);
                    }
                    catch (Exception ex)
                    {
                        tcs.TrySetException(ex);
                    }
                }, ct);
            }
            catch (InvalidOperationException)
            {
                throw new ObjectDisposedException(nameof(FanucCommunication), "通信对象已释放，无法提交 STA 任务");
            }

            await using var reg = ct.Register(() => tcs.TrySetCanceled(ct));
            return await tcs.Task.ConfigureAwait(false);
        }

        /// <summary>
        /// 带超时的 STA 执行（写入推荐使用，避免长时间占用导致采集卡顿感知）。
        /// </summary>
        private async Task<T> RunOnStaThreadAsync<T>(Func<T> func, TimeSpan timeout, CancellationToken ct = default)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
            linked.CancelAfter(timeout);
            try
            {
                return await RunOnStaThreadAsync(func, linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new TimeoutException($"STA 操作超时（{timeout.TotalSeconds:0.#}s），设备可能繁忙");
            }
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
                    // 真机以太网下 Refresh 很贵；单点读取只刷一次（采集环请用 ReadSnapshotAsync）
                    if (!_dataTable.Refresh())
                        return 0.0;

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
        /// 采集快照：一次 STA 调度内，对 DataTable 最多 Refresh 一次，再批量取 R/PR 与 IO。
        /// 真机场景可把「每信号多次 Refresh」降为「每周期 1 次」。
        /// </summary>
        public Task<IReadOnlyDictionary<(string Type, int Address), object?>> ReadSnapshotAsync(
            IReadOnlyList<(string AddressType, int Address)> signals,
            CancellationToken ct = default)
        {
            if (signals == null || signals.Count == 0)
            {
                return Task.FromResult<IReadOnlyDictionary<(string Type, int Address), object?>>(
                    new Dictionary<(string, int), object?>());
            }

            return RunOnStaThreadAsync(() =>
            {
                var result = new Dictionary<(string Type, int Address), object?>(signals.Count);

                if (!_isConnected || _core == null)
                {
                    foreach (var (t, a) in signals)
                        result[(NormalizeAddrType(t), a)] = null;
                    return (IReadOnlyDictionary<(string Type, int Address), object?>)result;
                }

                try
                {
                    var needTable = signals.Any(s => IsDataTableType(s.AddressType));
                    if (needTable && _dataTable != null)
                    {
                        if (!_dataTable.Refresh())
                        {
                            _logger.LogWarning("DataTable.Refresh 失败 → IP: {IP}", _ip);
                            MarkDisconnected("DataTable.Refresh failed");
                            foreach (var (t, a) in signals)
                                result[(NormalizeAddrType(t), a)] = null;
                            return (IReadOnlyDictionary<(string Type, int Address), object?>)result;
                        }
                    }

                    var ioFailCount = 0;
                    var ioAttemptCount = 0;

                    foreach (var (rawType, address) in signals)
                    {
                        var type = NormalizeAddrType(rawType);
                        try
                        {
                            object? value = type switch
                            {
                                "DI" => SnapshotReadDigital(address, readDo: false, readUo: false, readUi: false),
                                "DO" => SnapshotReadDigital(address, readDo: true, readUo: false, readUi: false),
                                "UO" => SnapshotReadDigital(address, readDo: false, readUo: true, readUi: false),
                                "UI" => SnapshotReadDigital(address, readDo: false, readUo: false, readUi: true),
                                "GI" => SnapshotReadGroup(address, isGo: false),
                                "GO" => SnapshotReadGroup(address, isGo: true),
                                "R" => SnapshotGetR(address),
                                "PR_JOINT" => SnapshotGetPrJoint(address),
                                "PR_WORLD" => SnapshotGetPrWorld(address),
                                _ => null
                            };
                            result[(type, address)] = value;

                            if (type is "DI" or "DO" or "UI" or "UO" or "GI" or "GO")
                            {
                                ioAttemptCount++;
                                if (value is null) ioFailCount++;
                            }
                        }
                        catch (Exception ex)
                        {
                            _logger.LogError(ex, "快照读取失败 {Type}[{Addr}]", type, address);
                            result[(type, address)] = null;
                            if (type is "DI" or "DO" or "UI" or "UO" or "GI" or "GO")
                            {
                                ioAttemptCount++;
                                ioFailCount++;
                            }
                        }
                    }

                    // 纯 IO 场景无 DataTable.Refresh：若本周期 IO 全部失败，视为链路断开
                    if (!needTable && ioAttemptCount > 0 && ioFailCount == ioAttemptCount)
                        MarkDisconnected("All IO reads failed in snapshot");
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "ReadSnapshotAsync 异常 → IP: {IP}", _ip);
                    MarkDisconnected($"ReadSnapshotAsync exception: {ex.Message}");
                    foreach (var (t, a) in signals)
                        result.TryAdd((NormalizeAddrType(t), a), null);
                }

                return (IReadOnlyDictionary<(string Type, int Address), object?>)result;
            }, ct);
        }

        private static string NormalizeAddrType(string? raw) =>
            (raw ?? string.Empty).Trim().ToUpperInvariant();

        private static bool IsDataTableType(string? raw)
        {
            var t = NormalizeAddrType(raw);
            return t is "R" or "PR_JOINT" or "PR_WORLD";
        }

        private double? SnapshotGetR(int index)
        {
            if (_dataNumReg == null) return null;
            object buff = new float();
            if (!_dataNumReg.GetValue(index, ref buff)) return null;
            return Math.Round(Convert.ToSingle(buff), 3, MidpointRounding.AwayFromZero);
        }

        private double[]? SnapshotGetPrJoint(int index)
        {
            if (_dataPosReg_Joint == null) return null;
            Array joints = new float[9];
            short ut = 0, validJ = 0;
            if (!_dataPosReg_Joint.GetValueJoint(index, ref joints, ref ut, ref validJ))
                return null;
            var result = new double[6];
            for (int i = 0; i < 6; i++)
            {
                result[i] = Math.Round(Convert.ToDouble(joints.GetValue(i)), 3, MidpointRounding.AwayFromZero);
            }
            return result;
        }

        private double[]? SnapshotGetPrWorld(int index)
        {
            if (_dataPosReg_World == null) return null;
            Array world = new float[9];
            Array config = new short[7];
            short ut = 0, uf = 0, validC = 0;
            if (!_dataPosReg_World.GetValueXyzwpr(index, ref world, ref config, ref uf, ref ut, ref validC))
                return null;
            var result = new double[6];
            for (int i = 0; i < 6; i++)
            {
                result[i] = Math.Round(Convert.ToDouble(world.GetValue(i)), 3, MidpointRounding.AwayFromZero);
            }
            return result;
        }

        private bool? SnapshotReadDigital(int index, bool readDo, bool readUo, bool readUi)
        {
            System.Array buffer = new int[1];
            bool ok = readUi ? _core!.ReadUI(index, ref buffer, 1)
                : readUo ? _core!.ReadUO(index, ref buffer, 1)
                : readDo ? _core!.ReadSDO(index, ref buffer, 1)
                : _core!.ReadSDI(index, ref buffer, 1);
            if (!ok) return null;
            return Convert.ToInt32(buffer.GetValue(0)) != 0;
        }

        private int? SnapshotReadGroup(int index, bool isGo)
        {
            System.Array buffer = new int[1];
            bool ok = isGo
                ? _core!.ReadGO(index, ref buffer, 1)
                : _core!.ReadGI(index, ref buffer, 1);
            if (!ok) return null;
            return Convert.ToInt32(buffer.GetValue(0));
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

        // ==================== 写入方法（FRRJIF · STA 队列 · 不因单次失败断开） ====================

        /// <summary>
        /// 批量写入：一次 STA 调度执行多条，减少队列往返，降低对采集周期的干扰。
        /// </summary>
        public Task<IReadOnlyList<FanucWriteResult>> WriteBatchAsync(
            IReadOnlyList<FanucWriteCommand> commands,
            TimeSpan? timeout = null,
            CancellationToken ct = default)
        {
            if (commands == null || commands.Count == 0)
                return Task.FromResult<IReadOnlyList<FanucWriteResult>>(Array.Empty<FanucWriteResult>());

            var wait = timeout ?? TimeSpan.FromSeconds(5);
            return RunOnStaThreadAsync(() =>
            {
                var results = new List<FanucWriteResult>(commands.Count);
                foreach (var cmd in commands)
                    results.Add(ExecuteWriteCommand(cmd));
                return (IReadOnlyList<FanucWriteResult>)results;
            }, wait, ct);
        }

        public async Task<FanucWriteResult> WriteRAsync(int index, double value, TimeSpan? timeout = null, CancellationToken ct = default)
        {
            var results = await WriteBatchAsync(new[] { FanucWriteCommand.R(index, value) }, timeout, ct)
                .ConfigureAwait(false);
            return results[0];
        }

        private FanucWriteResult ExecuteWriteCommand(FanucWriteCommand cmd)
        {
            if (!_isConnected || _core == null)
            {
                return FanucWriteResult.Fail(cmd, "设备未连接");
            }

            try
            {
                var type = (cmd.AddressType ?? string.Empty).Trim().ToUpperInvariant();
                bool ok = type switch
                {
                    "R" => WriteRCore(cmd.Address, cmd.NumericValue ?? 0),
                    "DI" => WriteDigitalCore(cmd.Address, cmd.BoolValue ?? ((cmd.NumericValue ?? 0) != 0), ioKind: DigitalIoKind.Di),
                    "DO" => WriteDigitalCore(cmd.Address, cmd.BoolValue ?? ((cmd.NumericValue ?? 0) != 0), ioKind: DigitalIoKind.Do),
                    // UI：Demo 标注无写入；UO：WriteUO
                    "UO" => WriteDigitalCore(cmd.Address, cmd.BoolValue ?? ((cmd.NumericValue ?? 0) != 0), ioKind: DigitalIoKind.Uo),
                    "GI" => WriteGroupCore(cmd.Address, (int)Math.Round(cmd.NumericValue ?? 0), isGo: false),
                    "GO" => WriteGroupCore(cmd.Address, (int)Math.Round(cmd.NumericValue ?? 0), isGo: true),
                    "PR_JOINT" => WritePrJointCore(cmd.Address, cmd.AxisValues, cmd.UserFrame, cmd.UserTool),
                    "PR_WORLD" => WritePrWorldCore(cmd.Address, cmd.AxisValues, cmd.Config, cmd.UserFrame, cmd.UserTool),
                    "UI" => throw new NotSupportedException("UI 不支持写入（FRRJIF 无 WriteUI）"),
                    _ => false
                };

                if (!ok && type is not ("R" or "DI" or "DO" or "UO" or "GI" or "GO" or "PR_JOINT" or "PR_WORLD"))
                    return FanucWriteResult.Fail(cmd, $"不支持的地址类型: {cmd.AddressType}");

                return ok
                    ? FanucWriteResult.Ok(cmd)
                    : FanucWriteResult.Fail(cmd, "FRRJIF 返回失败（请检查地址范围、寄存器类型与机器人侧权限）");
            }
            catch (Exception ex)
            {
                // 单次写入失败不翻转连接标志，避免拖垮采集重连
                _logger.LogError(ex, "写入失败 DeviceIp={Ip} Type={Type} Addr={Addr}",
                    _ip, cmd.AddressType, cmd.Address);
                return FanucWriteResult.Fail(cmd, ex.Message);
            }
        }

        private bool WriteRCore(int index, double value)
        {
            if (_dataNumReg == null) return false;
            float[] buff = { (float)value };
            return _dataNumReg.SetValuesReal(index, buff, 1);
        }

        private enum DigitalIoKind { Di, Do, Uo }

        private bool WriteDigitalCore(int index, bool on, DigitalIoKind ioKind)
        {
            Array buf = new short[1];
            buf.SetValue((short)(on ? 1 : 0), 0);
            return ioKind switch
            {
                DigitalIoKind.Do => _core!.WriteSDO(index, buf, 1),
                DigitalIoKind.Di => _core!.WriteSDI(index, buf, 1),
                DigitalIoKind.Uo => _core!.WriteUO(index, buf, 1),
                _ => false
            };
        }

        private bool WriteGroupCore(int index, int value, bool isGo)
        {
            Array buf = new int[1];
            buf.SetValue(value, 0);
            return isGo
                ? _core!.WriteGO(index, buf, 1)
                : _core!.WriteGI(index, buf, 1);
        }

        private bool WritePrJointCore(int index, double[]? axes, short? uf, short? ut)
        {
            if (_dataPosReg_Joint == null) return false;
            if (axes == null || axes.Length < 6)
                throw new ArgumentException("PR_JOINT 需要至少 6 个轴值 (J1~J6)");

            Array joints = new float[9]
            {
                (float)axes[0], (float)axes[1], (float)axes[2],
                (float)axes[3], (float)axes[4], (float)axes[5],
                axes.Length > 6 ? (float)axes[6] : 0f,
                axes.Length > 7 ? (float)axes[7] : 0f,
                axes.Length > 8 ? (float)axes[8] : 0f
            };
            short userFrame = uf ?? 1;
            short userTool = ut ?? 1;
            return _dataPosReg_Joint.SetValueJoint(index, ref joints, userFrame, userTool);
        }

        private bool WritePrWorldCore(int index, double[]? axes, short[]? config, short? uf, short? ut)
        {
            if (_dataPosReg_World == null) return false;
            if (axes == null || axes.Length < 6)
                throw new ArgumentException("PR_WORLD 需要至少 6 个值 (X,Y,Z,W,P,R)");

            Array world = new float[9]
            {
                (float)axes[0], (float)axes[1], (float)axes[2],
                (float)axes[3], (float)axes[4], (float)axes[5],
                axes.Length > 6 ? (float)axes[6] : 0f,
                axes.Length > 7 ? (float)axes[7] : 0f,
                axes.Length > 8 ? (float)axes[8] : 0f
            };

            Array cfg = new short[7];
            if (config != null)
            {
                for (int i = 0; i < Math.Min(config.Length, 7); i++)
                    cfg.SetValue(config[i], i);
            }

            // 官方示例：SetValueXyzwpr(index, ref xyzwpr, ref config, uf, ut)，-1 表示保持
            short userFrame = uf ?? -1;
            short userTool = ut ?? -1;
            return _dataPosReg_World.SetValueXyzwpr(index, ref world, ref cfg, userFrame, userTool);
        }
    }

    /// <summary>
    /// 单条写入命令（通信层）
    /// </summary>
    public sealed class FanucWriteCommand
    {
        public string AddressType { get; init; } = string.Empty;
        public int Address { get; init; }
        public double? NumericValue { get; init; }
        public bool? BoolValue { get; init; }
        public double[]? AxisValues { get; init; }
        public short[]? Config { get; init; }
        public short? UserFrame { get; init; }
        public short? UserTool { get; init; }
        public string? ClientTag { get; init; }

        public static FanucWriteCommand R(int address, double value, string? tag = null) => new()
        {
            AddressType = "R",
            Address = address,
            NumericValue = value,
            ClientTag = tag
        };

        public static FanucWriteCommand Digital(string type, int address, bool on, string? tag = null) => new()
        {
            AddressType = type,
            Address = address,
            BoolValue = on,
            NumericValue = on ? 1 : 0,
            ClientTag = tag
        };

        public static FanucWriteCommand Group(string type, int address, int value, string? tag = null) => new()
        {
            AddressType = type,
            Address = address,
            NumericValue = value,
            ClientTag = tag
        };

        public static FanucWriteCommand PrJoint(int address, double[] axes, short? uf = null, short? ut = null, string? tag = null) => new()
        {
            AddressType = "PR_JOINT",
            Address = address,
            AxisValues = axes,
            UserFrame = uf,
            UserTool = ut,
            ClientTag = tag
        };

        public static FanucWriteCommand PrWorld(int address, double[] axes, short[]? config = null, short? uf = null, short? ut = null, string? tag = null) => new()
        {
            AddressType = "PR_WORLD",
            Address = address,
            AxisValues = axes,
            Config = config,
            UserFrame = uf,
            UserTool = ut,
            ClientTag = tag
        };
    }

    public sealed class FanucWriteResult
    {
        public string AddressType { get; init; } = string.Empty;
        public int Address { get; init; }
        public bool Success { get; init; }
        public string? Message { get; init; }
        public string? ClientTag { get; init; }

        public static FanucWriteResult Ok(FanucWriteCommand cmd) => new()
        {
            AddressType = cmd.AddressType,
            Address = cmd.Address,
            Success = true,
            ClientTag = cmd.ClientTag,
            Message = "OK"
        };

        public static FanucWriteResult Fail(FanucWriteCommand cmd, string message) => new()
        {
            AddressType = cmd.AddressType,
            Address = cmd.Address,
            Success = false,
            ClientTag = cmd.ClientTag,
            Message = message
        };
    }
}
