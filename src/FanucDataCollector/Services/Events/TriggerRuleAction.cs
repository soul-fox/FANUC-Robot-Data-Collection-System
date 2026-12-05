using System.Text.Json;
using System.Text.Json.Serialization;

namespace FanucDataCollector.Services.Events
{
    /// <summary>
    /// 触发规则联动动作（持久化为 trigger_rules.actions JSON 数组）。
    /// 字段按动作类型选用；未知字段可放在 extension 中由 Handler 自行读取。
    /// </summary>
    public class TriggerRuleAction
    {
        /// <summary>
        /// UpdateEntity | NotifyUi | WriteSignal | WriteSignalRange | RaiseAlarm |
        /// DownloadRecipe | DownloadProcessSheet | WriteWorkOrderInfo |
        /// PublishSubFrontendContext | StartWorkOrder | ReportWork | ResolveWorkIntake |
        /// CollectSegmentGaps | DownloadSegmentProcess | LookupEnrich | StringSplit
        /// </summary>
        [JsonPropertyName("type")]
        public string Type { get; set; } = string.Empty;

        /// <summary>AlarmOnly | Interlock（失败不回滚 Purpose）</summary>
        [JsonPropertyName("failureStrategy")]
        public string FailureStrategy { get; set; } = "AlarmOnly";

        [JsonPropertyName("operator")]
        public string? Operator { get; set; }

        // ---- UpdateEntity ----
        [JsonPropertyName("entity")]
        public string? Entity { get; set; }

        /// <summary>实体主键；支持模板如 {{context.workOrderId}}</summary>
        [JsonPropertyName("id")]
        public string? Id { get; set; }

        /// <summary>要更新的字段字典（值支持模板）</summary>
        [JsonPropertyName("set")]
        public Dictionary<string, string>? Set { get; set; }

        // ---- NotifyUi ----
        [JsonPropertyName("topic")]
        public string? Topic { get; set; }

        [JsonPropertyName("payload")]
        public JsonElement? Payload { get; set; }

        // ---- WriteSignal ----
        [JsonPropertyName("deviceName")]
        public string? DeviceName { get; set; }

        [JsonPropertyName("signalConfigId")]
        public long? SignalConfigId { get; set; }

        [JsonPropertyName("addressType")]
        public string? AddressType { get; set; }

        [JsonPropertyName("address")]
        public int? Address { get; set; }

        [JsonPropertyName("value")]
        public string? Value { get; set; }

        [JsonPropertyName("boolValue")]
        public bool? BoolValue { get; set; }

        // ---- WriteSignalRange（连续地址批量写）----
        /// <summary>连续写起始地址（优先于 address；也可由 signalConfigId 解析）</summary>
        [JsonPropertyName("addressStart")]
        public int? AddressStart { get; set; }

        /// <summary>连续写入数量（1–512）</summary>
        [JsonPropertyName("addressCount")]
        public int? AddressCount { get; set; }

        /// <summary>地址步进，默认 1（FANUC 地址号 / S7 StartByte）</summary>
        [JsonPropertyName("addressStride")]
        public int? AddressStride { get; set; }

        /// <summary>逐地址写入值（支持模板）；长度不足时用 value/boolValue 填充</summary>
        [JsonPropertyName("values")]
        public List<string>? Values { get; set; }

        /// <summary>S7：DB 号（未用 signalConfigId 时）</summary>
        [JsonPropertyName("dbNumber")]
        public int? DbNumber { get; set; }

        /// <summary>S7：数据类型（未用 signalConfigId 时）</summary>
        [JsonPropertyName("dataType")]
        public string? DataType { get; set; }

        /// <summary>允许写未在信号表配置的地址（连续区间常用，默认 true）</summary>
        [JsonPropertyName("allowUnconfiguredAddresses")]
        public bool? AllowUnconfiguredAddresses { get; set; }

        // ---- RaiseAlarm ----
        [JsonPropertyName("message")]
        public string? Message { get; set; }

        [JsonPropertyName("severity")]
        public string? Severity { get; set; }

        // ---- DownloadRecipe / StartWorkOrder / ReportWork / ResolveWorkIntake ----
        [JsonPropertyName("recipeId")]
        public long? RecipeId { get; set; }

        [JsonPropertyName("productTypeId")]
        public long? ProductTypeId { get; set; }

        [JsonPropertyName("useRuleProduct")]
        public bool UseRuleProduct { get; set; } = true;

        [JsonPropertyName("workOrderId")]
        public long? WorkOrderId { get; set; }

        /// <summary>也可写字符串模板，优先于 workOrderId</summary>
        [JsonPropertyName("workOrderIdExpr")]
        public string? WorkOrderIdExpr { get; set; }

        [JsonPropertyName("downloadRecipe")]
        public bool DownloadRecipe { get; set; } = true;

        /// <summary>工艺下发设备范围；空则兼容旧全量行为</summary>
        [JsonPropertyName("deviceScope")]
        public string? DeviceScope { get; set; }

        /// <summary>工单入口 ID（ResolveWorkIntake）；空则按信号/设备自动查找</summary>
        [JsonPropertyName("intakeProfileId")]
        public long? IntakeProfileId { get; set; }

        /// <summary>DownloadProcessSheet：指定工艺参数表 ID；空则按设备优先级自动匹配</summary>
        [JsonPropertyName("sheetId")]
        public long? SheetId { get; set; }

        /// <summary>CollectSegmentGaps / DownloadSegmentProcess：指定分段工艺库 ID</summary>
        [JsonPropertyName("libraryId")]
        public long? LibraryId { get; set; }

        [JsonPropertyName("qty")]
        public string? Qty { get; set; }

        [JsonPropertyName("complete")]
        public bool Complete { get; set; }

        [JsonPropertyName("remark")]
        public string? Remark { get; set; }

        /// <summary>WriteWorkOrderInfo：工单字段/属性 → 信号写入映射（必配，空则失败）</summary>
        [JsonPropertyName("mappings")]
        public List<WorkOrderWriteMappingItem>? Mappings { get; set; }

        /// <summary>
        /// WriteWorkOrderInfo 配置态：按工单类型筛选可选属性（仅前端编辑用，运行时忽略）。
        /// </summary>
        [JsonPropertyName("workOrderTypeFilterId")]
        public long? WorkOrderTypeFilterId { get; set; }

        // ---- LookupEnrich / ComposeAttributes（通用属性契约）----
        [JsonPropertyName("lookupTableId")]
        public long? LookupTableId { get; set; }

        /// <summary>兼容旧配置：WorkOrder | Product | Context</summary>
        [JsonPropertyName("attributeSource")]
        public string? AttributeSource { get; set; }

        [JsonPropertyName("filterKeys")]
        public List<string>? FilterKeys { get; set; }

        [JsonPropertyName("targetSheetId")]
        public long? TargetSheetId { get; set; }

        [JsonPropertyName("targetLibraryId")]
        public long? TargetLibraryId { get; set; }

        /// <summary>查表输入映射：来源 → 中间表条件列键（toKey）</summary>
        [JsonPropertyName("inputMappings")]
        public List<Attributes.AttributeMappingItem>? InputMappings { get; set; }

        /// <summary>查表输出映射：中间表参数列 → 目标袋键（高级；优先用 outputBindings）</summary>
        [JsonPropertyName("outputMappings")]
        public List<Attributes.AttributeMappingItem>? OutputMappings { get; set; }

        /// <summary>
        /// 查表输出绑定（推荐）：列 → 用途（工艺筛选/分段筛选/子前端）。
        /// 有此字段时优先于 outputMappings。
        /// </summary>
        [JsonPropertyName("outputBindings")]
        public List<Attributes.LookupOutputBinding>? OutputBindings { get; set; }

        /// <summary>输出路由：Match / Sheet / Library / Signal（高级）</summary>
        [JsonPropertyName("outputRoutes")]
        public List<Attributes.AttributeOutputRoute>? OutputRoutes { get; set; }

        /// <summary>Download/Collect：是否合并查表暂存筛选（默认 true）</summary>
        [JsonPropertyName("useStagedFilters")]
        public bool? UseStagedFilters { get; set; }

        /// <summary>
        /// Download/Collect：要合并的暂存名列表（空=合并全部可用暂存）。
        /// 名称来自中间表补全 outputBindings.stageName，可跨动作流引用。
        /// </summary>
        [JsonPropertyName("stagedFilterNames")]
        public List<string>? StagedFilterNames { get; set; }

        /// <summary>ComposeAttributes：显式合并映射</summary>
        [JsonPropertyName("composeMappings")]
        public List<Attributes.AttributeMappingItem>? ComposeMappings { get; set; }

        /// <summary>Compose / StringSplit 输出袋名，默认 match</summary>
        [JsonPropertyName("outputBag")]
        public string? OutputBag { get; set; }

        // ---- StringSplit（字符拆分）----
        /// <summary>WorkOrder | Product | Match | Var | Const | Signal | Bag | SignalValue</summary>
        [JsonPropertyName("fromSource")]
        public string? FromSource { get; set; }

        [JsonPropertyName("fromKey")]
        public string? FromKey { get; set; }

        [JsonPropertyName("fromBag")]
        public string? FromBag { get; set; }

        [JsonPropertyName("constValue")]
        public string? ConstValue { get; set; }

        /// <summary>分隔符（支持多字符；空则整串写入第一段）</summary>
        [JsonPropertyName("delimiter")]
        public string? Delimiter { get; set; }

        /// <summary>有序输出键名：第 i 段写入 outputKeys[i]</summary>
        [JsonPropertyName("outputKeys")]
        public List<string>? OutputKeys { get; set; }

        /// <summary>>0 时限制最多拆分段数（最后一段吞剩余）</summary>
        [JsonPropertyName("maxParts")]
        public int? MaxParts { get; set; }

        /// <summary>段首尾去空白；默认 true</summary>
        [JsonPropertyName("trimParts")]
        public bool? TrimParts { get; set; }

        /// <summary>跳过空段后再按序写入 keys；默认 false</summary>
        [JsonPropertyName("removeEmpty")]
        public bool? RemoveEmpty { get; set; }

        /// <summary>
        /// Download / Collect：属性来自哪个袋。
        /// match（默认）| sheet:{id} | library:{id} | 空=旧行为
        /// </summary>
        [JsonPropertyName("attributesFrom")]
        public string? AttributesFrom { get; set; }

        /// <summary>HttpNotifyUpstream：URL（支持模板）</summary>
        [JsonPropertyName("url")]
        public string? Url { get; set; }

        [JsonPropertyName("httpMethod")]
        public string? HttpMethod { get; set; }

        /// <summary>高级：手写 JSON Body 模板（bodyMode=template 或未配 bodyFields 时使用）</summary>
        [JsonPropertyName("bodyTemplate")]
        public string? BodyTemplate { get; set; }

        /// <summary>
        /// HttpNotifyUpstream 提交体模式：
        /// object=字段拼成 JSON 对象；batchArray={totalNum,data:[对象]}；template=手写 bodyTemplate
        /// </summary>
        [JsonPropertyName("bodyMode")]
        public string? BodyMode { get; set; }

        /// <summary>可视化字段列表（优先于手写模板）</summary>
        [JsonPropertyName("bodyFields")]
        public List<HttpNotifyBodyField>? BodyFields { get; set; }

        [JsonExtensionData]
        public Dictionary<string, JsonElement>? ExtensionData { get; set; }
    }

    /// <summary>HTTP 通知上游：一条 Body 字段（面向配置人员，无需手写 JSON）</summary>
    public class HttpNotifyBodyField
    {
        /// <summary>提交到上游的字段名，如 TaskId</summary>
        [JsonPropertyName("key")]
        public string Key { get; set; } = string.Empty;

        /// <summary>界面说明，如「任务内码」</summary>
        [JsonPropertyName("label")]
        public string? Label { get; set; }

        /// <summary>
        /// fixed=固定值；workOrder=工单字段；attribute=工单/匹配属性键；
        /// var=上下文变量；now=当前时间；operator=操作员
        /// </summary>
        [JsonPropertyName("source")]
        public string Source { get; set; } = "fixed";

        /// <summary>fixed 的常量；workOrder/attribute/var 的键名</summary>
        [JsonPropertyName("value")]
        public string? Value { get; set; }

        /// <summary>时间类取值格式：iso | local（yyyy-MM-dd HH:mm:ss），默认 local</summary>
        [JsonPropertyName("dateFormat")]
        public string? DateFormat { get; set; }
    }

    /// <summary>工单信息写入设备的一条映射。</summary>
    public class WorkOrderWriteMappingItem
    {
        /// <summary>Field（工单固定字段）| Attribute（工单动态属性）</summary>
        [JsonPropertyName("sourceType")]
        public string SourceType { get; set; } = "Attribute";

        /// <summary>Field: orderNo/externalId/plannedQty/…；Attribute: 属性键</summary>
        [JsonPropertyName("sourceKey")]
        public string SourceKey { get; set; } = string.Empty;

        [JsonPropertyName("signalConfigId")]
        public long? SignalConfigId { get; set; }

        [JsonPropertyName("addressType")]
        public string? AddressType { get; set; }

        [JsonPropertyName("address")]
        public int? Address { get; set; }
    }

    public class TriggerActionContext
    {
        public TriggerRule Rule { get; set; } = null!;
        public string DeviceName { get; set; } = string.Empty;
        public string SignalName { get; set; } = string.Empty;
        /// <summary>触发时信号当前值（字符串化）</summary>
        public string? SignalValue { get; set; }
        public long? ProductId { get; set; }
        public string? SessionId { get; set; }
        public long? WorkOrderId { get; set; }
        /// <summary>动作链可读写的临时变量</summary>
        public Dictionary<string, string> Vars { get; } = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>工艺匹配用合成属性（≡ Bags["match"] 视图）</summary>
        public Dictionary<string, string> MatchAttributes { get; } = new(StringComparer.Ordinal);
        /// <summary>
        /// 按工艺表分区的匹配属性（LookupEnrich 指定 targetSheetId / Sheet 路由时写入）。
        /// DownloadProcessSheet 指定同 sheetId 时会叠到全局 MatchAttributes 之上。
        /// </summary>
        public Dictionary<long, Dictionary<string, string>> MatchAttributesBySheet { get; } = new();
        /// <summary>按分段库分区的匹配属性</summary>
        public Dictionary<long, Dictionary<string, string>> MatchAttributesByLibrary { get; } = new();
        /// <summary>命名属性袋：signals / lookup:{id} / 自定义</summary>
        public Dictionary<string, Dictionary<string, string>> Bags { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>查表输出绑定登记的命名暂存（工艺/分段下发合并用）</summary>
        public List<Attributes.StagedFilterEntry> StagedFilters { get; } = new();

        public void RegisterStagedFilter(Attributes.StagedFilterEntry entry)
        {
            if (entry == null || string.IsNullOrWhiteSpace(entry.AttributeKey)) return;
            var name = string.IsNullOrWhiteSpace(entry.Name) ? entry.AttributeKey : entry.Name.Trim();
            entry.Name = name;
            var idx = StagedFilters.FindIndex(x =>
                string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase)
                && x.SheetId == entry.SheetId
                && x.LibraryId == entry.LibraryId);
            if (idx >= 0) StagedFilters[idx] = entry;
            else StagedFilters.Add(entry);

            Vars[$"stage.{name}"] = entry.Value ?? "";
            Vars[$"stage.key.{name}"] = entry.AttributeKey;
        }

        /// <summary>把暂存筛选叠进 attrs（可按表/库/暂存名过滤）。</summary>
        public void MergeStagedFilters(
            Dictionary<string, string> attrs,
            long? sheetId = null,
            long? libraryId = null,
            IReadOnlyCollection<string>? names = null)
        {
            if (attrs == null) return;
            HashSet<string>? nameSet = null;
            if (names != null && names.Count > 0)
            {
                nameSet = names
                    .Where(n => !string.IsNullOrWhiteSpace(n))
                    .Select(n => n.Trim())
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
            }

            foreach (var s in StagedFilters)
                TryMergeOneStaged(attrs, s, sheetId, libraryId, nameSet);
        }

        /// <summary>合并外部（设备级缓存 / 其它动作串）暂存。</summary>
        public static void MergeStagedEntries(
            Dictionary<string, string> attrs,
            IEnumerable<Attributes.StagedFilterEntry> entries,
            long? sheetId = null,
            long? libraryId = null,
            IReadOnlyCollection<string>? names = null)
        {
            if (attrs == null || entries == null) return;
            HashSet<string>? nameSet = null;
            if (names != null && names.Count > 0)
            {
                nameSet = names
                    .Where(n => !string.IsNullOrWhiteSpace(n))
                    .Select(n => n.Trim())
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
            }

            foreach (var s in entries)
                TryMergeOneStaged(attrs, s, sheetId, libraryId, nameSet);
        }

        private static void TryMergeOneStaged(
            Dictionary<string, string> attrs,
            Attributes.StagedFilterEntry s,
            long? sheetId,
            long? libraryId,
            HashSet<string>? nameSet)
        {
            if (s == null || string.IsNullOrWhiteSpace(s.AttributeKey)) return;
            if (nameSet != null && nameSet.Count > 0)
            {
                var hitName = !string.IsNullOrWhiteSpace(s.Name) && nameSet.Contains(s.Name.Trim());
                var hitKey = nameSet.Contains(s.AttributeKey.Trim());
                if (!hitName && !hitKey) return;
            }
            if (sheetId is > 0 && s.SheetId is > 0 && s.SheetId != sheetId) return;
            if (libraryId is > 0 && s.LibraryId is > 0 && s.LibraryId != libraryId) return;

            attrs[s.AttributeKey.Trim()] = s.Value ?? "";
            if (!string.IsNullOrWhiteSpace(s.Name)
                && !string.Equals(s.Name, s.AttributeKey, StringComparison.OrdinalIgnoreCase))
                attrs[s.Name.Trim()] = s.Value ?? "";
        }

        public Dictionary<string, string> GetOrCreateBag(string bagName)
        {
            var name = (bagName ?? Attributes.ActionBagNames.Match).Trim();
            if (string.IsNullOrEmpty(name)
                || string.Equals(name, Attributes.ActionBagNames.Match, StringComparison.OrdinalIgnoreCase))
                return MatchAttributes;

            if (Attributes.ActionBagNames.TryParseSheet(name, out var sheetId))
            {
                if (!MatchAttributesBySheet.TryGetValue(sheetId, out var sheetBag))
                {
                    sheetBag = new Dictionary<string, string>(StringComparer.Ordinal);
                    MatchAttributesBySheet[sheetId] = sheetBag;
                }
                return sheetBag;
            }

            if (Attributes.ActionBagNames.TryParseLibrary(name, out var libId))
            {
                if (!MatchAttributesByLibrary.TryGetValue(libId, out var libBag))
                {
                    libBag = new Dictionary<string, string>(StringComparer.Ordinal);
                    MatchAttributesByLibrary[libId] = libBag;
                }
                return libBag;
            }

            if (!Bags.TryGetValue(name, out var bag))
            {
                bag = new Dictionary<string, string>(StringComparer.Ordinal);
                Bags[name] = bag;
            }
            return bag;
        }

        public void PutBagValue(string bagName, string key, string? value)
        {
            if (string.IsNullOrWhiteSpace(key)) return;
            GetOrCreateBag(bagName)[key.Trim()] = value?.Trim() ?? "";
            // match 袋始终镜像，便于旧 Handler
            if (string.Equals(bagName, Attributes.ActionBagNames.Match, StringComparison.OrdinalIgnoreCase)
                || string.IsNullOrWhiteSpace(bagName))
                MatchAttributes[key.Trim()] = value?.Trim() ?? "";
        }

        public bool TryGetBagValue(string bagName, string key, out string value)
        {
            value = "";
            if (string.IsNullOrWhiteSpace(key)) return false;
            var bag = GetOrCreateBag(bagName);
            if (bag.TryGetValue(key.Trim(), out var v))
            {
                value = v;
                return true;
            }
            var hit = bag.FirstOrDefault(kv =>
                string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase));
            if (string.IsNullOrEmpty(hit.Key)) return false;
            value = hit.Value;
            return true;
        }

        /// <summary>按 attributesFrom 解析消费端属性（叠专属袋 + 可选查表暂存）。</summary>
        public Dictionary<string, string> ResolveAttributesFrom(
            string? attributesFrom,
            long? sheetId = null,
            long? libraryId = null,
            bool mergeStagedFilters = true,
            IReadOnlyCollection<string>? stagedFilterNames = null,
            IEnumerable<Attributes.StagedFilterEntry>? externalStaged = null)
        {
            var attrs = new Dictionary<string, string>(MatchAttributes, StringComparer.Ordinal);
            var from = (attributesFrom ?? "").Trim();
            if (!string.IsNullOrEmpty(from)
                && !string.Equals(from, Attributes.ActionBagNames.Match, StringComparison.OrdinalIgnoreCase))
            {
                foreach (var kv in GetOrCreateBag(from))
                    attrs[kv.Key] = kv.Value;
            }

            if (sheetId is > 0 && MatchAttributesBySheet.TryGetValue(sheetId.Value, out var sheetBag))
            {
                foreach (var kv in sheetBag)
                    attrs[kv.Key] = kv.Value;
            }

            if (libraryId is > 0 && MatchAttributesByLibrary.TryGetValue(libraryId.Value, out var libBag))
            {
                foreach (var kv in libBag)
                    attrs[kv.Key] = kv.Value;
            }

            if (mergeStagedFilters)
            {
                // 先叠设备级/其它动作串缓存，再叠本上下文（本上下文优先）
                if (externalStaged != null)
                    MergeStagedEntries(attrs, externalStaged, sheetId, libraryId, stagedFilterNames);
                MergeStagedFilters(attrs, sheetId, libraryId, stagedFilterNames);
            }

            return attrs;
        }
    }
}
