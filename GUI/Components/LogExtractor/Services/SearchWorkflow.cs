using LogExtractor.Models;

namespace LogExtractor.Services;

/// <summary>一次完整检索的工作结果：命中行 + 边界索引 + 每行的区间判定。</summary>
public sealed class SearchWorkflowResult
{
    public SearchResult Search { get; init; } = new();

    public BoundaryIndex Index { get; init; } = new();

    public IntervalResolver Resolver { get; init; } = null!;

    public IReadOnlyDictionary<LogMatchItem, ResolvedInterval?> LightTrainIntervals { get; init; }
        = new Dictionary<LogMatchItem, ResolvedInterval?>();

    public IReadOnlyDictionary<LogMatchItem, ResolvedInterval?> RunIntervals { get; init; }
        = new Dictionary<LogMatchItem, ResolvedInterval?>();
}

/// <summary>
/// 检索工作流：检索命中行 → 构建边界索引 → 回填文件序号 → 批量定位 Run 终点 → 逐行判定 LightTrain / Run 区间。
/// 界面的「检索」按钮与自检流程共用同一套逻辑，保证结果一致。
/// </summary>
public static class SearchWorkflow
{
    public static async Task<SearchWorkflowResult> RunAsync(
        SearchOptions options,
        IProgress<OperationProgress>? progress,
        CancellationToken token)
    {
        SearchResult search = await LogSearchService.SearchAsync(options, progress, token).ConfigureAwait(false);
        BoundaryIndex index = await BoundaryIndexService.BuildAsync(options.RootDirectory, options.OutputRootDirectory, progress, token).ConfigureAwait(false);

        var orderMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < index.Files.Count; i++)
        {
            orderMap[index.Files[i].Path] = index.Files[i].FileOrder;
        }

        foreach (LogMatchItem item in search.Items)
        {
            item.FileOrder = orderMap.TryGetValue(item.FilePath, out int order) ? order : -1;
        }

        var resolver = new IntervalResolver(index);
        var lightTrainIntervals = new Dictionary<LogMatchItem, ResolvedInterval?>();
        var runIntervals = new Dictionary<LogMatchItem, ResolvedInterval?>();
        var anchors = new Dictionary<string, BoundaryEvent>(StringComparer.Ordinal);
        var pendingRunItems = new List<LogMatchItem>();

        progress?.Report(new OperationProgress { Phase = "判定区间", Percent = 0, Detail = $"共 {search.Items.Count} 行命中" });

        foreach (LogMatchItem item in search.Items)
        {
            token.ThrowIfCancellationRequested();

            if (item.FileOrder < 0)
            {
                lightTrainIntervals[item] = null;
                runIntervals[item] = null;
                continue;
            }

            lightTrainIntervals[item] = resolver.ResolveLightTrain(item);

            BoundaryEvent? runStart = resolver.FindRunStart(item);
            if (runStart == null)
            {
                runIntervals[item] = null;
                continue;
            }

            if (!anchors.ContainsKey(runStart.RunId))
            {
                anchors[runStart.RunId] = runStart;
            }

            pendingRunItems.Add(item);
        }

        Dictionary<string, RunEndInfo> runEnds = anchors.Count == 0
            ? new Dictionary<string, RunEndInfo>(StringComparer.Ordinal)
            : await RunEndScanner.FindLastOccurrencesAsync(index, anchors.Values.ToList(), progress, token).ConfigureAwait(false);

        foreach (LogMatchItem item in pendingRunItems)
        {
            runIntervals[item] = resolver.ResolveRun(item, runEnds);
        }

        foreach (LogMatchItem item in search.Items)
        {
            ResolvedInterval? lightTrain = lightTrainIntervals.TryGetValue(item, out ResolvedInterval? lt) ? lt : null;
            ResolvedInterval? run = runIntervals.TryGetValue(item, out ResolvedInterval? rd) ? rd : null;

            item.ActiveLightTrain = lightTrain != null;
            item.ActiveRun = run != null;
            item.ActivationNote = BuildNote(lightTrain, run);
        }

        progress?.Report(new OperationProgress { Phase = "判定区间", Percent = 100, Detail = "完成" });

        return new SearchWorkflowResult
        {
            Search = search,
            Index = index,
            Resolver = resolver,
            LightTrainIntervals = lightTrainIntervals,
            RunIntervals = runIntervals
        };
    }

    /// <summary>生成一行日志的区间判定说明（含降级原因）。</summary>
    public static string BuildNote(ResolvedInterval? lightTrain, ResolvedInterval? run)
    {
        if (lightTrain == null && run == null)
        {
            return "不处于 LightTrain / Run 区间内，右键提取菜单置灰";
        }

        var parts = new List<string>(2);
        if (lightTrain != null)
        {
            parts.Add("LightTrain 区间 "
                + $"{lightTrain.StartTimestamp:HH:mm:ss.fff} → {lightTrain.EndTimestamp:HH:mm:ss.fff}"
                + (lightTrain.Degraded ? $"（降级：{lightTrain.Note}）" : "（闭合正常）"));
        }

        if (run != null)
        {
            parts.Add($"Run 区间 run_id={run.RunId} "
                + $"{run.StartTimestamp:HH:mm:ss.fff} → {run.EndTimestamp:HH:mm:ss.fff}"
                + (run.Degraded ? $"（降级：{run.Note}）" : "（闭合正常）"));
        }

        return string.Join("；", parts);
    }
}
