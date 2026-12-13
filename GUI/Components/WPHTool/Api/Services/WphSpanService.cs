using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using PMI.WPHTool.Api.Common;
using PMI.WPHTool.Api.Configuration;
using PMI.WPHTool.Api.Data;
using PMI.WPHTool.Api.Models;

namespace PMI.WPHTool.Api.Services;

/// <summary>
/// 等价 com.wph.tool.service.impl.WphSpanServiceImpl：树构建、精简视图、甘特图与定时清理。
///
/// <p>业务算法逐段保留，仅把 MyBatis-Plus 数据访问换成 Dapper 仓储。
/// 注意 Java 侧对「第一个匹配 span」使用 Optional#findFirst，本类同样只取首个匹配。
/// </summary>
public class WphSpanService
{
    /// <summary>甘特图单节点允许的最大跨度（120 分钟），超过的容器节点不参与时间轴。</summary>
    private const long TimelineMaxSpanMillis = 120L * 60 * 1000L;

    /// <summary>等价 careSpan 白名单（顺序与 Java 一致；inspect_defect_upload / defect_processing 在原实现中被注释）。</summary>
    private static readonly string[] CareSpan =
    {
        SpanNames.LoadWaferToAligner,
        SpanNames.WaferInspect,
        SpanNames.UnloadWafer,
        SpanNames.LoadWaferToArm1FromAligner,
        SpanNames.RunWafer,
        SpanNames.Alignment,
        SpanNames.Cow,
        SpanNames.SetOptics,
        SpanNames.Af,
        SpanNames.LightTrain,
        SpanNames.Run,
        SpanNames.GenerateLot,
        SpanNames.Wpp,
        SpanNames.LowAlignment,
        SpanNames.HighAlignment,
        SpanNames.AlignmentAf
    };

    /// <summary>等价 nameMap：埋点名 -> 页面展示名。</summary>
    private static readonly Dictionary<string, string> NameMap = new()
    {
        [SpanNames.WaferInspect] = "Lot Inspection",
        [SpanNames.LoadWaferToAligner] = "Load Wafer (Slot to PreAligner)",
        [SpanNames.LoadWaferToStage] = "Load Wafer (Arm1 to Stage)",
        [SpanNames.LoadWaferToArm1FromAligner] = "Load Wafer (PreAligner to Arm1)",
        [SpanNames.Af] = "AF",
        [SpanNames.RunWafer] = "Wafer Inspection",
        [SpanNames.Alignment] = "Alignment",
        [SpanNames.SetOptics] = "Set Optics",
        [SpanNames.LightTrain] = "Light Training",
        [SpanNames.UnloadWafer] = "Unload Wafer (Stage to Arm)",
        [SpanNames.Run] = "Defect Inspection run",
        [SpanNames.GenerateLot] = "Saved wafer results",
        [SpanNames.Wpp] = "WPP",
        [SpanNames.Cow] = "COW",
        [SpanNames.UnloadWaferToPortFromArm2] = "Unload Wafer (Arm to Foup)",
        [SpanNames.LowAlignment] = "Low Alignment",
        [SpanNames.HighAlignment] = "High Alignment",
        [SpanNames.AlignmentAf] = "Alignment AF"
    };

    private static readonly string[] TimelineNames =
    {
        "Load Wafer (Arm1 to Stage)",
        "Alignment",
        "Wafer Inspection",
        "Unload Wafer (Stage to Arm)"
    };

    private static readonly Regex TestNamePattern = new("test=([^\\]]+)", RegexOptions.Compiled);

    private readonly WphRepository _repo;
    private readonly WphOptions _options;
    private readonly ILogger<WphSpanService> _logger;

    public WphSpanService(WphRepository repo, IOptions<WphOptions> options, ILogger<WphSpanService> logger)
    {
        _repo = repo;
        _options = options.Value;
        _logger = logger;
    }

    /// <summary>等价 deleteOldWphSpanData：删除 start_time 早于「当前时间 - 90 天」当天 0 点的数据。</summary>
    public async Task DeleteOldWphSpanDataAsync(CancellationToken ct = default)
    {
        var cutoffDate = TimeUtil.BeginOfDay(DateTime.Now.AddDays(-90));
        var deletedCount = await _repo.DeleteByStartTimeBeforeAsync(cutoffDate, ct);
        _logger.LogInformation("Deleted {Count} WphSpan records with startTime before {Cutoff}",
            deletedCount, TimeUtil.FormatDateTime(cutoffDate));
    }

    /// <summary>等价 getInspectSpanIds：按 wafer_inspect / run_wafer 与时间区间查根节点。</summary>
    public async Task<List<ParentSpanInfo>> GetInspectSpanIdsAsync(string? start, string? end, CancellationToken ct = default)
    {
        var names = new[] { SpanNames.WaferInspect, SpanNames.RunWafer };
        var allWphSpans = await _repo.SelectRootByNameInAndStartTimeBetweenAsync(
            names, TimeUtil.ParseDateTime(start), TimeUtil.ParseDateTime(end), ct);

        var parentIds = DistinctByInsertion(allWphSpans
            .Where(a => IsBlank(a.ParentSpanId))
            .Select(a => a.SpanId!));

        var result = new List<ParentSpanInfo>();
        foreach (var parentId in parentIds)
        {
            var childCount = allWphSpans.LongCount(span => string.Equals(parentId, span.ParentSpanId, StringComparison.Ordinal));
            var self = allWphSpans.FirstOrDefault(span => string.Equals(parentId, span.SpanId, StringComparison.Ordinal));
            var startTime = self?.StartTime;
            var lotName = JsonUtils.GetString(self?.Attributes, "lotId") ?? parentId;
            result.Add(new ParentSpanInfo(parentId, childCount, startTime, lotName));
        }

        return result
            .OrderBy(info => info.StartTime ?? DateTime.MaxValue) // Java: nullsLast
            .ToList();
    }

    /// <summary>等价 getAllParentSpanIds：全表 parentSpanId 为 null 的 span 作为父节点。</summary>
    public async Task<List<ParentSpanInfo>> GetAllParentSpanIdsAsync(CancellationToken ct = default)
    {
        var allWphSpans = await _repo.SelectAllSpansAsync(ct);

        var parentIds = DistinctByInsertion(allWphSpans
            .Where(a => a.ParentSpanId == null)
            .Select(a => a.SpanId!));

        var result = parentIds
            .Select(parentId => new ParentSpanInfo(
                parentId,
                allWphSpans.LongCount(span => string.Equals(parentId, span.ParentSpanId, StringComparison.Ordinal)),
                null,
                null))
            .ToList();

        return result
            .OrderBy(info => info.ParentSpanId, StringComparer.Ordinal) // Java: nullsLast
            .ToList();
    }

    /// <summary>等价 getSpansByTraceId：可选表级 getInfo 清理 + 全量 spans + 树。</summary>
    public async Task<TraceSpanResponse> GetSpansByTraceIdAsync(string? traceId, CancellationToken ct = default)
    {
        if (_options.Trace.CleanGetInfoAttributes)
        {
            var removed = await _repo.DeleteByAttributesContainingAsync("getInfo", ct);
            if (removed > 0)
            {
                _logger.LogWarning("getSpansByTraceId 清理 attributes 含 getInfo 的记录 {Count} 条（等价旧版实现，开关已开启）", removed);
            }
        }

        var wphSpans = await _repo.SelectByTraceIdAsync(traceId, ct);
        var treeNodes = BuildSpanTree(wphSpans);

        return new TraceSpanResponse
        {
            TraceId = traceId,
            Spans = wphSpans,
            WphTimelineItemList = null,
            Tree = treeNodes,
            Count = wphSpans.Count
        };
    }

    /// <summary>等价 getSimpleSpansByTraceId：精简视图（白名单 + 改名 + 父子重排 + Test 分组 + 甘特数据）。</summary>
    public async Task<TraceSpanResponse> GetSimpleSpansByTraceIdAsync(string? traceId, CancellationToken ct = default)
    {
        var wphSpans = await _repo.SelectByTraceIdAsync(traceId, ct);
        var careSet = new HashSet<string>(CareSpan, StringComparer.Ordinal);
        var careSpanWphSpans = wphSpans.Where(s => s.Name != null && careSet.Contains(s.Name)).ToList();

        // 扫描面积/时间/速度：run span 的 attributes 用父级 scan 的覆盖
        foreach (var runSpan in wphSpans.Where(s => string.Equals(s.Name, SpanNames.Run, StringComparison.Ordinal)))
        {
            var scan = wphSpans.FirstOrDefault(s =>
                string.Equals(runSpan.SpanId, s.ParentSpanId, StringComparison.Ordinal)
                && string.Equals(s.Name, SpanNames.Scan, StringComparison.Ordinal));
            if (scan != null)
            {
                runSpan.Attributes = scan.Attributes;
            }
        }

        // 缺陷处理移动到 run_wafer 下
        var runWafer = wphSpans.FirstOrDefault(s => string.Equals(s.Name, SpanNames.RunWafer, StringComparison.Ordinal));
        foreach (var span in wphSpans.Where(s =>
                     string.Equals(s.Name, SpanNames.InspectDefectUpload, StringComparison.Ordinal)
                     || string.Equals(s.Name, SpanNames.GenerateLot, StringComparison.Ordinal)
                     || string.Equals(s.Name, SpanNames.DefectProcessing, StringComparison.Ordinal)))
        {
            if (runWafer != null)
            {
                span.ParentSpanId = runWafer.SpanId;
            }
        }

        var waferInspect = wphSpans.FirstOrDefault(s => string.Equals(s.Name, SpanNames.WaferInspect, StringComparison.Ordinal));

        // Saved wafer results 等移动到 waferInspect 下
        foreach (var span in wphSpans.Where(s =>
                     string.Equals(s.Name, SpanNames.GenerateLot, StringComparison.Ordinal)
                     || string.Equals(s.Name, SpanNames.Wpp, StringComparison.Ordinal)
                     || string.Equals(s.Name, SpanNames.Alignment, StringComparison.Ordinal)
                     || string.Equals(s.Name, SpanNames.Cow, StringComparison.Ordinal)
                     || string.Equals(s.Name, SpanNames.LoadWaferToArm1FromAligner, StringComparison.Ordinal)))
        {
            if (waferInspect != null)
            {
                span.ParentSpanId = waferInspect.SpanId;
            }
        }

        // load_wafer_to_stage 时间统计（分支一：continuation span 存在）
        var continueLoadWaferToStage = wphSpans.FirstOrDefault(s =>
            string.Equals(s.Name, SpanNames.LoadWaferToStageFromAlignerAndUnloadWafer, StringComparison.Ordinal));
        if (continueLoadWaferToStage != null)
        {
            var loadWaferToArm2FromStage = wphSpans.FirstOrDefault(s =>
                string.Equals(continueLoadWaferToStage.SpanId, s.ParentSpanId, StringComparison.Ordinal)
                && string.Equals(s.Name, SpanNames.LoadWaferToArm2FromStage, StringComparison.Ordinal));
            var moveStageToTransition = loadWaferToArm2FromStage == null
                ? null
                : wphSpans.FirstOrDefault(s =>
                    loadWaferToArm2FromStage.StartTime != null && s.StartTime != null
                    && loadWaferToArm2FromStage.StartTime.Value < s.StartTime.Value
                    && string.Equals(continueLoadWaferToStage.SpanId, s.ParentSpanId, StringComparison.Ordinal)
                    && string.Equals(s.Name, SpanNames.MoveStageToTransition, StringComparison.Ordinal));
            var loadWaferToStageFromArm1 = wphSpans.FirstOrDefault(s =>
                string.Equals(s.Name, SpanNames.LoadWaferToStageFromArm1, StringComparison.Ordinal));
            if (loadWaferToStageFromArm1 != null && moveStageToTransition != null)
            {
                loadWaferToStageFromArm1.Name = SpanNames.LoadWaferToStage;
                loadWaferToStageFromArm1.ParentSpanId = continueLoadWaferToStage.ParentSpanId;
                loadWaferToStageFromArm1.StartTime = moveStageToTransition.StartTime;
                careSpanWphSpans.Add(loadWaferToStageFromArm1);
            }
        }

        // load_wafer_to_stage 时间统计（分支二：正常 load_wafer_to_stage 存在）
        var loadWaferToStage = wphSpans.FirstOrDefault(s => string.Equals(s.Name, SpanNames.LoadWaferToStage, StringComparison.Ordinal));
        if (loadWaferToStage != null)
        {
            var moveStageToTransition = wphSpans.FirstOrDefault(s =>
                string.Equals(loadWaferToStage.SpanId, s.ParentSpanId, StringComparison.Ordinal)
                && string.Equals(s.Name, SpanNames.MoveStageToTransition, StringComparison.Ordinal));
            var loadWaferToStageFromArm1 = wphSpans.FirstOrDefault(s =>
                string.Equals(s.Name, SpanNames.LoadWaferToStageFromArm1, StringComparison.Ordinal));
            if (loadWaferToStageFromArm1 != null && moveStageToTransition != null)
            {
                loadWaferToStageFromArm1.Name = SpanNames.LoadWaferToStage;
                loadWaferToStageFromArm1.ParentSpanId = loadWaferToStage.ParentSpanId;
                loadWaferToStageFromArm1.StartTime = moveStageToTransition.StartTime;

                var loadWaferToArm1FromAligner = wphSpans.FirstOrDefault(s =>
                    string.Equals(s.Name, SpanNames.LoadWaferToArm1FromAligner, StringComparison.Ordinal));
                // 不算 load_wafer_to_arm1_from_aligner 的时间
                if (loadWaferToArm1FromAligner?.EndTime != null && loadWaferToArm1FromAligner.StartTime != null)
                {
                    var arm1Time = (long)(loadWaferToArm1FromAligner.EndTime.Value - loadWaferToArm1FromAligner.StartTime.Value).TotalMilliseconds;
                    loadWaferToArm1FromAligner.StartTime = loadWaferToStage.StartTime;
                    loadWaferToArm1FromAligner.EndTime = TimeUtil.OffsetMilliseconds(loadWaferToStage.StartTime, arm1Time);
                    loadWaferToStageFromArm1.StartTime = TimeUtil.OffsetMilliseconds(moveStageToTransition.StartTime, arm1Time);
                }
                careSpanWphSpans.Add(loadWaferToStageFromArm1);
            }
        }

        // 连续上线片时下片时间统计：把下一片的 load_wafer_to_arm2_from_stage 改名为 unload_wafer 挂在当前 trace 下
        var next = await _repo.SelectNextWaferInspectSpanAsync(traceId, ct);
        if (next != null)
        {
            var nextWphSpans = await _repo.SelectByTraceIdOrderByStartTimeAscAsync(next.TraceId, ct);
            var nextContinues = nextWphSpans.FirstOrDefault(s =>
                string.Equals(s.Name, SpanNames.LoadWaferToStageFromAlignerAndUnloadWafer, StringComparison.Ordinal));
            if (nextContinues != null)
            {
                var moveStageToTransition = nextWphSpans.FirstOrDefault(s =>
                    string.Equals(nextContinues.SpanId, s.ParentSpanId, StringComparison.Ordinal)
                    && string.Equals(s.Name, SpanNames.MoveStageToTransition, StringComparison.Ordinal));
                var loadWaferToArm2FromStage = nextWphSpans.FirstOrDefault(s =>
                    string.Equals(nextContinues.SpanId, s.ParentSpanId, StringComparison.Ordinal)
                    && string.Equals(s.Name, SpanNames.LoadWaferToArm2FromStage, StringComparison.Ordinal));

                if (moveStageToTransition != null && loadWaferToArm2FromStage != null)
                {
                    loadWaferToArm2FromStage.Name = SpanNames.UnloadWafer;
                    loadWaferToArm2FromStage.StartTime = moveStageToTransition.StartTime;
                    // 源实现固定引用当前 trace 的 load_wafer_to_stage 节点，此处保持一致；缺失时跳过字段覆盖
                    if (loadWaferToStage != null)
                    {
                        loadWaferToArm2FromStage.TraceId = loadWaferToStage.TraceId;
                        loadWaferToArm2FromStage.ParentSpanId = loadWaferToStage.ParentSpanId;
                    }
                    careSpanWphSpans.Add(loadWaferToArm2FromStage);
                }

                var unloadWaferToPortFromArm2 = nextWphSpans.FirstOrDefault(s =>
                    string.Equals(nextContinues.SpanId, s.ParentSpanId, StringComparison.Ordinal)
                    && string.Equals(s.Name, SpanNames.UnloadWaferToPortFromArm2, StringComparison.Ordinal));
                if (unloadWaferToPortFromArm2 != null)
                {
                    if (loadWaferToStage != null)
                    {
                        unloadWaferToPortFromArm2.ParentSpanId = loadWaferToStage.ParentSpanId;
                        unloadWaferToPortFromArm2.TraceId = loadWaferToStage.TraceId;
                    }
                    careSpanWphSpans.Add(unloadWaferToPortFromArm2);
                }
            }
        }

        // 下片时间统计：unload_wafer 的 end 用子 load_wafer_to_arm2_from_stage 的 end 覆盖
        var unloadWafer = wphSpans.FirstOrDefault(s => string.Equals(s.Name, SpanNames.UnloadWafer, StringComparison.Ordinal));
        if (unloadWafer != null)
        {
            var unloadWaferComplete = wphSpans.FirstOrDefault(s =>
                string.Equals(unloadWafer.SpanId, s.ParentSpanId, StringComparison.Ordinal)
                && string.Equals(s.Name, SpanNames.LoadWaferToArm2FromStage, StringComparison.Ordinal));
            if (unloadWaferComplete != null)
            {
                unloadWafer.EndTime = unloadWaferComplete.EndTime;
            }

            var unloadWaferToPort = wphSpans.FirstOrDefault(s =>
                string.Equals(unloadWafer.SpanId, s.ParentSpanId, StringComparison.Ordinal)
                && string.Equals(s.Name, SpanNames.UnloadWaferToPortFromArm2, StringComparison.Ordinal));
            if (unloadWaferToPort != null)
            {
                unloadWaferToPort.ParentSpanId = unloadWafer.ParentSpanId;
                careSpanWphSpans.Add(unloadWaferToPort);
            }
        }

        // 改名（未命中的保持原名）
        foreach (var span in careSpanWphSpans)
        {
            if (span.Name != null && NameMap.TryGetValue(span.Name, out var mapped))
            {
                span.Name = mapped;
            }
        }

        var treeNodes = BuildSpanTree(careSpanWphSpans);

        // 无根节点时原实现会越界，这里直接返回空结构
        if (treeNodes.Count == 0)
        {
            return new TraceSpanResponse
            {
                TraceId = traceId,
                Spans = careSpanWphSpans,
                WphTimelineItemList = new List<WphTimelineItem>(),
                Tree = treeNodes,
                Count = careSpanWphSpans.Count
            };
        }

        var rootNode = treeNodes[0];
        rootNode.Children ??= new List<SpanTreeNode>();

        var waferInspection = rootNode.Children.FirstOrDefault(e => string.Equals(e.Name, "Wafer Inspection", StringComparison.Ordinal));
        if (waferInspection != null)
        {
            var tests = SplitTests(waferInspection.Children);
            if (tests.Count > 0)
            {
                foreach (var test in tests)
                {
                    test.ParentSpanId = waferInspection.SpanId;
                    test.SpanId = JavaHash.StableNodeHash(test.Name, test.StartTime, test.Children?.Count ?? 0).ToString();
                    test.Id = JavaHash.StableNodeHash(test.Name, test.StartTime, test.Children?.Count ?? 0);
                    test.Level = 3;

                    var setOptics = test.Children?.FirstOrDefault(c => string.Equals(c.Name, "Set Optics", StringComparison.Ordinal));
                    if (setOptics != null)
                    {
                        var match = TestNamePattern.Match(setOptics.Attributes ?? string.Empty);
                        if (match.Success)
                        {
                            test.Name = match.Groups[1].Value;
                        }
                    }

                    test.Attributes = "{}";
                    if (test.Children != null)
                    {
                        foreach (var child in test.Children)
                        {
                            child.ParentSpanId = test.SpanId;
                            child.Id = JavaHash.StableNodeHash(child.Name, child.StartTime, child.Children?.Count ?? 0);
                            child.Level = 4;
                        }
                    }
                }
            }
            waferInspection.Children = tests;
        }

        if (waferInspection != null && (waferInspection.Children == null || waferInspection.Children.Count == 0))
        {
            rootNode.Children.Remove(waferInspection);
        }

        var dataList = new List<WphTimelineItem>();
        foreach (var row in rootNode.Children)
        {
            if (row.Name == null || !TimelineNames.Contains(row.Name))
            {
                continue;
            }
            var item = new WphTimelineItem
            {
                TaskName = row.Name == "Load Wafer (Arm1 to Stage)"
                    ? "Load Wafer"
                    : row.Name == "Unload Wafer (Stage to Arm)"
                        ? "Unload Wafer"
                        : row.Name,
                Start = TimeUtil.ToUnixMillis(row.StartTime),
                Attributes = row.Attributes,
                End = row.EndTime != null
                    ? TimeUtil.ToUnixMillis(row.EndTime)
                    : (row.StartTime != null ? TimeUtil.ToUnixMillis(row.StartTime) - 1 : null),
                StartTimeStr = TimeUtil.ToMsStr(row.StartTime),
                EndTimeStr = TimeUtil.ToMsStr(row.EndTime)
            };
            dataList.Add(item);
        }

        return new TraceSpanResponse
        {
            TraceId = traceId,
            Spans = careSpanWphSpans,
            WphTimelineItemList = dataList,
            Tree = treeNodes,
            Count = careSpanWphSpans.Count
        };
    }

    /// <summary>等价 getTimelineByTraceId：剔除根节点/缺时间/超长跨度节点，按 start 升序。</summary>
    public async Task<List<WphTimelineItem>> GetTimelineByTraceIdAsync(string? traceId, CancellationToken ct = default)
    {
        var detail = await GetSpansByTraceIdAsync(traceId, ct);
        var spans = detail.Spans ?? new List<WphSpan>();

        var items = new List<WphTimelineItem>();
        var emittedSpanIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var span in spans)
        {
            if (span == null || span.StartTime == null || span.EndTime == null)
            {
                continue;
            }
            // 根节点是整条链路的容器，不是有实际耗时的业务节点
            if (span.ParentSpanId == null)
            {
                continue;
            }
            var taskName = span.Name;
            if (taskName == null || taskName.Trim().Length == 0)
            {
                continue;
            }
            var spanId = span.SpanId;
            if (spanId != null && !emittedSpanIds.Add(spanId))
            {
                continue;
            }

            var start = TimeUtil.ToUnixMillis(span.StartTime) ?? 0L;
            var end = TimeUtil.ToUnixMillis(span.EndTime) ?? 0L;
            if (end < start)
            {
                end = start;
            }
            if (end - start > TimelineMaxSpanMillis)
            {
                continue;
            }

            items.Add(new WphTimelineItem
            {
                TaskName = taskName,
                Start = start,
                End = end,
                SpanId = spanId,
                Attributes = span.Attributes,
                StartTimeStr = TimeUtil.ToMsStr(span.StartTime),
                EndTimeStr = TimeUtil.ToMsStr(span.EndTime)
            });
        }

        return items.OrderBy(item => item.Start ?? 0L).ToList();
    }

    /// <summary>等价 getSpansByParentId。</summary>
    public Task<List<WphSpan>> GetSpansByParentIdAsync(string? parentSpanId, CancellationToken ct = default)
    {
        return _repo.SelectByParentSpanIdAsync(parentSpanId, ct);
    }

    /// <summary>等价 listSpansByTraceIdPrefix：trace_id LIKE 'prefix%' 按 id 升序。</summary>
    public Task<List<WphSpan>> ListSpansByTraceIdPrefixAsync(string? traceId, CancellationToken ct = default)
    {
        return _repo.ListSpansByTraceIdPrefixAsync(traceId, ct);
    }

    // ------------------------------------------------------------------ 树构建

    /// <summary>等价 buildSpanTree：以 parentSpanId 空白为根，spanId 重复保留首个。</summary>
    public static List<SpanTreeNode> BuildSpanTree(List<WphSpan> wphSpans)
    {
        var roots = wphSpans.Where(span => IsBlank(span.ParentSpanId)).ToList();

        var spanMap = new Dictionary<string, WphSpan>(StringComparer.Ordinal);
        foreach (var span in wphSpans)
        {
            if (span.SpanId != null && !spanMap.ContainsKey(span.SpanId))
            {
                spanMap[span.SpanId] = span; // 重复 spanId 保留首个
            }
        }

        return roots.Select(span => BuildTreeNode(span, spanMap, 1)).ToList();
    }

    private static SpanTreeNode BuildTreeNode(WphSpan wphSpan, Dictionary<string, WphSpan> spanMap, int level)
    {
        var node = new SpanTreeNode
        {
            Id = wphSpan.Id,
            Name = wphSpan.Name,
            SpanId = wphSpan.SpanId,
            ParentSpanId = wphSpan.ParentSpanId,
            StartTime = wphSpan.StartTime,
            EndTime = wphSpan.EndTime,
            Attributes = wphSpan.Attributes,
            Level = level,
            Expanded = level <= 1
        };

        var children = spanMap.Values
            .Where(child => string.Equals(wphSpan.SpanId, child.ParentSpanId, StringComparison.Ordinal))
            .Select(child => BuildTreeNode(child, spanMap, level + 1))
            .OrderBy(child => child.StartTime ?? DateTime.MaxValue) // Java: nullsLast
            .ToList();

        var minStart = children
            .Where(child => child.StartTime != null)
            .OrderBy(child => child.StartTime)
            .FirstOrDefault();
        if (minStart != null)
        {
            node.StartTime = minStart.StartTime;
        }

        if (node.StartTime != null && node.EndTime != null)
        {
            node.Duration = (long)(node.EndTime.Value - node.StartTime.Value).TotalMilliseconds;
        }
        node.Children = children;
        node.HasChildren = children.Count > 0;
        node.StartTimeStr = TimeUtil.ToMsStr(node.StartTime);
        node.EndTimeStr = TimeUtil.ToMsStr(node.EndTime);
        return node;
    }

    // ------------------------------------------------------------------ Test 分组

    private static SpanTreeNode CreateTestNode(int index)
    {
        return new SpanTreeNode
        {
            Name = "Test " + index,
            Children = new List<SpanTreeNode>(),
            Expanded = true,
            HasChildren = true
        };
    }

    /// <summary>等价 splitTests：按 Set Optics 节点把子节点切分到多个 Test 节点。</summary>
    public static List<SpanTreeNode> SplitTests(List<SpanTreeNode>? spanTreeNodes)
    {
        if (spanTreeNodes == null || spanTreeNodes.Count == 0)
        {
            return new List<SpanTreeNode>();
        }

        var nodes = spanTreeNodes
            .Where(node => node.StartTime != null)
            .OrderBy(node => node.StartTime)
            .ToList();

        var setOpticsList = nodes
            .Where(node => string.Equals(node.Name, "Set Optics", StringComparison.Ordinal))
            .OrderBy(node => node.StartTime)
            .ToList();

        if (setOpticsList.Count == 0)
        {
            return new List<SpanTreeNode>();
        }

        var tests = new List<SpanTreeNode>();
        for (var i = 0; i < setOpticsList.Count; i++)
        {
            tests.Add(CreateTestNode(i + 1));
        }

        // 第一轮：非 Defect Processing 按时间归属
        foreach (var node in nodes)
        {
            if (string.Equals(node.Name, "Defect Processing", StringComparison.Ordinal))
            {
                continue;
            }
            var idx = FindTestIndex(node.StartTime!.Value, setOpticsList);
            tests[idx].Children!.Add(node);
        }

        // 第二轮：Defect Processing 按顺序归属，多余的放最后一个 Test
        var dps = nodes
            .Where(node => string.Equals(node.Name, "Defect Processing", StringComparison.Ordinal))
            .OrderBy(node => node.StartTime)
            .ToList();

        var count = Math.Min(dps.Count, tests.Count);
        for (var i = 0; i < count; i++)
        {
            tests[i].Children!.Add(dps[i]);
        }
        for (var i = count; i < dps.Count; i++)
        {
            tests[^1].Children!.Add(dps[i]);
        }

        // 每个 Test 内排序并重算时间
        foreach (var test in tests)
        {
            var children = test.Children!;
            children.Sort((a, b) => Nullable.Compare(a.StartTime, b.StartTime));
            test.HasChildren = children.Count > 0;

            if (children.Count > 0)
            {
                var start = children.Where(c => c.StartTime != null).Min(c => c.StartTime);
                var end = children.Where(c => c.EndTime != null).Max(c => c.EndTime);
                test.StartTime = start;
                test.EndTime = end;
                test.StartTimeStr = TimeUtil.ToMsStr(start);
                test.EndTimeStr = TimeUtil.ToMsStr(end);
                if (start != null && end != null)
                {
                    test.Duration = (long)(end.Value - start.Value).TotalMilliseconds;
                }
            }
        }

        return tests;
    }

    private static int FindTestIndex(DateTime startTime, List<SpanTreeNode> setOpticsList)
    {
        for (var i = 0; i < setOpticsList.Count - 1; i++)
        {
            var current = setOpticsList[i].StartTime!.Value;
            var next = setOpticsList[i + 1].StartTime!.Value;
            if (startTime >= current && startTime < next)
            {
                return i;
            }
        }
        return setOpticsList.Count - 1;
    }

    // ------------------------------------------------------------------ 工具

    /// <summary>等价 com.alibaba.excel.util.StringUtils#isBlank：null 或全空白。</summary>
    private static bool IsBlank(string? value) => string.IsNullOrWhiteSpace(value);

    /// <summary>等价 Collectors.toSet() 的去重：保留首次出现顺序（Java HashSet 顺序不稳定，此处仅保证结果确定）。</summary>
    private static List<string> DistinctByInsertion(IEnumerable<string> values)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var list = new List<string>();
        foreach (var value in values)
        {
            if (value != null && seen.Add(value))
            {
                list.Add(value);
            }
        }
        return list;
    }
}
