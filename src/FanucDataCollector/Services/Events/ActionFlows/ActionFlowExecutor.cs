using System.Globalization;
using System.Text.Json;
using FanucDataCollector.Controllers.Models;
using FanucDataCollector.Data;
using FanucDataCollector.Data.Entities;
using FanucDataCollector.Hubs;
using FanucDataCollector.Services.Events.Actions;
using FanucDataCollector.Services.Write;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FanucDataCollector.Services.Events.ActionFlows
{
    public interface IActionFlowExecutor
    {
        Task<ActionFlowExecuteResult> ExecuteByIdAsync(
            long flowId,
            TriggerActionContext context,
            CancellationToken ct = default,
            int depth = 0);

        Task<ActionFlowExecuteResult> ExecuteGraphAsync(
            ActionFlow flow,
            ActionFlowGraph graph,
            TriggerActionContext context,
            CancellationToken ct = default,
            int depth = 0);

        /// <summary>将线性 actions[] 转为可保存的默认图（迁移旧规则用）</summary>
        ActionFlowGraph BuildLinearGraph(IEnumerable<TriggerRuleAction> actions);
    }

    public class ActionFlowExecutor : IActionFlowExecutor
    {
        private const int MaxCallDepth = 8;
        private const int MaxSteps = 200;

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true
        };

        private readonly IServiceScopeFactory _scopeFactory;
        private readonly IReadOnlyDictionary<string, ITriggerActionHandler> _handlers;
        private readonly ILogger<ActionFlowExecutor> _logger;

        public ActionFlowExecutor(
            IServiceScopeFactory scopeFactory,
            IEnumerable<ITriggerActionHandler> handlers,
            ILogger<ActionFlowExecutor> logger)
        {
            _scopeFactory = scopeFactory;
            _handlers = handlers
                .GroupBy(h => h.Type, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Last(), StringComparer.OrdinalIgnoreCase);
            _logger = logger;
        }

        public async Task<ActionFlowExecuteResult> ExecuteByIdAsync(
            long flowId,
            TriggerActionContext context,
            CancellationToken ct = default,
            int depth = 0)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            var flow = await db.ActionFlows.AsNoTracking().FirstOrDefaultAsync(f => f.Id == flowId, ct);
            if (flow == null)
                return Fail(flowId, "", $"动作流 {flowId} 不存在");
            if (!flow.Enable)
                return Fail(flowId, flow.Name, $"动作流「{flow.Name}」已禁用");

            var graph = ParseGraph(flow.GraphJson);
            if (graph == null || graph.Nodes.Count == 0)
                return Fail(flowId, flow.Name, $"动作流「{flow.Name}」画布为空");

            return await ExecuteGraphAsync(flow, graph, context, ct, depth);
        }

        public async Task<ActionFlowExecuteResult> ExecuteGraphAsync(
            ActionFlow flow,
            ActionFlowGraph graph,
            TriggerActionContext context,
            CancellationToken ct = default,
            int depth = 0)
        {
            var result = new ActionFlowExecuteResult
            {
                FlowId = flow.Id,
                FlowName = flow.Name,
                Success = true,
                Message = "完成"
            };

            if (depth > MaxCallDepth)
            {
                result.Success = false;
                result.Message = $"CallFlow 嵌套超过 {MaxCallDepth} 层";
                return result;
            }

            var byId = graph.Nodes
                .Where(n => !string.IsNullOrWhiteSpace(n.Id))
                .GroupBy(n => n.Id, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var outs = graph.Edges
                .Where(e => !string.IsNullOrWhiteSpace(e.Source) && !string.IsNullOrWhiteSpace(e.Target))
                .GroupBy(e => e.Source, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

            var start = graph.Nodes.FirstOrDefault(n =>
                string.Equals(n.ResolvedKind(), "Start", StringComparison.OrdinalIgnoreCase));
            if (start == null)
            {
                result.Success = false;
                result.Message = "画布缺少 Start 节点";
                return result;
            }

            var currentId = start.Id;
            var steps = 0;
            var aborted = false;

            while (!string.IsNullOrEmpty(currentId) && steps++ < MaxSteps)
            {
                if (!byId.TryGetValue(currentId, out var node))
                {
                    result.Success = false;
                    result.Message = $"节点 {currentId} 不存在";
                    break;
                }

                result.Path.Add($"{node.ResolvedKind()}:{node.Id}");
                var kind = node.ResolvedKind();

                if (string.Equals(kind, "End", StringComparison.OrdinalIgnoreCase))
                    break;

                if (string.Equals(kind, "Start", StringComparison.OrdinalIgnoreCase))
                {
                    currentId = await AdvanceAfterAsync(
                        flow, node.Id, byId, outs, context, result, depth, ct);
                    if (!result.Success) break;
                    continue;
                }

                if (string.Equals(kind, "Execute", StringComparison.OrdinalIgnoreCase))
                {
                    var action = node.Data?.Action;
                    if (action == null || string.IsNullOrWhiteSpace(action.Type))
                    {
                        _logger.LogWarning("【动作流】Execute 节点无动作 FlowId={FlowId} Node={Node}", flow.Id, node.Id);
                        currentId = await AdvanceAfterAsync(
                            flow, node.Id, byId, outs, context, result, depth, ct);
                        if (!result.Success) break;
                        continue;
                    }

                    try
                    {
                        await RunExecuteNodeAsync(context, action, ct);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "【动作流】Execute 失败 FlowId={FlowId} Node={Node} Type={Type}",
                            flow.Id, node.Id, action.Type);
                        if (string.Equals(action.FailureStrategy, "Interlock", StringComparison.OrdinalIgnoreCase))
                        {
                            result.Success = false;
                            result.Message = $"互锁中断: {action.Type} @ {node.Id}";
                            aborted = true;
                            break;
                        }
                    }

                    if (aborted) break;
                    currentId = await AdvanceAfterAsync(
                        flow, node.Id, byId, outs, context, result, depth, ct);
                    if (!result.Success) break;
                    continue;
                }

                if (string.Equals(kind, "BranchByRange", StringComparison.OrdinalIgnoreCase))
                {
                    // 分支是互斥择一，不做扇出
                    var handle = await ResolveRangeHandleAsync(node, context, ct);
                    result.Path.Add($"branch→{handle}");
                    await ApplyBranchExitEffectsAsync(node, handle, context, ct);
                    currentId = NextByHandle(outs, node.Id, handle, node.Data?.DefaultHandleId);
                    continue;
                }

                if (string.Equals(kind, "CallFlow", StringComparison.OrdinalIgnoreCase))
                {
                    var targetId = node.Data?.TargetFlowId;
                    if (!targetId.HasValue || targetId.Value <= 0)
                    {
                        _logger.LogWarning("【动作流】CallFlow 未配置目标 FlowId={FlowId} Node={Node}", flow.Id, node.Id);
                        currentId = await AdvanceAfterAsync(
                            flow, node.Id, byId, outs, context, result, depth, ct);
                        if (!result.Success) break;
                        continue;
                    }

                    ApplyInputMapping(context, node.Data?.InputMapping);
                    var child = await ExecuteByIdAsync(targetId.Value, context, ct, depth + 1);
                    result.Path.AddRange(child.Path.Select(p => $"call({targetId})/{p}"));
                    if (!child.Success)
                    {
                        result.Success = false;
                        result.Message = child.Message;
                        break;
                    }
                    currentId = await AdvanceAfterAsync(
                        flow, node.Id, byId, outs, context, result, depth, ct);
                    if (!result.Success) break;
                    continue;
                }

                _logger.LogWarning("【动作流】未知节点类型 {Kind} Node={Node}", kind, node.Id);
                currentId = await AdvanceAfterAsync(
                    flow, node.Id, byId, outs, context, result, depth, ct);
                if (!result.Success) break;
            }

            if (steps >= MaxSteps)
            {
                result.Success = false;
                result.Message = $"步骤超过上限 {MaxSteps}（可能存在环）";
            }

            result.WorkOrderId = context.WorkOrderId;
            result.ProductId = context.ProductId;
            result.MatchAttributes = context.MatchAttributes.Count > 0
                ? new Dictionary<string, string>(context.MatchAttributes, StringComparer.Ordinal)
                : null;
            result.Vars = context.Vars.Count > 0
                ? new Dictionary<string, string>(context.Vars, StringComparer.OrdinalIgnoreCase)
                : null;
            return result;
        }

        public ActionFlowGraph BuildLinearGraph(IEnumerable<TriggerRuleAction> actions)
        {
            var list = actions?.Where(a => a != null && !string.IsNullOrWhiteSpace(a.Type)).ToList()
                       ?? new List<TriggerRuleAction>();
            var graph = new ActionFlowGraph();
            graph.Nodes.Add(new ActionFlowNode
            {
                Id = "start",
                Kind = "Start",
                Type = "Start",
                Label = "开始",
                Position = new ActionFlowPosition { X = 80, Y = 160 }
            });

            string prev = "start";
            var y = 160.0;
            var x = 280.0;
            var i = 0;
            foreach (var action in list)
            {
                var id = $"exec_{i++}";
                graph.Nodes.Add(new ActionFlowNode
                {
                    Id = id,
                    Kind = "Execute",
                    Type = "Execute",
                    Label = action.Type,
                    Position = new ActionFlowPosition { X = x, Y = y },
                    Data = new ActionFlowNodeData { Action = action }
                });
                graph.Edges.Add(new ActionFlowEdge
                {
                    Id = $"e_{prev}_{id}",
                    Source = prev,
                    Target = id,
                    SourceHandle = "out"
                });
                prev = id;
                x += 220;
            }

            graph.Nodes.Add(new ActionFlowNode
            {
                Id = "end",
                Kind = "End",
                Type = "End",
                Label = "结束",
                Position = new ActionFlowPosition { X = x, Y = y }
            });
            graph.Edges.Add(new ActionFlowEdge
            {
                Id = $"e_{prev}_end",
                Source = prev,
                Target = "end",
                SourceHandle = "out"
            });
            return graph;
        }

        private async Task RunExecuteNodeAsync(TriggerActionContext context, TriggerRuleAction action, CancellationToken ct)
        {
            var type = (action.Type ?? string.Empty).Trim();
            if (!_handlers.TryGetValue(type, out var handler))
            {
                _logger.LogWarning("【动作流】未注册动作类型 {Type}", type);
                return;
            }

            var wo = ActionTemplateResolver.ResolveWorkOrderId(context, action);
            if (wo.HasValue && wo.Value > 0)
                context.WorkOrderId = wo;

            await handler.ExecuteAsync(context, action, ct);
        }

        private async Task ApplyBranchExitEffectsAsync(
            ActionFlowNode node,
            string handleId,
            TriggerActionContext context,
            CancellationToken ct)
        {
            var data = node.Data;
            List<ActionFlowSignalWrite>? writes = null;
            List<ActionFlowContextSet>? sets = null;

            var ranges = data?.Ranges ?? new List<ActionFlowRangeBranch>();
            var hit = ranges.FirstOrDefault(r =>
                string.Equals(r.HandleId, handleId, StringComparison.OrdinalIgnoreCase));
            if (hit != null)
            {
                writes = hit.SignalWrites;
                sets = hit.ContextSets;
            }
            else
            {
                var def = data?.DefaultHandleId ?? "else";
                if (string.Equals(handleId, def, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(handleId, "else", StringComparison.OrdinalIgnoreCase))
                {
                    writes = data?.ElseSignalWrites;
                    sets = data?.ElseContextSets;
                }
            }

            if ((writes == null || writes.Count == 0) && (sets == null || sets.Count == 0))
                return;

            var pushed = new Dictionary<string, string>(StringComparer.Ordinal);
            if (sets != null)
            {
                foreach (var s in sets)
                {
                    var key = (s.Key ?? string.Empty).Trim();
                    if (string.IsNullOrEmpty(key)) continue;
                    var val = ActionTemplateResolver.Resolve(s.Value, context) ?? string.Empty;
                    context.MatchAttributes[key] = val;
                    context.Vars[key] = val;
                    pushed[key] = val;
                }
            }

            if (writes != null && writes.Count > 0)
                await ExecuteSignalWritesAsync(writes, context, ct);

            if (pushed.Count > 0)
                await PushSubFrontendContextAsync(pushed, sets, context, ct);
        }

        private async Task ExecuteSignalWritesAsync(
            List<ActionFlowSignalWrite> writes,
            TriggerActionContext context,
            CancellationToken ct)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            var writeSvc = scope.ServiceProvider.GetRequiredService<IRobotWriteService>();

            // 按设备分组批量写
            var byDevice = new Dictionary<string, List<RobotWriteItemRequest>>(StringComparer.OrdinalIgnoreCase);
            foreach (var w in writes)
            {
                if (w.SignalConfigId is not > 0) continue;
                var deviceName = ActionTemplateResolver.Resolve(w.DeviceName, context)?.Trim();
                if (string.IsNullOrEmpty(deviceName))
                    deviceName = context.DeviceName;
                if (string.IsNullOrWhiteSpace(deviceName))
                {
                    _logger.LogWarning("【动作流】分支写信号缺少设备 SignalId={Id}", w.SignalConfigId);
                    continue;
                }

                string raw;
                if (w.BoolValue.HasValue)
                    raw = w.BoolValue.Value ? "1" : "0";
                else
                    raw = ActionTemplateResolver.Resolve(w.Value, context) ?? string.Empty;

                var item = await BuildWriteItemFromSignalAsync(db, w.SignalConfigId.Value, raw, deviceName, w.BoolValue, ct);
                if (item == null)
                {
                    _logger.LogWarning(
                        "【动作流】分支写信号失败 SignalId={Id} Value={Val}",
                        w.SignalConfigId, raw);
                    continue;
                }

                if (!byDevice.TryGetValue(deviceName, out var list))
                {
                    list = new List<RobotWriteItemRequest>();
                    byDevice[deviceName] = list;
                }
                list.Add(item);
            }

            foreach (var (deviceName, commands) in byDevice)
            {
                if (commands.Count == 0) continue;
                var result = await writeSvc.WriteBatchAsync(deviceName, new RobotWriteBatchRequest
                {
                    Commands = commands,
                    Operator = "action_flow_branch",
                    Reason = $"BranchExit Rule#{context.Rule.Id}"
                }, ct);
                _logger.LogInformation(
                    "【动作流】分支写信号 Device={Device} Ok={Ok} Fail={Fail}",
                    deviceName, result.Succeeded, result.Failed);
            }
        }

        private static async Task<RobotWriteItemRequest?> BuildWriteItemFromSignalAsync(
            DeviceCollectionDbContext db,
            long signalConfigId,
            string raw,
            string preferredDeviceName,
            bool? boolValue,
            CancellationToken ct)
        {
            var preferred = await db.DeviceConfigs.AsNoTracking()
                .FirstOrDefaultAsync(d => d.DeviceName == preferredDeviceName, ct);
            var type = (preferred?.DeviceType ?? "").Trim().ToUpperInvariant();
            var isSiemens = type.Contains("SIEMENS") || type == "S7";

            RobotWriteItemRequest? draft = null;

            if (preferred == null || !isSiemens)
            {
                var q = db.SignalFanucConfigs.AsNoTracking().Where(s => s.Id == signalConfigId);
                if (preferred != null) q = q.Where(s => s.DeviceConfigId == preferred.Id);
                var fanuc = await q.FirstOrDefaultAsync(ct);
                if (fanuc != null)
                {
                    draft = new RobotWriteItemRequest
                    {
                        AddressType = fanuc.AddressType,
                        Address = fanuc.Address,
                        DataType = fanuc.DataType,
                        ClientTag = fanuc.SignalName
                    };
                }
            }

            if (draft == null)
            {
                var sq = db.SignalSiemensConfigs.AsNoTracking().Where(s => s.Id == signalConfigId);
                if (preferred != null) sq = sq.Where(s => s.DeviceConfigId == preferred.Id);
                var siemens = await sq.FirstOrDefaultAsync(ct);
                if (siemens != null)
                {
                    draft = new RobotWriteItemRequest
                    {
                        AddressType = siemens.AddressType,
                        Address = siemens.StartByte,
                        DbNumber = siemens.DbNumber,
                        StartByte = siemens.StartByte,
                        Bit = siemens.Bit,
                        DataType = siemens.DataType,
                        AddressRaw = siemens.AddressRaw,
                        ClientTag = siemens.SignalName
                    };
                }
            }

            if (draft == null) return null;

            if (boolValue.HasValue)
            {
                draft.BoolValue = boolValue;
                return draft;
            }

            var value = (raw ?? string.Empty).Trim();
            var dt = (draft.DataType ?? string.Empty).Trim();
            var addr = (draft.AddressType ?? string.Empty).Trim().ToUpperInvariant();
            var isBool = string.Equals(dt, "Bool", StringComparison.OrdinalIgnoreCase)
                         || addr is "DI" or "DO" or "UO";
            if (isBool)
            {
                if (bool.TryParse(value, out var b)) draft.BoolValue = b;
                else if (value is "1" or "0") draft.BoolValue = value == "1";
                else return null;
                return draft;
            }

            if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var num)
                && !double.TryParse(value, NumberStyles.Float, CultureInfo.CurrentCulture, out num))
                return null;
            draft.Value = num;
            if (string.IsNullOrWhiteSpace(draft.DataType) && addr is "DB" or "I" or "Q" or "M")
                draft.DataType = "Real";
            return draft;
        }

        private async Task PushSubFrontendContextAsync(
            Dictionary<string, string> values,
            List<ActionFlowContextSet>? sets,
            TriggerActionContext context,
            CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var hub = scope.ServiceProvider
                    .GetRequiredService<IHubContext<DataCollectionHub, IDataCollectionClient>>();

                var items = values.Select(kv =>
                {
                    var target = sets?.FirstOrDefault(s =>
                        string.Equals(s.Key?.Trim(), kv.Key, StringComparison.Ordinal))?.Target;
                    return new
                    {
                        key = kv.Key,
                        value = kv.Value,
                        target = string.IsNullOrWhiteSpace(target) ? "both" : target
                    };
                }).ToList();

                var evt = new RuleEventDto
                {
                    Topic = "subFrontend.context",
                    RuleId = context.Rule.Id,
                    DeviceName = context.DeviceName,
                    SignalName = context.SignalName,
                    Payload = new
                    {
                        values = items,
                        workOrderId = context.WorkOrderId,
                        productId = context.ProductId,
                        source = "action_flow_branch"
                    },
                    Timestamp = DateTime.UtcNow
                };
                await hub.Clients.All.ReceiveRuleEvent(evt);
                _logger.LogInformation(
                    "【动作流】分支已推送子前端上下文 Count={Count} RuleId={RuleId}",
                    items.Count, context.Rule.Id);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "【动作流】推送子前端上下文失败");
            }
        }

        private async Task<string> ResolveRangeHandleAsync(
            ActionFlowNode node, TriggerActionContext context, CancellationToken ct)
        {
            var data = node.Data;
            var ranges = data?.Ranges ?? new List<ActionFlowRangeBranch>();

            foreach (var r in ranges)
            {
                if (string.IsNullOrWhiteSpace(r.HandleId)) continue;
                if (await BranchExitMatchesAsync(data, r, context, ct))
                    return r.HandleId.Trim();
            }

            return string.IsNullOrWhiteSpace(data?.DefaultHandleId) ? "else" : data!.DefaultHandleId!;
        }

        private async Task<bool> BranchExitMatchesAsync(
            ActionFlowNodeData? nodeData,
            ActionFlowRangeBranch exit,
            TriggerActionContext context,
            CancellationToken ct)
        {
            var conditions = exit.Conditions;
            if (conditions != null && conditions.Count > 0)
            {
                var logicOr = string.Equals(exit.Logic, "Or", StringComparison.OrdinalIgnoreCase);
                if (logicOr)
                {
                    foreach (var c in conditions)
                    {
                        if (await EvalOneConditionAsync(nodeData, c, context, ct))
                            return true;
                    }
                    return false;
                }

                foreach (var c in conditions)
                {
                    if (!await EvalOneConditionAsync(nodeData, c, context, ct))
                        return false;
                }
                return true;
            }

            // 兼容旧配置：出口无 Conditions 时，用节点级取值 + 出口 Equals/Range
            var raw = await ResolveBranchValueAsync(
                nodeData?.ValueSource, nodeData?.ValueKey, nodeData?.DeviceName, nodeData?.SignalConfigId,
                context, ct);
            return EvalConditionRaw(raw, exit.MatchMode, exit.EqualsValue, exit.EqualsIgnoreCase,
                exit.Min, exit.Max, exit.MinInclusive, exit.MaxInclusive);
        }

        private async Task<bool> EvalOneConditionAsync(
            ActionFlowNodeData? nodeData,
            ActionFlowBranchCondition c,
            TriggerActionContext context,
            CancellationToken ct)
        {
            var source = string.IsNullOrWhiteSpace(c.ValueSource) ? nodeData?.ValueSource : c.ValueSource;
            var key = string.IsNullOrWhiteSpace(c.ValueKey) ? nodeData?.ValueKey : c.ValueKey;
            var device = string.IsNullOrWhiteSpace(c.DeviceName) ? nodeData?.DeviceName : c.DeviceName;
            var signalId = c.SignalConfigId is > 0 ? c.SignalConfigId : nodeData?.SignalConfigId;

            var raw = await ResolveBranchValueAsync(source, key, device, signalId, context, ct);
            var hit = EvalConditionRaw(raw, c.MatchMode, c.EqualsValue, c.EqualsIgnoreCase,
                c.Min, c.Max, c.MinInclusive, c.MaxInclusive);
            return c.Negate ? !hit : hit;
        }

        private static bool EvalConditionRaw(
            string? raw,
            string? matchMode,
            string? equalsValue,
            bool equalsIgnoreCase,
            double? min,
            double? max,
            bool minInclusive,
            bool maxInclusive)
        {
            var rawTrim = (raw ?? string.Empty).Trim();
            var mode = (matchMode ?? "Range").Trim();

            if (string.Equals(mode, "NotEquals", StringComparison.OrdinalIgnoreCase)
                || string.Equals(mode, "!=", StringComparison.OrdinalIgnoreCase))
            {
                return !ValuesEqual(rawTrim, equalsValue, equalsIgnoreCase, min, max);
            }

            if (string.Equals(mode, "Equals", StringComparison.OrdinalIgnoreCase)
                || string.Equals(mode, "equal", StringComparison.OrdinalIgnoreCase)
                || string.Equals(mode, "Value", StringComparison.OrdinalIgnoreCase))
            {
                return ValuesEqual(rawTrim, equalsValue, equalsIgnoreCase, min, max);
            }

            if (!TryParseDouble(raw, out var x)) return false;
            return InRange(x, min, max, minInclusive, maxInclusive);
        }

        private static bool ValuesEqual(
            string raw, string? equalsValue, bool ignoreCase, double? min, double? max)
        {
            var expect = (equalsValue ?? string.Empty).Trim();
            if (expect.Length == 0 && min.HasValue && max.HasValue
                && Math.Abs(min.Value - max.Value) < 1e-9)
                expect = min.Value.ToString(CultureInfo.InvariantCulture);
            if (expect.Length == 0 && min.HasValue && !max.HasValue)
                expect = min.Value.ToString(CultureInfo.InvariantCulture);

            if (ignoreCase)
                return string.Equals(raw, expect, StringComparison.OrdinalIgnoreCase);
            return string.Equals(raw, expect, StringComparison.Ordinal);
        }

        private async Task<string?> ResolveBranchValueAsync(
            string? valueSource,
            string? valueKey,
            string? deviceNameCfg,
            long? signalConfigId,
            TriggerActionContext context,
            CancellationToken ct)
        {
            var source = (valueSource ?? "MatchAttribute").Trim();
            var key = (valueKey ?? string.Empty).Trim();

            if (string.Equals(source, "SignalValue", StringComparison.OrdinalIgnoreCase)
                || string.Equals(source, "TriggerSignal", StringComparison.OrdinalIgnoreCase))
                return context.SignalValue;

            if (string.Equals(source, "DeviceSignal", StringComparison.OrdinalIgnoreCase)
                || string.Equals(source, "Signal", StringComparison.OrdinalIgnoreCase))
            {
                if (signalConfigId is not > 0)
                {
                    _logger.LogWarning("【动作流】Branch 条件 DeviceSignal 未配置 signalConfigId");
                    return null;
                }

                var deviceName = (deviceNameCfg ?? string.Empty).Trim();
                if (string.IsNullOrEmpty(deviceName))
                    deviceName = context.DeviceName;
                if (string.IsNullOrWhiteSpace(deviceName))
                {
                    _logger.LogWarning("【动作流】Branch 条件 DeviceSignal 无法解析设备名");
                    return null;
                }

                try
                {
                    using var scope = _scopeFactory.CreateScope();
                    return await DeviceSignalTextReader.ReadAsync(
                        scope.ServiceProvider, deviceName, signalConfigId.Value, ct);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex,
                        "【动作流】Branch 读信号失败 Device={Device} SignalId={SignalId}",
                        deviceName, signalConfigId);
                    return null;
                }
            }

            if (string.Equals(source, "Var", StringComparison.OrdinalIgnoreCase))
            {
                if (!string.IsNullOrEmpty(key) && context.Vars.TryGetValue(key, out var v))
                    return v;
                return null;
            }

            if (!string.IsNullOrEmpty(key) && context.MatchAttributes.TryGetValue(key, out var m))
                return m;
            if (!string.IsNullOrEmpty(key) && context.Vars.TryGetValue(key, out var fallback))
                return fallback;
            return null;
        }

        private static bool InRange(
            double x, double? min, double? max, bool minInclusive, bool maxInclusive)
        {
            if (min.HasValue)
            {
                if (minInclusive)
                {
                    if (x < min.Value) return false;
                }
                else if (x <= min.Value) return false;
            }

            if (max.HasValue)
            {
                if (maxInclusive)
                {
                    if (x > max.Value) return false;
                }
                else if (x >= max.Value) return false;
            }

            return true;
        }

        private static bool TryParseDouble(string? raw, out double value)
        {
            value = 0;
            if (string.IsNullOrWhiteSpace(raw)) return false;
            var s = raw.Trim();
            if (bool.TryParse(s, out var b))
            {
                value = b ? 1 : 0;
                return true;
            }
            return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
                   || double.TryParse(s, NumberStyles.Float, CultureInfo.CurrentCulture, out value);
        }

        /// <summary>
        /// 离开节点后的推进：单出边照旧；多条默认出边则扇出执行各分支（共享上下文，顺序跑完），
        /// 若各分支汇合到同一节点则汇合后只执行一次。
        /// </summary>
        private async Task<string?> AdvanceAfterAsync(
            ActionFlow flow,
            string fromNodeId,
            Dictionary<string, ActionFlowNode> byId,
            Dictionary<string, List<ActionFlowEdge>> outs,
            TriggerActionContext context,
            ActionFlowExecuteResult result,
            int depth,
            CancellationToken ct)
        {
            var targets = AllDefaultTargets(outs, fromNodeId);
            if (targets.Count == 0) return null;
            if (targets.Count == 1) return targets[0];

            result.Path.Add($"fork×{targets.Count}");
            _logger.LogInformation(
                "【动作流】扇出 FlowId={FlowId} From={From} Branches={N} → [{Targets}]",
                flow.Id, fromNodeId, targets.Count, string.Join(",", targets));

            var paths = targets
                .Select(t => TraceDefaultPath(t, byId, outs))
                .ToList();
            var joinId = FindFirstCommonNode(paths);

            foreach (var branchStart in targets)
            {
                var ok = await RunBranchUntilAsync(
                    flow, branchStart, joinId, byId, outs, context, result, depth, ct);
                if (!ok) return null;
            }

            if (!string.IsNullOrEmpty(joinId))
                result.Path.Add($"join:{joinId}");
            return joinId;
        }

        /// <summary>从 branchStart 执行到 join（不含）或 End（含）。共享同一 context。</summary>
        private async Task<bool> RunBranchUntilAsync(
            ActionFlow flow,
            string branchStartId,
            string? joinId,
            Dictionary<string, ActionFlowNode> byId,
            Dictionary<string, List<ActionFlowEdge>> outs,
            TriggerActionContext context,
            ActionFlowExecuteResult result,
            int depth,
            CancellationToken ct)
        {
            var currentId = branchStartId;
            var guard = 0;
            while (!string.IsNullOrEmpty(currentId) && guard++ < MaxSteps)
            {
                if (!string.IsNullOrEmpty(joinId)
                    && string.Equals(currentId, joinId, StringComparison.OrdinalIgnoreCase))
                    return true; // 交给主循环在汇合点继续

                if (!byId.TryGetValue(currentId, out var node))
                {
                    result.Success = false;
                    result.Message = $"扇出分支节点 {currentId} 不存在";
                    return false;
                }

                result.Path.Add($"∥{node.ResolvedKind()}:{node.Id}");
                var kind = node.ResolvedKind();

                if (string.Equals(kind, "End", StringComparison.OrdinalIgnoreCase))
                    return true;

                if (string.Equals(kind, "Start", StringComparison.OrdinalIgnoreCase))
                {
                    currentId = NextDefault(outs, node.Id);
                    continue;
                }

                if (string.Equals(kind, "Execute", StringComparison.OrdinalIgnoreCase))
                {
                    var action = node.Data?.Action;
                    if (action != null && !string.IsNullOrWhiteSpace(action.Type))
                    {
                        try
                        {
                            await RunExecuteNodeAsync(context, action, ct);
                        }
                        catch (Exception ex)
                        {
                            _logger.LogError(ex,
                                "【动作流】扇出分支 Execute 失败 FlowId={FlowId} Node={Node} Type={Type}",
                                flow.Id, node.Id, action.Type);
                            if (string.Equals(action.FailureStrategy, "Interlock", StringComparison.OrdinalIgnoreCase))
                            {
                                result.Success = false;
                                result.Message = $"互锁中断: {action.Type} @ {node.Id}";
                                return false;
                            }
                        }
                    }
                    currentId = await AdvanceAfterAsync(
                        flow, node.Id, byId, outs, context, result, depth, ct);
                    if (!result.Success) return false;
                    continue;
                }

                if (string.Equals(kind, "BranchByRange", StringComparison.OrdinalIgnoreCase))
                {
                    var handle = await ResolveRangeHandleAsync(node, context, ct);
                    result.Path.Add($"∥branch→{handle}");
                    await ApplyBranchExitEffectsAsync(node, handle, context, ct);
                    currentId = NextByHandle(outs, node.Id, handle, node.Data?.DefaultHandleId);
                    continue;
                }

                if (string.Equals(kind, "CallFlow", StringComparison.OrdinalIgnoreCase))
                {
                    var targetId = node.Data?.TargetFlowId;
                    if (targetId is > 0)
                    {
                        ApplyInputMapping(context, node.Data?.InputMapping);
                        var child = await ExecuteByIdAsync(targetId.Value, context, ct, depth + 1);
                        result.Path.AddRange(child.Path.Select(p => $"∥call({targetId})/{p}"));
                        if (!child.Success)
                        {
                            result.Success = false;
                            result.Message = child.Message;
                            return false;
                        }
                    }
                    currentId = await AdvanceAfterAsync(
                        flow, node.Id, byId, outs, context, result, depth, ct);
                    if (!result.Success) return false;
                    continue;
                }

                currentId = await AdvanceAfterAsync(
                    flow, node.Id, byId, outs, context, result, depth, ct);
                if (!result.Success) return false;
            }

            if (guard >= MaxSteps)
            {
                result.Success = false;
                result.Message = $"扇出分支步骤超过上限 {MaxSteps}";
                return false;
            }
            return true;
        }

        private static bool IsDefaultOutHandle(string? handle)
        {
            return string.IsNullOrWhiteSpace(handle)
                   || string.Equals(handle, "out", StringComparison.OrdinalIgnoreCase)
                   || string.Equals(handle, "default", StringComparison.OrdinalIgnoreCase)
                   || string.Equals(handle, "source", StringComparison.OrdinalIgnoreCase);
        }

        private static List<string> AllDefaultTargets(
            Dictionary<string, List<ActionFlowEdge>> outs, string nodeId)
        {
            if (!outs.TryGetValue(nodeId, out var list) || list.Count == 0)
                return new List<string>();

            var defaults = list.Where(e => IsDefaultOutHandle(e.SourceHandle)).ToList();
            var use = defaults.Count > 0 ? defaults : list;
            return use
                .Select(e => e.Target)
                .Where(t => !string.IsNullOrWhiteSpace(t))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList()!;
        }

        private static List<string> TraceDefaultPath(
            string startId,
            Dictionary<string, ActionFlowNode> byId,
            Dictionary<string, List<ActionFlowEdge>> outs)
        {
            var path = new List<string>();
            var current = startId;
            var guard = 0;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            while (!string.IsNullOrEmpty(current) && guard++ < MaxSteps)
            {
                if (!seen.Add(current)) break;
                path.Add(current);
                if (!byId.TryGetValue(current, out var node)) break;
                if (string.Equals(node.ResolvedKind(), "End", StringComparison.OrdinalIgnoreCase))
                    break;

                if (string.Equals(node.ResolvedKind(), "BranchByRange", StringComparison.OrdinalIgnoreCase))
                {
                    // 预扫描路径时分支取默认/第一条出边，仅用于找汇合点
                    current = NextDefault(outs, current);
                    continue;
                }

                current = NextDefault(outs, current);
            }
            return path;
        }

        /// <summary>各分支路径中第一个共同节点（汇合点）；若共同节点仅为 End 则返回 null（各支路自行结束）。</summary>
        private static string? FindFirstCommonNode(List<List<string>> paths)
        {
            if (paths.Count < 2) return null;
            var sets = paths
                .Select(p => new HashSet<string>(p, StringComparer.OrdinalIgnoreCase))
                .ToList();
            foreach (var candidate in paths[0])
            {
                if (sets.All(s => s.Contains(candidate)))
                {
                    // 若唯一共同点是各支自己的起点则不算汇合
                    if (paths.All(p => p.Count > 0
                                       && string.Equals(p[0], candidate, StringComparison.OrdinalIgnoreCase)))
                        continue;
                    return candidate;
                }
            }
            return null;
        }

        private static string? NextDefault(Dictionary<string, List<ActionFlowEdge>> outs, string nodeId)
        {
            var all = AllDefaultTargets(outs, nodeId);
            return all.Count > 0 ? all[0] : null;
        }

        private static string? NextByHandle(
            Dictionary<string, List<ActionFlowEdge>> outs,
            string nodeId,
            string handleId,
            string? defaultHandle)
        {
            if (!outs.TryGetValue(nodeId, out var list) || list.Count == 0) return null;

            var hit = list.FirstOrDefault(e =>
                string.Equals(e.SourceHandle, handleId, StringComparison.OrdinalIgnoreCase));
            if (hit != null) return hit.Target;

            if (!string.IsNullOrWhiteSpace(defaultHandle))
            {
                hit = list.FirstOrDefault(e =>
                    string.Equals(e.SourceHandle, defaultHandle, StringComparison.OrdinalIgnoreCase));
                if (hit != null) return hit.Target;
            }

            hit = list.FirstOrDefault(e =>
                string.Equals(e.SourceHandle, "else", StringComparison.OrdinalIgnoreCase)
                || string.Equals(e.SourceHandle, "default", StringComparison.OrdinalIgnoreCase)
                || string.IsNullOrWhiteSpace(e.SourceHandle));
            return hit?.Target;
        }

        private static void ApplyInputMapping(TriggerActionContext context, Dictionary<string, string>? mapping)
        {
            if (mapping == null || mapping.Count == 0) return;
            foreach (var (toKey, fromExpr) in mapping)
            {
                if (string.IsNullOrWhiteSpace(toKey)) continue;
                var from = (fromExpr ?? string.Empty).Trim();
                string? val = null;
                if (from.StartsWith("attr:", StringComparison.OrdinalIgnoreCase))
                {
                    var k = from[5..].Trim();
                    context.MatchAttributes.TryGetValue(k, out val);
                }
                else if (from.StartsWith("var:", StringComparison.OrdinalIgnoreCase))
                {
                    var k = from[4..].Trim();
                    context.Vars.TryGetValue(k, out val);
                }
                else if (string.Equals(from, "signalValue", StringComparison.OrdinalIgnoreCase))
                    val = context.SignalValue;
                else if (context.MatchAttributes.TryGetValue(from, out var m))
                    val = m;
                else if (context.Vars.TryGetValue(from, out var v))
                    val = v;
                else
                    val = from;

                if (val != null)
                    context.Vars[toKey.Trim()] = val;
            }
        }

        public static ActionFlowGraph? ParseGraph(string? json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            try
            {
                return JsonSerializer.Deserialize<ActionFlowGraph>(json, JsonOptions);
            }
            catch
            {
                return null;
            }
        }

        private static ActionFlowExecuteResult Fail(long id, string name, string message) => new()
        {
            Success = false,
            FlowId = id,
            FlowName = name,
            Message = message
        };
    }
}
