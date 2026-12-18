using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using PMI.LokiBackfillTool.Api.Models;

namespace PMI.LokiBackfillTool.Api.Services;

/// <summary>一次 HTTP 调用的结果（用于日志面板展示，不含 payload 全文）。</summary>
public sealed class LokiCallResult
{
    public string Url { get; init; } = string.Empty;

    public int StatusCode { get; init; }

    public string Body { get; init; } = string.Empty;

    public TimeSpan Elapsed { get; init; }

    public string? RetryAfter { get; init; }

    public bool IsSuccess => StatusCode >= 200 && StatusCode < 300;

    public string Error { get; init; } = string.Empty;
}

/// <summary>query_range 校验结果。</summary>
public sealed class LokiQueryResult
{
    public string Url { get; init; } = string.Empty;

    public int StatusCode { get; init; }

    public int StoredCount { get; init; }

    public int StreamCount { get; init; }

    public string Body { get; init; } = string.Empty;

    public string Error { get; init; } = string.Empty;

    public TimeSpan Elapsed { get; init; }

    /// <summary>本次统计实际发出的 HTTP 请求次数（分片累加时为多片之和）。</summary>
    public int RequestCount { get; init; }

    /// <summary>是否存在已切到最小时间窗、仍触及单次返回上限的分片（此时计数为下限）。</summary>
    public bool Saturated { get; init; }

    public bool IsSuccess => StatusCode == 200 && string.IsNullOrEmpty(Error);
}

/// <summary>Loki HTTP 客户端：labels / push / query_range。</summary>
public sealed class LokiClient : IDisposable
{
    private readonly HttpClient _http;
    private readonly string _baseUrl;
    private readonly string _orgId;

    public LokiClient(string baseUrl, string orgId, TimeSpan timeout)
    {
        _baseUrl = NormalizeBaseUrl(baseUrl);
        _orgId = (orgId ?? string.Empty).Trim();
        _http = new HttpClient(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All })
        {
            Timeout = timeout <= TimeSpan.Zero ? TimeSpan.FromSeconds(100) : timeout
        };
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
    }

    public static string NormalizeBaseUrl(string? baseUrl)
    {
        string value = (baseUrl ?? string.Empty).Trim();
        if (value.Length == 0)
        {
            throw new ArgumentException("Loki 推送地址不能为空");
        }

        if (!value.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            && !value.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            value = "http://" + value;
        }

        return value.TrimEnd('/');
    }

    public string BaseUrl => _baseUrl;

    private HttpRequestMessage CreateRequest(HttpMethod method, string url)
    {
        var request = new HttpRequestMessage(method, url);
        if (_orgId.Length > 0)
        {
            request.Headers.TryAddWithoutValidation("X-Scope-OrgID", _orgId);
        }

        return request;
    }

    /// <summary>GET /loki/api/v1/labels，用于验证地址与租户。</summary>
    public async Task<LokiCallResult> GetLabelsAsync(CancellationToken token)
    {
        string url = _baseUrl + "/loki/api/v1/labels";
        var sw = Stopwatch.StartNew();
        try
        {
            using HttpRequestMessage request = CreateRequest(HttpMethod.Get, url);
            using HttpResponseMessage response = await _http
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token)
                .ConfigureAwait(false);
            string body = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
            sw.Stop();
            return new LokiCallResult
            {
                Url = url,
                StatusCode = (int)response.StatusCode,
                Body = Truncate(body, 4000),
                Elapsed = sw.Elapsed
            };
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            sw.Stop();
            return new LokiCallResult { Url = url, StatusCode = -1, Error = "请求超时", Elapsed = sw.Elapsed };
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new LokiCallResult { Url = url, StatusCode = -1, Error = ex.Message, Elapsed = sw.Elapsed };
        }
    }

    /// <summary>POST /loki/api/v1/push（payload 为已构建好的 JSON 字节）。</summary>
    public async Task<LokiCallResult> PushAsync(byte[] payload, CancellationToken token)
    {
        string url = _baseUrl + "/loki/api/v1/push";
        var sw = Stopwatch.StartNew();
        try
        {
            using HttpRequestMessage request = CreateRequest(HttpMethod.Post, url);
            var content = new ByteArrayContent(payload);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
            request.Content = content;

            using HttpResponseMessage response = await _http
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token)
                .ConfigureAwait(false);
            string body = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
            sw.Stop();

            string? retryAfter = null;
            if (response.Headers.TryGetValues("Retry-After", out IEnumerable<string>? values))
            {
                foreach (string value in values)
                {
                    retryAfter = value;
                    break;
                }
            }

            return new LokiCallResult
            {
                Url = url,
                StatusCode = (int)response.StatusCode,
                Body = Truncate(body, 4000),
                Elapsed = sw.Elapsed,
                RetryAfter = retryAfter
            };
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            sw.Stop();
            return new LokiCallResult { Url = url, StatusCode = -1, Error = "请求超时", Elapsed = sw.Elapsed };
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new LokiCallResult { Url = url, StatusCode = -1, Error = ex.Message, Elapsed = sw.Elapsed };
        }
    }

    /// <summary>GET /loki/api/v1/query_range，统计落在窗口内的日志条数与流数量。</summary>
    public async Task<LokiQueryResult> QueryRangeAsync(
        string logQlSelector,
        long startNs,
        long endNs,
        int limit,
        CancellationToken token)
    {
        var builder = new StringBuilder();
        builder.Append(_baseUrl).Append("/loki/api/v1/query_range");
        builder.Append("?query=").Append(Uri.EscapeDataString(logQlSelector));
        builder.Append("&start=").Append(startNs.ToString(System.Globalization.CultureInfo.InvariantCulture));
        builder.Append("&end=").Append(endNs.ToString(System.Globalization.CultureInfo.InvariantCulture));
        builder.Append("&limit=").Append(limit.ToString(System.Globalization.CultureInfo.InvariantCulture));
        builder.Append("&direction=forward");
        string url = builder.ToString();

        var sw = Stopwatch.StartNew();
        try
        {
            using HttpRequestMessage request = CreateRequest(HttpMethod.Get, url);
            using HttpResponseMessage response = await _http
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token)
                .ConfigureAwait(false);
            string body = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
            sw.Stop();

            if ((int)response.StatusCode != 200)
            {
                return new LokiQueryResult
                {
                    Url = url,
                    StatusCode = (int)response.StatusCode,
                    Body = Truncate(body, 4000),
                    Error = DescribeQueryFailure((int)response.StatusCode, body),
                    Elapsed = sw.Elapsed
                };
            }

            (int count, int streams) = CountStreams(body);
            return new LokiQueryResult
            {
                Url = url,
                StatusCode = 200,
                StoredCount = count,
                StreamCount = streams,
                Body = Truncate(body, 2000),
                Elapsed = sw.Elapsed
            };
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            sw.Stop();
            return new LokiQueryResult { Url = url, StatusCode = -1, Error = "查询超时", Elapsed = sw.Elapsed };
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new LokiQueryResult { Url = url, StatusCode = -1, Error = ex.Message, Elapsed = sw.Elapsed };
        }
    }

    /// <summary>Loki 单次 query_range 返回条数上限（max_entries_limit_per_query 默认 5000）。</summary>
    private const int MaxEntriesLimitPerQuery = 5000;

    /// <summary>
    /// 单次计数查询实际采用的每页条数上限。取较小值是为了让单个响应体远低于 Loki 侧 gRPC 的
    /// 10MB 上限（max_recv_msg_size），否则 limit 越大越容易触发 500 ResourceExhausted。
    /// </summary>
    private const int MaxCountPageEntries = 1000;

    /// <summary>分片查询的并发数。</summary>
    private const int MaxCountConcurrency = 8;

    /// <summary>分片统计的请求次数上限，防止时间窗切分失控。</summary>
    private const int MaxCountSlices = 512;

    /// <summary>可继续切分的最小时间窗跨度（1 毫秒）。</summary>
    private const long MinSliceSpanNs = 1_000_000L;

    /// <summary>
    /// 统计选择器在 [startNs, endNs) 内的日志条数。
    /// 单次 query_range 同时受 limit（默认 5000）、max_query_length（默认 721 小时）与响应体积
    /// （gRPC 10MB）三重限制，任一限制命中都会让"一次查全量"必然失败；这里按层把命中的时间窗
    /// 对半切开并分别统计再累加，使超过单次返回上限的条目数也能得到真实计数。
    /// </summary>
    public async Task<LokiQueryResult> CountEntriesAsync(
        string logQlSelector,
        long startNs,
        long endNs,
        int limit,
        CancellationToken token)
    {
        int pageLimit = limit <= 0 ? MaxCountPageEntries : Math.Min(limit, MaxCountPageEntries);
        var total = Stopwatch.StartNew();
        var level = new List<(long Start, long End)> { (startNs, endNs) };

        long entries = 0;
        int streams = 0;
        int slices = 0;
        string firstUrl = string.Empty;
        bool saturated = false;

        while (level.Count > 0)
        {
            var next = new List<(long Start, long End)>();
            string failure = string.Empty;
            int failureStatus = 0;

            for (int offset = 0; offset < level.Count && failure.Length == 0; offset += MaxCountConcurrency)
            {
                token.ThrowIfCancellationRequested();
                if (slices + MaxCountConcurrency > MaxCountSlices)
                {
                    failure = "校验分片查询次数超过上限 "
                              + MaxCountSlices.ToString(System.Globalization.CultureInfo.InvariantCulture)
                              + "，请缩短校验时间窗";
                    failureStatus = -1;
                    break;
                }

                int take = Math.Min(MaxCountConcurrency, level.Count - offset);
                var tasks = new Task<LokiQueryResult>[take];
                for (int i = 0; i < take; i++)
                {
                    (long sliceStart, long sliceEnd) = level[offset + i];
                    tasks[i] = QueryRangeAsync(logQlSelector, sliceStart, sliceEnd, pageLimit, token);
                }

                LokiQueryResult[] results = await Task.WhenAll(tasks).ConfigureAwait(false);
                slices += take;

                for (int i = 0; i < results.Length; i++)
                {
                    (long sliceStart, long sliceEnd) = level[offset + i];
                    LokiQueryResult slice = results[i];
                    if (firstUrl.Length == 0)
                    {
                        firstUrl = slice.Url;
                    }

                    if (!slice.IsSuccess)
                    {
                        if (IsSplittableFailure(slice) && CanSplit(sliceStart, sliceEnd))
                        {
                            AddHalves(next, sliceStart, sliceEnd);
                            continue;
                        }

                        failure = slice.Error.Length > 0
                            ? slice.Error
                            : "HTTP " + slice.StatusCode.ToString(System.Globalization.CultureInfo.InvariantCulture);
                        failureStatus = slice.StatusCode;
                        break;
                    }

                    // 返回条数等于本次 limit，说明该时间窗可能还有条目没返回，继续对半切窗细分。
                    if (slice.StoredCount >= pageLimit)
                    {
                        if (CanSplit(sliceStart, sliceEnd))
                        {
                            AddHalves(next, sliceStart, sliceEnd);
                            continue;
                        }

                        saturated = true;
                    }

                    entries += slice.StoredCount;
                    streams += slice.StreamCount;
                }
            }

            if (failure.Length > 0)
            {
                total.Stop();
                return new LokiQueryResult
                {
                    Url = firstUrl,
                    StatusCode = failureStatus,
                    Error = failure,
                    Elapsed = total.Elapsed,
                    RequestCount = slices
                };
            }

            level = next;
        }

        total.Stop();
        return new LokiQueryResult
        {
            Url = firstUrl,
            StatusCode = 200,
            StoredCount = entries > int.MaxValue ? int.MaxValue : (int)entries,
            StreamCount = streams,
            Saturated = saturated,
            RequestCount = slices,
            Elapsed = total.Elapsed
        };
    }

    private static bool CanSplit(long startNs, long endNs)
    {
        return endNs - startNs > MinSliceSpanNs;
    }

    private static void AddHalves(List<(long Start, long End)> target, long startNs, long endNs)
    {
        long middle = startNs + ((endNs - startNs) / 2);
        if (middle <= startNs || middle >= endNs)
        {
            // 跨度小到无法二分时不再切分，交由调用方按饱和处理。
            return;
        }

        target.Add((startNs, middle));
        target.Add((middle, endNs));
    }

    /// <summary>区分"缩小时间窗即可恢复"的错误：窗口过长、单次条数超限、响应体超过 gRPC 上限。</summary>
    private static bool IsSplittableFailure(LokiQueryResult result)
    {
        if (result.StatusCode != 400 && result.StatusCode != 413 && result.StatusCode != 422 && result.StatusCode != 500)
        {
            return false;
        }

        string body = result.Body ?? string.Empty;
        return body.Contains("exceeds the limit", StringComparison.OrdinalIgnoreCase)
               || body.Contains("max entries limit per query", StringComparison.OrdinalIgnoreCase)
               || body.Contains("larger than max", StringComparison.OrdinalIgnoreCase)
               || body.Contains("exceeds limit", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>把非 200 响应整理成可诊断的错误串：保留状态码与 Loki 返回的原文错误。</summary>
    private static string DescribeQueryFailure(int statusCode, string? body)
    {
        string status = "HTTP " + statusCode.ToString(System.Globalization.CultureInfo.InvariantCulture);
        string detail = ExtractErrorText(body);
        return detail.Length > 0 ? status + " " + detail : status + " 查询失败";
    }

    private static string ExtractErrorText(string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return string.Empty;
        }

        string text = body.Trim();
        try
        {
            using JsonDocument document = JsonDocument.Parse(text);
            if (document.RootElement.ValueKind == JsonValueKind.Object)
            {
                foreach (string name in new[] { "error", "message" })
                {
                    if (document.RootElement.TryGetProperty(name, out JsonElement value)
                        && value.ValueKind == JsonValueKind.String)
                    {
                        string message = (value.GetString() ?? string.Empty).Trim();
                        if (message.Length > 0)
                        {
                            return Truncate(message, 300);
                        }
                    }
                }
            }
        }
        catch (JsonException)
        {
            // 非 JSON 错误体直接按原文截断返回。
        }

        return Truncate(text.Replace('\r', ' ').Replace('\n', ' '), 300);
    }

    private static (int Count, int Streams) CountStreams(string json)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            if (!document.RootElement.TryGetProperty("data", out JsonElement data)
                || !data.TryGetProperty("result", out JsonElement result)
                || result.ValueKind != JsonValueKind.Array)
            {
                return (0, 0);
            }

            int count = 0;
            int streams = 0;
            foreach (JsonElement stream in result.EnumerateArray())
            {
                streams++;
                if (stream.TryGetProperty("values", out JsonElement values) && values.ValueKind == JsonValueKind.Array)
                {
                    count += values.GetArrayLength();
                }
            }

            return (count, streams);
        }
        catch (JsonException)
        {
            return (0, 0);
        }
    }

    /// <summary>构建 LogQL 流选择器字符串标签匹配，正确处理反斜杠与引号转义。</summary>
    public static string BuildFilenameSelector(string fileName)
    {
        string escaped = (fileName ?? string.Empty)
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal);
        return "{filename=\"" + escaped + "\"}";
    }

    private static string Truncate(string? text, int max)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        string value = text.Trim();
        return value.Length <= max ? value : value.Substring(0, max) + "…（已截断）";
    }

    public static byte[] BuildPushPayload(
        IReadOnlyDictionary<string, string> streamLabels,
        IReadOnlyList<LogEntry> entries)
    {
        using var stream = new MemoryStream(entries.Count * 256);
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions
               {
                   Indented = false,
                   // 中文日志按原始 UTF-8 写入（不转义为 \uXXXX），显著降低单请求体积
                   Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
               }))
        {
            writer.WriteStartObject();
            writer.WritePropertyName("streams");
            writer.WriteStartArray();
            writer.WriteStartObject();

            writer.WritePropertyName("stream");
            writer.WriteStartObject();
            foreach (KeyValuePair<string, string> label in streamLabels)
            {
                writer.WriteString(label.Key, label.Value);
            }

            writer.WriteEndObject();

            writer.WritePropertyName("values");
            writer.WriteStartArray();
            foreach (LogEntry entry in entries)
            {
                writer.WriteStartArray();
                writer.WriteStringValue(entry.TimestampNsText);
                writer.WriteStringValue(entry.Line);
                writer.WriteEndArray();
            }

            writer.WriteEndArray();

            writer.WriteEndObject();
            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return stream.ToArray();
    }

    public void Dispose() => _http.Dispose();
}
