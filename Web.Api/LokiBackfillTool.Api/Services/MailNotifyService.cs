using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Mail;
using System.Text;
using PMI.LokiBackfillTool.Api.Models;

namespace PMI.LokiBackfillTool.Api.Services;

/// <summary>
/// 补采完成后的邮件提醒：
/// 1) 只在「成功推送条数 &gt; 0」且配置 enableMailNotify=true 时调用（由调用方判断）；
/// 2) 使用 System.Net.Mail.SmtpClient，支持 SSL 与 15 秒超时；
/// 3) 任何异常都在本服务内部吞掉并转成 MailSendResult，绝不向 UI 线程抛出，
///    保证邮件是旁路动作，不影响补采主流程；
/// 4) 密码只从 settings.json 读取，日志 / 状态栏 / 邮件正文一律不出现明文，
///    只输出「已配置 / 未配置」。
/// </summary>
public static class MailNotifyService
{
    /// <summary>SMTP 超时（毫秒），需求约定的 15 秒。</summary>
    public const int TimeoutMilliseconds = 15000;

    private const string DefaultSubjectPrefix = "[现场日志回传]";

    /// <summary>
    /// 检查配置是否足以发信，返回不可发送的原因（可发送时返回空串）。
    /// 只描述缺失项，不输出任何凭据内容。
    /// </summary>
    public static string DescribeBlockingReason(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        if (!settings.EnableMailNotify)
        {
            return "配置 enableMailNotify=false，未启用邮件提醒";
        }

        if (settings.SmtpHost.Trim().Length == 0)
        {
            return "未配置 smtpHost";
        }

        if (settings.MailFrom.Trim().Length == 0)
        {
            return "未配置 mailFrom";
        }

        if (settings.MailTo.Trim().Length == 0)
        {
            return "未配置 mailTo";
        }

        return string.Empty;
    }

    /// <summary>
    /// 状态栏 / 追溯日志用的一行式配置描述（脱敏）。
    /// 例：邮件提醒：已启用 · 127.0.0.1:2525（SSL 否）· 收件 jc1805@pmish-tech.com · 密码未配置
    /// </summary>
    public static string DescribeConfiguration(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        string passwordState = settings.MailPasswordConfigured ? "密码已配置" : "密码未配置";

        if (!settings.EnableMailNotify)
        {
            return "邮件提醒：未启用（settings.json enableMailNotify=false）";
        }

        string host = settings.SmtpHost.Trim();
        string endpoint = host.Length == 0
            ? "smtpHost 未配置"
            : host + ":" + settings.SmtpPort.ToString(CultureInfo.InvariantCulture)
              + "（SSL " + (settings.SmtpUseSsl ? "是" : "否") + "）";

        string to = settings.MailTo.Trim().Length == 0 ? "收件人未配置" : "收件 " + settings.MailTo.Trim();

        return "邮件提醒：已启用 · " + endpoint + " · " + to + " · " + passwordState;
    }

    /// <summary>按需求约定拼装主题：[现场日志回传] PXW/BFI-200XT-2 推送 N 条。</summary>
    public static string BuildSubject(AppSettings settings, MailSummaryContext context)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(context);

        string prefix = string.IsNullOrWhiteSpace(settings.MailSubjectPrefix)
            ? DefaultSubjectPrefix
            : settings.MailSubjectPrefix.Trim();

        return prefix + " " + context.ArchiveName;
    }

    /// <summary>
    /// 纯文本汇总正文：首行给出压缩包可直接访问的共享目录地址与 Loki 地址，
    /// 随后是站点、设备、压缩包、文件数、可推送条数、成功推送条数、
    /// 未推送条数、开始 / 结束时间、耗时、追溯日志绝对路径。
    /// </summary>
    public static string BuildBody(AppSettings settings, MailSummaryContext context)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(context);

        var sb = new StringBuilder();
        sb.AppendLine();

        // 首屏只放两条用户要用的地址：压缩包所在共享位置 + Loki 查询地址。
        // 共享上传失败 / 未启用时，不给误导性地址，改为说明状态。
        if (context.ShareAccessPath.Length > 0)
        {
            // 以 / 开头说明没能映射成共享地址（仍是容器内路径），必须标明，避免收件人误以为可直接打开。
            bool insideContainer = context.ShareAccessPath.StartsWith('/');
            sb.AppendLine(insideContainer
                ? "文件已上传至（容器内路径，共享地址未配置）: " + context.ShareAccessPath
                : "文件已上传至: " + context.ShareAccessPath);
        }
        else if (context.ShareStatus.Length > 0)
        {
            sb.AppendLine("文件共享上传: " + context.ShareStatus);
        }

        sb.AppendLine("完成日志采集至: " + Safe(settings.LokiUrl, "-"));
        sb.AppendLine();
        sb.AppendLine("站点 / 设备 ID：" + Safe(context.Site, "-") + " / " + Safe(context.EquipmentId, "-"));
        sb.AppendLine("压缩包名称：" + Safe(context.ArchiveName, "-"));
        sb.AppendLine("涉及文件数：" + context.FileCount.ToString(CultureInfo.InvariantCulture) + " 个（参与补采）");
        sb.AppendLine("可推送条数：" + context.PushableEntries.ToString(CultureInfo.InvariantCulture) + " 条");
        sb.AppendLine("成功推送条数：" + context.PushedEntries.ToString(CultureInfo.InvariantCulture) + " 条");
        sb.AppendLine("未推送条数：" + context.UnpushedLines.ToString(CultureInfo.InvariantCulture) + " 行");
        if (context.FailedBatches > 0)
        {
            sb.AppendLine("失败批次：" + context.FailedBatches.ToString(CultureInfo.InvariantCulture) + " 批");
        }

        sb.AppendLine("耗时：" + FormatDuration(context.Elapsed) + $" {context.StartedAt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)} - {context.FinishedAt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)}");
        sb.AppendLine("最终结果：" + Safe(context.Outcome, "-"));
        sb.AppendLine("追溯日志：" + Safe(context.TraceLogPath, "-"));
        sb.AppendLine();
        sb.AppendLine("说明：未推送行指空行与合并续行，其正文已并入上一条 entry，不构成数据丢失。");
        sb.AppendLine("（本邮件由 LogBackfillService 自动发送，请勿直接回复。）");
        return sb.ToString();
    }

    /// <summary>
    /// 发送汇总邮件。内部捕获全部异常，返回结构化结果；
    /// 调用方可用 Task.Run 包装以避免阻塞 UI 线程。
    /// </summary>
    public static MailSendResult Send(AppSettings settings, MailSummaryContext context)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(context);

        var result = new MailSendResult
        {
            SmtpEndpoint = settings.SmtpHost.Trim() + ":"
                           + settings.SmtpPort.ToString(CultureInfo.InvariantCulture)
                           + "（SSL " + (settings.SmtpUseSsl ? "是" : "否") + "）",
            From = settings.MailFrom.Trim(),
            To = settings.MailTo.Trim()
        };

        string blocking = DescribeBlockingReason(settings);
        if (blocking.Length > 0)
        {
            result.Skipped = true;
            result.Status = "未发送";
            result.Message = blocking;
            return result;
        }

        var watch = Stopwatch.StartNew();
        try
        {
            string subject = BuildSubject(settings, context);
            result.Subject = subject;

            using var message = new MailMessage
            {
                From = new MailAddress(settings.MailFrom.Trim()),
                Subject = subject,
                SubjectEncoding = Encoding.UTF8,
                Body = BuildBody(settings, context),
                BodyEncoding = Encoding.UTF8,
                IsBodyHtml = false
            };

            foreach (string recipient in SplitRecipients(settings.MailTo))
            {
                message.To.Add(new MailAddress(recipient));
            }

            if (message.To.Count == 0)
            {
                result.Skipped = true;
                result.Status = "未发送";
                result.Message = "mailTo 中没有可解析的邮箱地址";
                return result;
            }

            using var client = new SmtpClient(settings.SmtpHost.Trim(), settings.SmtpPort)
            {
                DeliveryMethod = SmtpDeliveryMethod.Network,
                EnableSsl = settings.SmtpUseSsl,
                Timeout = TimeoutMilliseconds,
                UseDefaultCredentials = false
            };

            // 用户与密码都非空才做 SMTP 认证；密码只在此处出现，不写日志。
            if (settings.SmtpUser.Trim().Length > 0 && settings.SmtpPassword.Length > 0)
            {
                client.Credentials = new NetworkCredential(settings.SmtpUser.Trim(), settings.SmtpPassword);
            }

            client.Send(message);

            watch.Stop();
            result.Success = true;
            result.Status = "已发送";
            result.Message = "SMTP 已接受（" + result.SmtpEndpoint + "）";
            result.ElapsedMilliseconds = watch.Elapsed.TotalMilliseconds;
            return result;
        }
        catch (Exception ex)
        {
            watch.Stop();
            result.Success = false;
            result.Status = "失败";
            result.Message = Sanitize(ex, settings);
            result.ElapsedMilliseconds = watch.Elapsed.TotalMilliseconds;
            return result;
        }
    }

    /// <summary>
    /// 把邮件结果追加到本次追溯日志（补采主日志已落盘，此处只追加「邮件通知」段）。
    /// 追加失败不影响主流程，返回追加是否成功。
    /// </summary>
    public static bool AppendToTraceLog(string logPath, MailSendResult result, string subjectOverride = "")
    {
        if (string.IsNullOrWhiteSpace(logPath) || result is null)
        {
            return false;
        }

        try
        {
            var sb = new StringBuilder();
            sb.AppendLine();
            sb.AppendLine("-- 邮件通知 --");
            sb.AppendLine("状态：" + (result.Success ? "已发送" : (result.Skipped ? "未发送" : "失败")));
            if (!result.Success)
            {
                sb.AppendLine("原因：" + Show(result.Message));
            }

            string subject = result.Subject.Length > 0 ? result.Subject : subjectOverride;
            sb.AppendLine("SMTP：" + Show(result.SmtpEndpoint));
            sb.AppendLine("发件人：" + Show(result.From) + "  收件人：" + Show(result.To));
            sb.AppendLine("主题：" + Show(subject));
            sb.AppendLine("耗时：" + result.ElapsedMilliseconds.ToString("F0", CultureInfo.InvariantCulture) + " ms");
            sb.AppendLine("说明：密码仅从 settings.json 读取，日志与界面不回显明文。");

            File.AppendAllText(logPath, sb.ToString(), new UTF8Encoding(false));
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static IEnumerable<string> SplitRecipients(string? raw)
    {
        var list = new List<string>();
        foreach (string part in (raw ?? string.Empty).Split(new[] { ';', ',', ' ', '\t', '\r', '\n' },
                     StringSplitOptions.RemoveEmptyEntries))
        {
            string value = part.Trim();
            if (value.Length > 0 && value.Contains('@', StringComparison.Ordinal))
            {
                list.Add(value);
            }
        }

        return list;
    }

    /// <summary>异常文本脱敏：一旦异常信息里出现真实密码，替换为固定占位。</summary>
    private static string Sanitize(Exception ex, AppSettings settings)
    {
        string text = ex.GetType().Name + "：" + (ex.Message ?? string.Empty);
        if (settings.SmtpPassword.Length > 0)
        {
            text = text.Replace(settings.SmtpPassword, "***", StringComparison.Ordinal);
        }

        return text.Replace("\r", " ").Replace("\n", " ").Trim();
    }

    private static string Safe(string? value, string fallback)
        => string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();

    private static string Show(string? value)
        => string.IsNullOrWhiteSpace(value) ? "-" : value.Trim();

    private static string FormatDuration(TimeSpan value)
        => (value.TotalSeconds).ToString("F2", CultureInfo.InvariantCulture) + " 秒";
}
