using System.IO;

namespace PMI.LokiBackfillTool.Api.Services;

/// <summary>
/// 补采任务编排服务：把原 MainWindow.xaml.cs 中的业务编排（解压扫描 → 二次确认 → 分批推送 →
/// 校验 → 清理解压目录 → 追溯日志 → 邮件/共享上传旁路）整体搬到后端，界面只负责展示与触发。
///
/// 约定：
///   · 单实例串行，同一时刻只允许一个补采任务（对应原 UI 的 _busy 互斥）；
///   · 扫描阶段绝不发送写请求，推送必须由前端二次确认后调用 Start；
///   · 日志写入内存环形缓冲，前端按 cursor 增量拉取（对应原 UI 的 2000 行裁剪）。
/// </summary>
public sealed class BackfillJobService
{
    private readonly LokiSettingsProvider _settingsProvider;
    private readonly ILogger<BackfillJobService> _logger;
    private readonly object _sync = new();
    private readonly List<JobLogLine> _lines = new();
    private readonly int _maxLogLines;

    private long _sequence;
    /// <summary>本次任务的 [完成] 汇总行是否已经写过；用于保证汇总行唯一且是最后一行。</summary>
    private bool _finalLineWritten;
    private CancellationTokenSource? _cts;
    private Task? _running;
    private readonly JobRuntime _job = new();

    // ───── 整体任务进度区间：推送 → 校验 → 追溯日志 → 邮件 → 共享上传，全部纳入进度条 ─────
    private const double PercentPushStart = 5d;
    private const double PercentPushEnd = 80d;
    private const double PercentVerifyEnd = 90d;
    private const double PercentTraceEnd = 93d;
    private const double PercentMailEnd = 97d;
    private const double PercentShareEnd = 99d;

    /// <summary>终态汇总行的固定标记：每个任务有且仅有一条，且总是最后一条普通日志。</summary>
    private const string FinalTag = "[完成]";

    public BackfillJobService(
        LokiSettingsProvider settingsProvider,
        IOptions<LokiApiOptions> options,
        ILogger<BackfillJobService> logger)
    {
        _settingsProvider = settingsProvider;
        _logger = logger;
        _maxLogLines = Math.Clamp(options.Value.MaxLogLines, 200, 20000);
    }

    /// <summary>当前任务是否处于运行中。</summary>
    public bool IsRunning
    {
        get
        {
            lock (_sync)
                return _job.State is BackfillJobState.Preparing or BackfillJobState.Pushing;
        }
    }

    /// <summary>取任务快照；cursor 之后的新日志随快照一并返回。</summary>
    public BackfillJobSnapshot GetSnapshot(long cursor = 0)
    {
        lock (_sync)
        {
            // cursor < 0：只取快照、不回放历史日志（页面首次加载传 -1，避免重放上一次任务的整段日志）。
            // 其余情况返回 Seq > cursor 的增量；cursor = 0 等价于全量，与增量语义一致。
            var lines = cursor < 0
                ? Array.Empty<JobLogLine>()
                : _lines.Where(line => line.Seq > cursor).ToArray();

            return new BackfillJobSnapshot
            {
                State = _job.State,
                StateText = DescribeState(_job.State),
                JobId = _job.JobId,
                ArchivePath = _job.ArchivePath,
                Site = _job.Site,
                EquipmentId = _job.EquipmentId,
                Percent = Math.Max(0, Math.Min(100, _job.Percent)),
                StatusText = _job.StatusText,
                PushedLines = _job.PushedLines,
                TotalLines = _job.TotalLines,
                TotalBatches = _job.TotalBatches,
                FailedBatches = _job.FailedBatches,
                Outcome = _job.Outcome,
                StartedAtText = FormatTime(_job.StartedAt),
                FinishedAtText = FormatTime(_job.FinishedAt),
                ConfirmationText = _job.ConfirmationText,
                ConfirmationDetail = _job.ConfirmationDetail,
                TraceLogPath = _job.TraceLogPath,
                MailStatus = _job.MailStatus,
                ShareStatus = _job.ShareStatus,
                Pipeline = BuildPipelineBrief(_job.Pipeline),
                Lines = lines,
                Cursor = _sequence,
            };
        }
    }

    /// <summary>
    /// ① 解压 + 扫描（不发送任何写请求），产出二次确认文案与批次统计。
    /// </summary>
    public async Task<BackfillJobSnapshot> PrepareAsync(PrepareJobCommand command, CancellationToken cancellationToken = default)
    {
        var archivePath = (command.ArchivePath ?? string.Empty).Trim();
        var site = (command.Site ?? string.Empty).Trim();
        var equipmentId = (command.EquipmentId ?? string.Empty).Trim();
        
        if (archivePath.Length == 0 || !File.Exists(archivePath) || !ArchiveExtractor.IsSupported(archivePath))
            throw new ArgumentException("请先选择有效的压缩包（zip / tar.gz / tgz / gz）", nameof(command));

        if (site.Length == 0)
            throw new ArgumentException("未提交：site 未设定，请先选择或手工输入", nameof(command));

        if (equipmentId.Length == 0)
            throw new ArgumentException("未提交：equipment_id 未设定，请先选择或手工输入", nameof(command));

        CancellationToken token;
        lock (_sync)
        {
            if (_job.State is BackfillJobState.Preparing or BackfillJobState.Pushing)
                throw new InvalidOperationException("已有补采任务正在执行，请先等待结束或取消");

            _cts?.Dispose();
            _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            token = _cts.Token;

            _job.Reset(Guid.NewGuid().ToString("N"), archivePath, site, equipmentId);
            _lines.Clear();
            _sequence = 0;
            _finalLineWritten = false;
        }

        AddLine("开始解析压缩包：" + archivePath, "[开始]");
        AddLine("目标 site / equipment_id：" + site + " / " + equipmentId, "[开始]");

        var settings = _settingsProvider.Current;
        try
        {
            var scanProgress = new Progress<string>(text => AddLine(text, "[扫描]"));
            var pipeline = await BackfillPipeline
                .PrepareAsync(archivePath, settings, site, equipmentId, scanProgress, token)
                .ConfigureAwait(false);

            foreach (var message in pipeline.Messages)
                AddLine(message, "[扫描]");

            lock (_sync)
            {
                _job.Pipeline = pipeline;
                _job.Percent = 0;

                if (pipeline.IncludedCount == 0)
                {
                    _job.State = BackfillJobState.Failed;
                    _job.Outcome = "失败";
                    _job.FinishedAt = DateTime.Now;
                    _job.StatusText = "压缩包内没有可补采的 .log 文件（" + pipeline.SummaryText + "）";
                }
                else
                {
                    _job.State = BackfillJobState.Prepared;
                    _job.TotalLines = pipeline.TotalEntries;
                    _job.TotalBatches = pipeline.TotalBatches;
                    _job.ConfirmationText = "将向 " + settings.LokiUrl + " 租户 " + settings.TenantId
                                            + " 真实写入 " + pipeline.TotalEntries + " 条日志，不可撤销";
                    _job.ConfirmationDetail = BuildConfirmationDetail(pipeline, settings, site, equipmentId);
                    _job.StatusText = "扫描完成，等待确认部署";
                }
            }

            if (_job.State == BackfillJobState.Prepared)
            {
                AddLine("扫描完成：" + _job.Pipeline!.SummaryText + "，等待确认部署", "[扫描]");
            }
            else
            {
                // 终态（无 .log 文件）：与推送收尾一致，只由后端给出唯一一条 [完成] 汇总行
                AddLine(_job.StatusText, FinalTag);
            }

            return GetSnapshot();
        }
        catch (OperationCanceledException)
        {
            lock (_sync)
            {
                _job.State = BackfillJobState.Canceled;
                _job.Outcome = "已取消";
                _job.FinishedAt = DateTime.Now;
                _job.Percent = 0;
                _job.StatusText = "已取消补采集（未向 Loki 写入任何数据）";
            }

            AddLine("已取消补采集（未向 Loki 写入任何数据）", "[取消]");
            AddLine(_job.StatusText, FinalTag);
            return GetSnapshot();
        }
        catch (Exception ex)
        {
            lock (_sync)
            {
                _job.State = BackfillJobState.Failed;
                _job.Outcome = "失败";
                _job.FinishedAt = DateTime.Now;
                _job.Percent = 0;
                _job.StatusText = "补采失败：" + ex.Message;
            }

            _logger.LogError(ex, "解压扫描阶段失败：{Archive}", archivePath);
            AddLine("补采失败：" + ex.Message, "[失败]");
            AddLine(_job.StatusText, FinalTag);
            return GetSnapshot();
        }
    }

    /// <summary>
    /// ② 二次确认后的真实推送：后台串行执行，接口立即返回，前端通过轮询获取进度与日志。
    /// </summary>
    public BackfillJobSnapshot Start(StartJobCommand command)
    {
        var jobId = (command.JobId ?? string.Empty).Trim();

        CancellationToken token;
        lock (_sync)
        {
            if (_job.State != BackfillJobState.Prepared || _job.Pipeline is null)
                throw new InvalidOperationException("当前没有可部署的扫描结果，请先解析压缩包");

            if (jobId.Length > 0 && !string.Equals(_job.JobId, jobId, StringComparison.Ordinal))
                throw new InvalidOperationException("任务标识不匹配，请重新解析压缩包后再部署");

            _cts ??= new CancellationTokenSource();
            token = _cts.Token;
            _job.State = BackfillJobState.Pushing;
            _job.StatusText = "正在推送…";
            _running = Task.Run(() => PushLoopAsync(token), CancellationToken.None);
        }

        AddLine("已确认部署，开始向 Loki 写入数据", "[确认]");
        return GetSnapshot();
    }

    /// <summary>取消当前任务（扫描中或推送中均有效）。</summary>
    public bool Cancel()
    {
        lock (_sync)
        {
            if (_cts is null || _cts.IsCancellationRequested)
                return false;

            if (_job.State is not (BackfillJobState.Preparing or BackfillJobState.Pushing))
                return false;

            _cts.Cancel();
            _job.StatusText = "正在取消…";
        }

        AddLine("正在取消…", "[取消]");
        return true;
    }

    /// <summary>等待后台推送结束（供测试或宿主退出时使用）。</summary>
    public Task WaitForIdleAsync()
    {
        lock (_sync)
            return _running ?? Task.CompletedTask;
    }

    /// <summary>启动期清理上次遗留的解压目录（等价 MainWindow.CleanupExtractLeftovers）。</summary>
    public ExtractCleanupResult CleanupExtractLeftovers()
    {
        var cleanup = ExtractCleanupService.CleanupLeftovers();
        if (cleanup.RefusalReason.Length > 0)
        {
            AddLine("跳过遗留解压目录清理：" + cleanup.RefusalReason, "[清理]");
            return cleanup;
        }

        if (cleanup.Existed)
            AddLine("已清理遗留解压目录：" + cleanup.ScopePath + " · 删除文件 " + cleanup.DeletedFiles + " 个", "[清理]");

        return cleanup;
    }

    /// <summary>手动触发一次残留解压目录清理。</summary>
    public ExtractCleanupResult CleanupExtract()
    {
        var cleanup = CleanupExtractLeftovers();
        return cleanup;
    }

    #region 推送实现

    private async Task PushLoopAsync(CancellationToken token)
    {
        var settings = _settingsProvider.Current;
        var notes = new List<string>();
        var failureReasons = new List<string>();
        var pushes = new List<TracePushDetail>();

        PipelineResult? pipeline;
        string archivePath;
        string site;
        string equipmentId;
        DateTime startedAt;

        lock (_sync)
        {
            pipeline = _job.Pipeline;
            archivePath = _job.ArchivePath;
            site = _job.Site;
            equipmentId = _job.EquipmentId;
            startedAt = _job.StartedAt ?? DateTime.Now;
        }

        long archiveBytes = 0;
        try
        {
            archiveBytes = new FileInfo(archivePath).Length;
        }
        catch (IOException)
        {
            archiveBytes = 0;
        }

        var outcome = "失败";
        var pushedLines = 0;
        var failedBatches = 0;
        var traceLogPath = string.Empty;
        var mailStatus = string.Empty;
        var shareStatus = string.Empty;

        try
        {
            if (pipeline is null)
                throw new InvalidOperationException("扫描结果已丢失，请重新解析压缩包");

            var result = await PushAllAsync(pipeline, settings, pushes, notes, failureReasons, token).ConfigureAwait(false);
            outcome = result.Outcome;
            pushedLines = result.PushedLines;
            failedBatches = result.FailedBatches;
        }
        catch (OperationCanceledException)
        {
            outcome = "已取消";
            failureReasons.Add("执行过程中被用户取消");
            AddLine("已取消补采集", "[取消]");
        }
        catch (Exception ex)
        {
            outcome = "失败";
            failureReasons.Add(ex.Message);
            _logger.LogError(ex, "推送阶段失败：{Archive}", archivePath);
            AddLine("补采失败：" + ex.Message, "[失败]");
        }
        finally
        {
            // ③ 清理解压目录
            await CleanupExtractDirectoryAsync(pipeline).ConfigureAwait(false);

            // ④ 追溯日志
            try
            {
                var trace = new TraceLogContext
                {
                    StartedAt = startedAt,
                    FinishedAt = DateTime.Now,
                    ArchivePath = archivePath,
                    ArchiveBytes = archiveBytes,
                    ExtractDirectory = pipeline?.ExtractDir ?? string.Empty,
                    Site = site,
                    EquipmentId = equipmentId,
                    FilenameLabelTemplate = settings.FilenameLabel,
                    LokiUrl = settings.LokiUrl,
                    TenantId = settings.TenantId,
                    ConfirmationText = _job.ConfirmationText,
                    ConfirmedEntries = pipeline?.TotalEntries ?? 0,
                    Outcome = outcome,
                    Pipeline = pipeline,
                };

                trace.Pushes.AddRange(pushes);
                trace.Notes.AddRange(notes);
                trace.FailureReasons.AddRange(failureReasons);

                traceLogPath = BackfillTraceLog.Write(trace);
                AddLine("追溯日志：" + traceLogPath, "[追溯]");
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "追溯日志写入失败");
                AddLine("追溯日志写入失败：" + ex.Message, "[追溯]");
            }

            // ⑤ 旁路共享目录上传（先于邮件执行：邮件需要给出压缩包在共享目录中的真实访问地址）
            string shareAccessPath = string.Empty;            if (settings.ShareUploadEnabled && pushedLines > 0)
            {
                SetPercent(PercentTraceEnd);
                lock (_sync)
                {
                    _job.StatusText = "[共享] 正在上传压缩包";
                }

                try
                {
                    var shareResult = ShareUploadService.Upload(settings, archivePath, site);
                    shareStatus = shareResult.Describe();
                    shareAccessPath = shareResult.AccessPath;
                    SetPercent(PercentShareEnd);
                    if (traceLogPath.Length > 0)
                        ShareUploadService.AppendToTraceLog(traceLogPath, shareResult);

                    AddLine("共享上传：" + shareStatus, "[共享]");
                }
                catch (Exception ex)
                {
                    shareStatus = "失败：" + ex.Message;
                    SetPercent(PercentShareEnd);
                    AddLine("共享上传失败：" + ex.Message, "[共享]");
                }
            }

            // ⑥ 旁路邮件通知（仅成功推送过条目时发送，失败不影响补采结果）
            if (settings.EnableMailNotify && pushedLines > 0)
            {
                SetPercent(PercentShareEnd);
                lock (_sync)
                {
                    _job.StatusText = "[邮件] 正在发送补采结果通知";
                }

                try
                {
                    var mailContext = new MailSummaryContext
                    {
                        Site = site,
                        EquipmentId = equipmentId,
                        ArchiveName = Path.GetFileName(archivePath),
                        FileCount = pipeline?.IncludedCount ?? 0,
                        PushableEntries = pipeline?.TotalEntries ?? 0,
                        PushedEntries = pushedLines,
                        UnpushedLines = pipeline?.TotalUnpushedLines ?? 0,
                        FailedBatches = failedBatches,
                        StartedAt = startedAt,
                        FinishedAt = DateTime.Now,
                        Outcome = outcome,
                        TraceLogPath = traceLogPath,
                        ShareAccessPath = shareAccessPath,
                        ShareStatus = shareStatus,
                    };

                    var mailResult = MailNotifyService.Send(settings, mailContext);
                    mailStatus = mailResult.Describe();
                    SetPercent(PercentMailEnd);
                    if (traceLogPath.Length > 0)
                        MailNotifyService.AppendToTraceLog(traceLogPath, mailResult);

                    AddLine("邮件通知：" + mailStatus, "[邮件]");
                }
                catch (Exception ex)
                {
                    mailStatus = "失败：" + ex.Message;
                    SetPercent(PercentMailEnd);
                    AddLine("邮件通知失败：" + ex.Message, "[邮件]");
                }
            }

            // ⑦ 收尾：状态机落定
            string statusText;
            lock (_sync)
            {
                _job.PushedLines = pushedLines;
                _job.FailedBatches = failedBatches;
                _job.Percent = 100;
                _job.Outcome = outcome;
                _job.FinishedAt = DateTime.Now;
                _job.TraceLogPath = traceLogPath;
                _job.MailStatus = mailStatus;
                _job.ShareStatus = shareStatus;
                _job.State = outcome switch
                {
                    "成功" => BackfillJobState.Succeeded,
                    "部分失败" => BackfillJobState.PartiallyFailed,
                    "已取消" => BackfillJobState.Canceled,
                    _ => BackfillJobState.Failed,
                };

                var summary = pipeline is null ? outcome : outcome + " · " + pipeline.SummaryText;
                if (traceLogPath.Length > 0)
                    summary += " · 追溯日志：" + traceLogPath;

                _job.StatusText = summary;
                statusText = summary;
            }

            // 终态汇总行先落定（保持 [完成] 唯一性与 status cursor 语义不变）
            AddLine(statusText, FinalTag);
        }
    }

    private async Task<(string Outcome, int PushedLines, int FailedBatches)> PushAllAsync(
        PipelineResult pipeline,
        AppSettings settings,
        List<TracePushDetail> pushes,
        List<string> notes,
        List<string> failureReasons,
        CancellationToken token)
    {
        var baseOptions = BackfillPipeline.CreatePushOptions(settings);
        var totalEntries = pipeline.TotalEntries;
        var pushedLines = 0;
        var failedBatches = 0;

        var progress = new Progress<PushProgress>(p =>
        {
            lock (_sync)
            {
                _job.Percent = PercentPushStart
                    + ((PercentPushEnd - PercentPushStart) * (p.Percent / 100d));
                _job.PushedLines = p.PushedLines;
                _job.TotalLines = p.TotalLines;
                _job.StatusText = p.Phase + " " + p.PushedLines + "/" + p.TotalLines + " 条";
            }
        });

        using var client = new LokiClient(settings.LokiUrl, settings.TenantId, baseOptions.Timeout);

        var includedItems = pipeline.IncludedItems;
        int includedCount = includedItems.Count;
        int verifyIndex = 0;
        SetPercent(PercentPushStart);

        foreach (var item in includedItems)
        {
            if (token.IsCancellationRequested)
            {
                failureReasons.Add("推送过程中被用户取消（已完成 " + pushedLines + " 条）");
                AddLine("推送被取消，已完成 " + pushedLines + " 条", "[取消]");
                break;
            }

            if (item.Scan is null)
                continue;

            AddLine("推送文件：" + item.DisplayName, "[推送]");

            var batches = BackfillRunner.BuildBatches(item.Scan.Entries, baseOptions);
            var itemOptions = new PushOptions
            {
                BaseUrl = baseOptions.BaseUrl,
                OrgId = baseOptions.OrgId,
                FileNameLabel = item.FileNameLabel,
                Labels = BackfillPipeline.BuildStreamLabels(item),
                MaxLinesPerRequest = baseOptions.MaxLinesPerRequest,
                MaxBytesPerRequest = baseOptions.MaxBytesPerRequest,
                MaxRetry = baseOptions.MaxRetry,
                Timeout = baseOptions.Timeout,
            };

            var runner = new BackfillRunner(client, _ => { });
            var summary = await runner
                .PushAsync(batches, BackfillPipeline.BuildStreamLabels(item), itemOptions, progress, token)
                .ConfigureAwait(false);

            pushes.Add(new TracePushDetail
            {
                FileName = item.DisplayName,
                AbsolutePath = item.FullPath,
                Summary = summary,
            });

            pushedLines += summary.PushedLines;
            failedBatches += summary.FailedBatches;

            item.ResultText = summary.FailedBatches == 0
                ? "补采成功 " + summary.PushedLines + " 条"
                : "部分失败：成功 " + summary.PushedLines + " 条 / 失败 " + summary.FailedBatches + " 批";

            AddLine(item.DisplayName + "：" + item.ResultText, "[推送]");

            foreach (var failure in summary.Failures)
            {
                var text = item.DisplayName + " 第 " + failure.BatchIndex + " 批失败：HTTP "
                           + failure.StatusCode + " " + failure.Message;
                notes.Add(text);
                AddLine(text, "[推送]");
            }

            if (settings.VerifyAfterPush)
            {
                // 校验阶段独占 PercentPushEnd ~ PercentVerifyEnd 区间，
                // 进度条不会在推送结束时就停在满格，[校验] 的真实耗时也会体现在进度上。
                double verifySpan = (PercentVerifyEnd - PercentPushEnd) / Math.Max(1, includedCount);
                double verifyProgressStart = PercentPushEnd + (verifySpan * verifyIndex);
                double verifyProgressEnd = verifyProgressStart + verifySpan;
                verifyIndex++;
                SetPercent(verifyProgressStart);
                lock (_sync)
                {
                    _job.StatusText = "[校验] " + item.DisplayName;
                }
                var verifyText = await VerifyItemAsync(
                        client, item, settings, verifyProgressStart, verifyProgressEnd)
                    .ConfigureAwait(false);
                SetPercent(verifyProgressEnd);
                notes.Add("[校验] " + item.DisplayName + "：" + verifyText);
                AddLine("[校验] " + item.DisplayName + "：" + verifyText, "[校验]");
            }
        }

        lock (_sync)
        {
            _job.Percent = Math.Max(_job.Percent, PercentPushEnd);
            _job.PushedLines = pushedLines;
        }

        if (failedBatches == 0 && pushedLines >= totalEntries)
            return ("成功", pushedLines, failedBatches);

        if (pushedLines > 0)
            return ("部分失败", pushedLines, failedBatches);

        failureReasons.Add("所有批次均失败（" + failedBatches + " 批）");
        return ("失败", pushedLines, failedBatches);
    }

    /// <summary>推送后用 filename label 反查 Loki，确认条目已落库。</summary>
    private void SetPercent(double percent)
    {
        lock (_sync)
        {
            _job.Percent = Math.Max(0d, Math.Min(100d, percent));
        }
    }

    /// <summary>
    /// 推送后校验：按本文件真实条目时间窗查询 Loki 已存条数。
    /// 刚写入的历史时间戳数据在 Loki 侧可能尚未对查询可见（ingester chunk 未落盘），
    /// 单次查询会返回 0 条，旧实现把它直接写成「差异 0/期望 条」形成误报，
    /// 因此这里在条数不足时按 3s / 6s / 12s 退避重试，并区分「未查到」与「真缺失」。
    /// </summary>
    private async Task<string> VerifyItemAsync(
        LokiClient client,
        InventoryItem item,
        AppSettings settings,
        double progressStart,
        double progressEnd)
    {
        var expected = item.Scan?.PushedEntryCount ?? 0;
        var selector = LokiClient.BuildFilenameSelector(item.FileNameLabel);

        // 旧实现用「当前时刻 -120 天 ~ +7 天」的宽窗口单次查询：既超出 Loki max_query_length
        // （默认 721 小时）被直接 400 拒绝，又会被单次 limit / 响应体积上限截断，超过 5000 条的
        // 文件必然查不全。这里改用本文件真实条目时间范围，并按时间分片累加计数。
        var (startNs, endNs) = BuildVerifyWindow(item);

        // 0 / 3s / 6s / 12s 四次尝试：写入后 Loki 需一点时间才让历史时间窗查询命中。
        int[] retryDelaysMs = { 0, 3000, 6000, 12000 };
        LokiQueryResult result = new() { StatusCode = -1, Error = "未执行查询" };
        int attempts = 0;
        for (int i = 0; i < retryDelaysMs.Length; i++)
        {
            if (retryDelaysMs[i] > 0)
            {
                await Task.Delay(retryDelaysMs[i], CancellationToken.None).ConfigureAwait(false);
            }

            result = await client
                .CountEntriesAsync(selector, startNs, endNs, settings.QueryLimit, CancellationToken.None)
                .ConfigureAwait(false);
            attempts++;

            double span = progressEnd - progressStart;
            SetPercent(progressStart + (span * attempts / retryDelaysMs.Length));

            if (!result.IsSuccess || result.StoredCount >= expected)
            {
                break;
            }
        }

        var elapsedMs = Math.Round(result.Elapsed.TotalMilliseconds)
            .ToString(System.Globalization.CultureInfo.InvariantCulture);
        var detail = "，分片查询 " + result.RequestCount + " 次，耗时 " + elapsedMs + " ms"
            + "，尝试 " + attempts + " 次";

        if (!result.IsSuccess)
        {
            var reason = result.Error.Length > 0
                ? result.Error
                : "HTTP " + result.StatusCode.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return "查询失败 " + reason + "（期望 " + expected + " 条" + detail + "）";
        }

        var suffix = (result.Saturated ? "（计数为下限）" : string.Empty) + detail;
        if (result.StoredCount >= expected)
        {
            return "通过 " + result.StoredCount + "/" + expected + " 条" + suffix;
        }

        int missing = expected - result.StoredCount;
        if (result.StoredCount <= 0)
        {
            // 一条都查不到，说明该时间窗数据尚未对查询可见，不能判定为数据缺失。
            return "未查到 0/" + expected + " 条（Loki 暂未返回该时间窗数据，多因写入尚未对查询可见，"
                + "不代表数据缺失，建议稍后重跑校验）" + suffix;
        }

        return "未通过 已查得 " + result.StoredCount + "/" + expected + " 条，缺失 " + missing + " 条" + suffix;
    }

    /// <summary>
    /// 校验查询的时间窗：取本文件已推送条目的真实时间范围，前后各留 1 分钟余量。
    /// 无条目时退化为近 29 天窗口（小于 Loki max_query_length 默认 721 小时），不再使用 120 天宽窗口。
    /// </summary>
    private static (long StartNs, long EndNs) BuildVerifyWindow(InventoryItem item)
    {
        const long marginNs = 60L * 1_000_000_000L;
        var entries = item.Scan?.Entries;
        if (entries is { Count: > 0 })
        {
            long minNs = entries[0].TimestampNs;
            long maxNs = minNs;
            foreach (var entry in entries)
            {
                if (entry.TimestampNs < minNs)
                {
                    minNs = entry.TimestampNs;
                }

                if (entry.TimestampNs > maxNs)
                {
                    maxNs = entry.TimestampNs;
                }
            }

            return (minNs - marginNs, maxNs + marginNs);
        }

        var now = DateTimeOffset.UtcNow;
        return (
            now.AddDays(-29).ToUnixTimeMilliseconds() * 1_000_000,
            now.AddHours(1).ToUnixTimeMilliseconds() * 1_000_000);
    }

    private async Task CleanupExtractDirectoryAsync(PipelineResult? pipeline)
    {
        var runDirectory = pipeline?.ExtractDir ?? string.Empty;
        if (runDirectory.Length == 0)
            return;

        await Task.Run(() =>
        {
            var cleanup = ExtractCleanupService.Cleanup(runDirectory);
            if (cleanup.RefusalReason.Length > 0)
            {
                AddLine("清理解压目录被拒绝：" + cleanup.RefusalReason, "[清理]");
                return;
            }

            if (!cleanup.Existed)
                return;

            AddLine(
                "已清理解压目录：" + cleanup.ScopePath
                + " · 删除文件 " + cleanup.DeletedFiles + " 个"
                + " · 释放 " + PipelineResult.FormatBytes(cleanup.FreedBytes),
                "[清理]");
        }).ConfigureAwait(false);
    }

    #endregion

    #region 辅助

    private void AddLine(string? text, string? tag = null)
    {
        if (string.IsNullOrWhiteSpace(text))
            return;

        lock (_sync)
        {
            // 不变量一：[完成] 汇总行每个任务只写一条，重复调用直接忽略
            if (tag == FinalTag)
            {
                if (_finalLineWritten)
                    return;
                _finalLineWritten = true;
            }
            // 不变量二：[完成] 是任务的最后一条普通日志。汇总行写完之后再产生的普通日志
            // （收尾竞态、异步清理等）一律丢弃，避免前端在完成行之后又冒出零散日志；
            else if (_finalLineWritten)
            {
                return;
            }

            foreach (var raw in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
            {
                var line = raw.TrimEnd();
                if (line.Length == 0)
                    continue;

                _sequence++;
                _lines.Add(new JobLogLine
                {
                    Seq = _sequence,
                    Time = DateTime.Now.ToString("HH:mm:ss"),
                    Tag = tag,
                    Text = line,
                });
            }

            var overflow = _lines.Count - _maxLogLines;
            if (overflow > 0)
                _lines.RemoveRange(0, overflow);
        }
    }

    private static string BuildConfirmationDetail(PipelineResult pipeline, AppSettings settings, string site, string equipmentId)
    {
        var newline = Environment.NewLine;
        return "压缩包：" + pipeline.ArchivePath + newline
               + "解压目录：" + pipeline.ExtractDir + newline
               + "site / equipment_id：" + site + " / " + equipmentId + newline
               + "参与文件：" + pipeline.IncludedCount + " 个（跳过 " + pipeline.SkippedCount + " 个）" + newline
               + "可推送条目：" + pipeline.TotalEntries + " 条"
               + " · 批次：" + pipeline.TotalBatches + " 批（" + PipelineResult.FormatBytes(pipeline.TotalBatchBytes) + "）" + newline
               + "未推送行：" + pipeline.TotalUnpushedLines + " 行（空行与合并续行不单独成条，正文已并入上一条，不丢失）";
    }

    private static PipelineBrief? BuildPipelineBrief(PipelineResult? pipeline)
    {
        if (pipeline is null)
            return null;

        var items = new List<PipelineItemBrief>();
        foreach (var item in pipeline.Items)
        {
            items.Add(new PipelineItemBrief
            {
                FileName = item.FileName,
                DisplayName = item.DisplayName,
                FullPath = item.FullPath,
                Bytes = item.Bytes,
                ResultText = item.ResultText,
            });
        }

        return new PipelineBrief
        {
            ArchivePath = pipeline.ArchivePath,
            ExtractDir = pipeline.ExtractDir,
            IncludedCount = pipeline.IncludedCount,
            SkippedCount = pipeline.SkippedCount,
            TotalEntries = pipeline.TotalEntries,
            TotalUnpushedLines = pipeline.TotalUnpushedLines,
            TotalBatches = pipeline.TotalBatches,
            TotalBatchBytes = pipeline.TotalBatchBytes,
            SummaryText = pipeline.SummaryText,
            Messages = pipeline.Messages.ToArray(),
            Items = items,
        };
    }

    private static string DescribeState(BackfillJobState state) => state switch
    {
        BackfillJobState.Idle => "空闲",
        BackfillJobState.Preparing => "扫描中",
        BackfillJobState.Prepared => "待确认",
        BackfillJobState.Pushing => "推送中",
        BackfillJobState.Succeeded => "成功",
        BackfillJobState.PartiallyFailed => "部分失败",
        BackfillJobState.Failed => "失败",
        BackfillJobState.Canceled => "已取消",
        _ => "未知",
    };

    private static string FormatTime(DateTime? value)
        => value.HasValue ? value.Value.ToString("yyyy-MM-dd HH:mm:ss") : string.Empty;

    /// <summary>任务运行期状态容器（等价原 MainWindow 的字段集合）。</summary>
    private sealed class JobRuntime
    {
        public string JobId { get; set; } = string.Empty;

        public BackfillJobState State { get; set; } = BackfillJobState.Idle;

        public string ArchivePath { get; set; } = string.Empty;

        /// <summary>用户提交的原始压缩包文件名（共享上传与邮件显示用，不含中转目录的时间戳后缀）。</summary>

        public string Site { get; set; } = string.Empty;

        public string EquipmentId { get; set; } = string.Empty;

        public double Percent { get; set; }

        public string StatusText { get; set; } = string.Empty;

        public int PushedLines { get; set; }

        public int TotalLines { get; set; }

        public int TotalBatches { get; set; }

        public int FailedBatches { get; set; }

        public string Outcome { get; set; } = string.Empty;

        public DateTime? StartedAt { get; set; }

        public DateTime? FinishedAt { get; set; }

        public string ConfirmationText { get; set; } = string.Empty;

        public string ConfirmationDetail { get; set; } = string.Empty;

        public string TraceLogPath { get; set; } = string.Empty;

        public string MailStatus { get; set; } = string.Empty;

        public string ShareStatus { get; set; } = string.Empty;

        public PipelineResult? Pipeline { get; set; }

        public void Reset(string jobId, string archivePath, string site, string equipmentId)
        {
            JobId = jobId;
            State = BackfillJobState.Preparing;
            ArchivePath = archivePath;
            Site = site;
            EquipmentId = equipmentId;
            Percent = 0;
            StatusText = "正在解压与扫描…";
            PushedLines = 0;
            TotalLines = 0;
            TotalBatches = 0;
            FailedBatches = 0;
            Outcome = string.Empty;
            StartedAt = DateTime.Now;
            FinishedAt = null;
            ConfirmationText = string.Empty;
            ConfirmationDetail = string.Empty;
            TraceLogPath = string.Empty;
            MailStatus = string.Empty;
            ShareStatus = string.Empty;
            Pipeline = null;
        }
    }

    #endregion
}
