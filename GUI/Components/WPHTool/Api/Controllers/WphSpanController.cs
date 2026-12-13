using System.IO;
using System.Text;
using ClosedXML.Excel;
using Microsoft.AspNetCore.Mvc;
using PMI.WPHTool.Api.Common;
using PMI.WPHTool.Api.Models;
using PMI.WPHTool.Api.Services;

namespace PMI.WPHTool.Api.Controllers;

/// <summary>
/// 等价 com.wph.tool.controller.WphSpanController：/api/spans 下 8 个接口。
/// 参数名、返回外壳 {code,message,data} 与错误文案与 Java 版逐字对齐。
/// </summary>
[ApiController]
[Route("api/spans")]
public class WphSpanController : ControllerBase
{
    private const string ExcelContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    private readonly WphSpanService _wphSpanService;
    private readonly ILogger<WphSpanController> _logger;

    public WphSpanController(WphSpanService wphSpanService, ILogger<WphSpanController> logger)
    {
        _wphSpanService = wphSpanService;
        _logger = logger;
    }

    /// <summary>按时间区间查询待检父节点（根节点为 wafer_inspect / run_wafer）。</summary>
    [HttpGet("inspect-span")]
    public async Task<Result<ParentSpanPage>> GetInspectSpanIds([FromQuery] string? start, [FromQuery] string? end)
    {
        var list = await _wphSpanService.GetInspectSpanIdsAsync(start, end);
        return Result.Ok(BuildPage(list));
    }

    /// <summary>同等查询但仅保留 parentSpanId 含 _job_ 的记录。</summary>
    [HttpGet("job/inspect-span")]
    public async Task<Result<ParentSpanPage>> GetJobInspectSpanIds([FromQuery] string? start, [FromQuery] string? end)
    {
        var list = await _wphSpanService.GetInspectSpanIdsAsync(start, end);
        var filtered = list
            .Where(item => !string.IsNullOrWhiteSpace(item.ParentSpanId)
                           && item.ParentSpanId!.Contains("_job_", StringComparison.Ordinal))
            .ToList();
        return Result.Ok(BuildPage(filtered));
    }

    /// <summary>全表根节点（parentSpanId 为 null）及 childCount。</summary>
    [HttpGet("parent-ids")]
    public async Task<Result<ParentSpanPage>> GetAllParentSpanIds()
    {
        var list = await _wphSpanService.GetAllParentSpanIdsAsync();
        return Result.Ok(BuildPage(list));
    }

    /// <summary>完整 span 树。</summary>
    [HttpGet("trace/{traceId}")]
    public async Task<Result<TraceSpanResponse>> GetSpansByTraceId(string traceId)
    {
        var result = await _wphSpanService.GetSpansByTraceIdAsync(traceId);
        if (result.Spans == null || result.Spans.Count == 0)
        {
            return Result.Error<TraceSpanResponse>(1, "traceId 不存在");
        }
        return Result.Ok(result);
    }

    /// <summary>精简视图：白名单节点 + Test 分组 + 甘特数据。</summary>
    [HttpGet("trace/simple/{traceId}")]
    public async Task<Result<TraceSpanResponse>> GetSimpleSpansByTraceId(string traceId)
    {
        var result = await _wphSpanService.GetSimpleSpansByTraceIdAsync(traceId);
        if (result.Spans == null || result.Spans.Count == 0)
        {
            return Result.Error<TraceSpanResponse>(1, "traceId 不存在: " + traceId);
        }
        return Result.Ok(result);
    }

    /// <summary>甘特图数据（单节点跨度上限 120 分钟）。</summary>
    [HttpGet("timeline")]
    public async Task<Result<List<WphTimelineItem>>> GetTimeline([FromQuery] string? traceId)
    {
        if (string.IsNullOrWhiteSpace(traceId))
        {
            return Result.Error<List<WphTimelineItem>>(1, "traceId 不能为空");
        }
        var items = await _wphSpanService.GetTimelineByTraceIdAsync(traceId);
        return Result.Ok(items);
    }

    /// <summary>按父 spanId 查询直接子节点。</summary>
    [HttpGet("parent/{parentSpanId}")]
    public async Task<Result<List<WphSpan>>> GetSpansByParentId(string parentSpanId)
    {
        var spans = await _wphSpanService.GetSpansByParentIdAsync(parentSpanId);
        return Result.Ok(spans ?? new List<WphSpan>());
    }

    /// <summary>导出 trace 前缀匹配的全部 span 为 xlsx（无数据时返回 JSON 错误体）。</summary>
    [HttpGet("trace/export/{traceId}")]
    public async Task<IActionResult> ExportSpansByTraceId(string traceId)
    {
        if (string.IsNullOrWhiteSpace(traceId))
        {
            return JsonError("traceId 不能为空");
        }

        var rawId = traceId.Trim();
        var idx = rawId.IndexOf('_');
        var tracePrefix = idx >= 0 ? rawId.Substring(0, idx) : rawId;

        var spans = await _wphSpanService.ListSpansByTraceIdPrefixAsync(tracePrefix);
        if (spans == null || spans.Count == 0)
        {
            _logger.LogWarning("导出失败，traceId 无 wph_span 数据: {RawId}", rawId);
            return JsonError("traceId 无 wph_span 数据: " + rawId);
        }

        var fileName = "wph_span_" + rawId + ".xlsx";
        var encoded = Uri.EscapeDataString(fileName).Replace("+", "%20");
        Response.Headers["Content-Disposition"] =
            "attachment; filename=\"" + encoded + "\"; filename*=UTF-8''" + encoded;

        var bytes = BuildExcel(spans);
        return File(bytes, ExcelContentType);
    }

    // ------------------------------------------------------------------ 内部

    private static ParentSpanPage BuildPage(List<ParentSpanInfo> list)
    {
        var stats = new ParentSpanStats
        {
            TotalParents = list.Count,
            TotalSpans = list.Count + list.Sum(item => item.ChildCount > 0 ? item.ChildCount : 0)
        };

        var startTimes = list.Where(item => item.StartTime != null).Select(item => item.StartTime!.Value).ToList();
        if (startTimes.Count > 0)
        {
            stats.ActualStartTime = startTimes.Min();
            stats.ActualEndTime = startTimes.Max();
        }

        return new ParentSpanPage(list, stats);
    }

    /// <summary>等价 EasyExcel 导出的列顺序与单元格上限。</summary>
    private static byte[] BuildExcel(List<WphSpan> spans)
    {
        var headers = new[]
        {
            "id", "trace_id", "span_id", "parent_span_id", "name", "sub_name", "span_enum", "start_time", "end_time", "attributes"
        };

        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add("wph_span");

        for (var i = 0; i < headers.Length; i++)
        {
            var cell = sheet.Cell(1, i + 1);
            cell.Value = headers[i];
            cell.Style.Font.Bold = true;
        }

        var rowIndex = 2;
        foreach (var span in spans)
        {
            sheet.Cell(rowIndex, 1).Value = span.Id ?? 0L;
            sheet.Cell(rowIndex, 2).Value = span.TraceId ?? string.Empty;
            sheet.Cell(rowIndex, 3).Value = span.SpanId ?? string.Empty;
            sheet.Cell(rowIndex, 4).Value = span.ParentSpanId ?? string.Empty;
            sheet.Cell(rowIndex, 5).Value = span.Name ?? string.Empty;
            sheet.Cell(rowIndex, 6).Value = span.SubName ?? string.Empty;
            sheet.Cell(rowIndex, 7).Value = span.SpanEnum ?? string.Empty;
            sheet.Cell(rowIndex, 8).Value = TimeUtil.ToMsStr(span.StartTime) ?? string.Empty;
            sheet.Cell(rowIndex, 9).Value = TimeUtil.ToMsStr(span.EndTime) ?? string.Empty;
            sheet.Cell(rowIndex, 10).Value = WphSpanExcelRow.Limit(span.Attributes) ?? string.Empty;
            rowIndex++;
        }

        sheet.Columns().AdjustToContents(1, Math.Min(rowIndex, 200));

        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    /// <summary>等价控制器里手写的错误 JSON（前端按 content-type 判断是错误体而非文件）。</summary>
    private IActionResult JsonError(string message)
    {
        var builder = new StringBuilder();
        builder.Append("{\"code\":1,\"message\":\"");
        builder.Append(message.Replace("\\", "\\\\").Replace("\"", "\\\""));
        builder.Append("\",\"data\":null}");
        return Content(builder.ToString(), "application/json; charset=utf-8");
    }
}
