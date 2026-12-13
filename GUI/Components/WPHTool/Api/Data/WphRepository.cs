using Dapper;
using Npgsql;
using PMI.WPHTool.Api.Models;
using PMI.WPHTool.Api.Services;

namespace PMI.WPHTool.Api.Data;

/// <summary>
/// 等价 com.wph.tool.dao.WphSpanMapper（MyBatis-Plus default 方法）的 Dapper 实现。
///
/// <p>表结构与 Java 侧实体注解一致：wph_span(id,name,trace_id,span_id,parent_span_id,
/// start_time,end_time,attributes,span_enum,sub_name)，无原生 SQL、无 XML Mapper。
///
/// <p>时间字段统一按「GMT+8 本地挂钟时间」读成 Kind=Unspecified 的 DateTime：
/// PostgreSQL 的 timestamptz 由 Npgsql 返回 Kind=Utc，这里换算到 +8；
/// timestamp without time zone 由 Npgsql 返回 Kind=Unspecified，直接沿用。
/// 这样与 Java 用 java.util.Date + JVM 时区 GMT+8 的展示结果一致。
/// </summary>
public class WphRepository
{
    private const string Columns = """
        id AS "Id",
        name AS "Name",
        trace_id AS "TraceId",
        span_id AS "SpanId",
        parent_span_id AS "ParentSpanId",
        start_time AS "StartTime",
        end_time AS "EndTime",
        attributes AS "Attributes",
        span_enum AS "SpanEnum",
        sub_name AS "SubName"
        """;

    private readonly MachineConfigService _machines;
    private readonly ILogger<WphRepository> _logger;

    public WphRepository(MachineConfigService machines, ILogger<WphRepository> logger)
    {
        _machines = machines;
        _logger = logger;
    }

    // ------------------------------------------------------------------ 查询

    /// <summary>等价 selectAllSpans：全表查询，无 WHERE。</summary>
    public async Task<List<WphSpan>> SelectAllSpansAsync(CancellationToken ct = default)
    {
        const string sql = $"SELECT {Columns} FROM wph_span";
        return await QueryAsync(sql, null, ct);
    }

    /// <summary>等价 selectByTraceId：trace_id 精确匹配。</summary>
    public async Task<List<WphSpan>> SelectByTraceIdAsync(string? traceId, CancellationToken ct = default)
    {
        if (traceId == null)
        {
            return new List<WphSpan>();
        }
        const string sql = $"SELECT {Columns} FROM wph_span WHERE trace_id = @traceId";
        return await QueryAsync(sql, new { traceId }, ct);
    }

    /// <summary>等价 selectByTraceIdOrderByStartTimeAsc。</summary>
    public async Task<List<WphSpan>> SelectByTraceIdOrderByStartTimeAscAsync(string? traceId, CancellationToken ct = default)
    {
        if (traceId == null)
        {
            return new List<WphSpan>();
        }
        const string sql = $"SELECT {Columns} FROM wph_span WHERE trace_id = @traceId ORDER BY start_time ASC";
        return await QueryAsync(sql, new { traceId }, ct);
    }

    /// <summary>等价 selectByParentSpanId。</summary>
    public async Task<List<WphSpan>> SelectByParentSpanIdAsync(string? parentSpanId, CancellationToken ct = default)
    {
        const string sql = $"SELECT {Columns} FROM wph_span WHERE parent_span_id = @parentSpanId";
        return await QueryAsync(sql, new { parentSpanId }, ct);
    }

    /// <summary>
    /// 等价 selectRootByNameInAndStartTimeBetween：只有 name IN + start_time BETWEEN 两个条件。
    /// Java 侧 parent/root 过滤条件被注释，未生效，这里保持一致（因此不一定返回根节点）。
    /// </summary>
    public async Task<List<WphSpan>> SelectRootByNameInAndStartTimeBetweenAsync(
        IReadOnlyCollection<string>? names, DateTime? startTime, DateTime? endTime, CancellationToken ct = default)
    {
        if (names == null || names.Count == 0)
        {
            return new List<WphSpan>();
        }
        if (startTime == null || endTime == null)
        {
            // MyBatis-Plus between(column, null, null) 生成 start_time BETWEEN NULL AND NULL，恒不命中
            return new List<WphSpan>();
        }
        var sql = $"SELECT {Columns} FROM wph_span WHERE name = ANY(@names) AND start_time BETWEEN @startTime AND @endTime";
        return await QueryAsync(sql, new { names = names.ToArray(), startTime, endTime }, ct);
    }

    /// <summary>
    /// 等价 selectNextWaferInspectSpan：先取当前 trace 内最早一条 wafer_inspect，
    /// 再取全表 start_time 大于它、同样名为 wafer_inspect 的最早一条（即下一片）。
    /// </summary>
    public async Task<WphSpan?> SelectNextWaferInspectSpanAsync(string? traceId, CancellationToken ct = default)
    {
        if (traceId == null)
        {
            return null;
        }
        const string currentSql = $"""
            SELECT {Columns} FROM wph_span
            WHERE name = @name AND trace_id = @traceId
            ORDER BY start_time ASC
            LIMIT 1
            """;
        const string nextSql = $"""
            SELECT {Columns} FROM wph_span
            WHERE name = @name AND start_time > @currentStart
            ORDER BY start_time ASC
            LIMIT 1
            """;
        var name = SpanNames.WaferInspect;
        var current = (await QueryAsync(currentSql, new { name, traceId }, ct)).FirstOrDefault();
        if (current?.StartTime == null)
        {
            return null;
        }
        return (await QueryAsync(nextSql, new { name, currentStart = current.StartTime }, ct)).FirstOrDefault();
    }

    /// <summary>等价 lambdaQuery().likeRight(traceId).orderByAsc(id)：trace_id LIKE 'prefix%'。</summary>
    public async Task<List<WphSpan>> ListSpansByTraceIdPrefixAsync(string? traceId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(traceId))
        {
            return new List<WphSpan>();
        }
        const string sql = $"SELECT {Columns} FROM wph_span WHERE trace_id LIKE @prefix ORDER BY id ASC";
        return await QueryAsync(sql, new { prefix = traceId.Trim() + "%" }, ct);
    }

    // ------------------------------------------------------------------ 写入

    /// <summary>等价 deleteByStartTimeBefore：start_time &lt; cutoff。</summary>
    public async Task<int> DeleteByStartTimeBeforeAsync(DateTime? cutoffDate, CancellationToken ct = default)
    {
        if (cutoffDate == null)
        {
            return 0;
        }
        const string sql = "DELETE FROM wph_span WHERE start_time < @cutoffDate";
        return await ExecuteAsync(sql, new { cutoffDate }, ct);
    }

    /// <summary>等价 deleteByAttributesContaining：attributes LIKE '%keyword%'，不带 trace 限定。</summary>
    public async Task<int> DeleteByAttributesContainingAsync(string? keyword, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(keyword))
        {
            return 0;
        }
        const string sql = "DELETE FROM wph_span WHERE attributes LIKE @pattern";
        return await ExecuteAsync(sql, new { pattern = "%" + keyword + "%" }, ct);
    }

    // ------------------------------------------------------------------ 底层执行

    private async Task<List<WphSpan>> QueryAsync(string sql, object? param, CancellationToken ct)
    {
        await using var conn = await _machines.OpenConnectionAsync(ct);
        var rows = await conn.QueryAsync<WphSpan>(new CommandDefinition(sql, param, cancellationToken: ct));
        var list = rows.AsList();
        foreach (var span in list)
        {
            span.StartTime = Normalize(span.StartTime);
            span.EndTime = Normalize(span.EndTime);
        }
        return list;
    }

    private async Task<int> ExecuteAsync(string sql, object? param, CancellationToken ct)
    {
        await using var conn = await _machines.OpenConnectionAsync(ct);
        return await conn.ExecuteAsync(new CommandDefinition(sql, param, cancellationToken: ct));
    }

    /// <summary>timestamptz（Kind=Utc）换算为 GMT+8 挂钟时间；timestamp（Unspecified）原样返回。</summary>
    private static DateTime? Normalize(DateTime? value)
    {
        if (value == null)
        {
            return null;
        }
        var dt = value.Value;
        if (dt.Kind == DateTimeKind.Utc)
        {
            return DateTime.SpecifyKind(dt.AddHours(8), DateTimeKind.Unspecified);
        }
        if (dt.Kind == DateTimeKind.Local)
        {
            return DateTime.SpecifyKind(dt, DateTimeKind.Unspecified);
        }
        return dt;
    }
}
