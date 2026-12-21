using System;
using System.Collections.Generic;

namespace PMI.LokiBackfillTool.Api.Models;

/// <summary>共享目录只读探测结果（用于人工排查与验证入口，不参与补采主流程）。</summary>
public sealed class ShareProbeResult
{
    /// <summary>根路径是否可列目录。</summary>
    public bool Ok { get; set; }

    /// <summary>被探测的根路径（来自配置）。</summary>
    public string RootPath { get; set; } = string.Empty;

    /// <summary>探测结论：可达 / 不可达原因（网络 / 权限 / 路径不存在）。</summary>
    public string Message { get; set; } = string.Empty;

    /// <summary>根路径下的子目录名（可达时的只读列目录结果）。</summary>
    public List<string> SubDirectories { get; } = new List<string>();

    /// <summary>探测耗时（毫秒）。</summary>
    public double ElapsedMilliseconds { get; set; }
}

/// <summary>
/// 一次共享目录上传（复制）的结果：不抛出异常，失败原因只写追溯日志与状态栏，绝不阻断补采主流程。
/// </summary>
public sealed class ShareUploadResult
{
    /// <summary>是否已成功复制并通过校验。</summary>
    public bool Success { get; set; }

    /// <summary>是否属于未上传（未启用 / 同名跳过）。</summary>
    public bool Skipped { get; set; }

    /// <summary>状态短语：已上传 / 未上传 / 失败。</summary>
    public string Status { get; set; } = "未上传";

    /// <summary>失败或跳过原因（含异常类型，便于区分网络 / 权限 / 路径问题）。</summary>
    public string Message { get; set; } = string.Empty;

    /// <summary>共享根路径（配置值快照）。</summary>
    public string ShareRootPath { get; set; } = string.Empty;

    /// <summary>站点子目录的完整路径。</summary>
    public string TargetDirectory { get; set; } = string.Empty;

    /// <summary>源压缩包绝对路径。</summary>
    public string SourcePath { get; set; } = string.Empty;

    /// <summary>目标文件完整路径（Skip 且同名存在时为计划目标路径）。</summary>
    public string TargetPath { get; set; } = string.Empty;

    /// <summary>目标文件对应的对外访问地址（共享 UNC / http，由 shareAccessRoot 映射；无法映射时同 TargetPath）。</summary>
    public string AccessPath { get; set; } = string.Empty;

    /// <summary>源文件字节数。</summary>
    public long SourceBytes { get; set; }

    /// <summary>目标文件字节数（复制后实测）。</summary>
    public long TargetBytes { get; set; }

    /// <summary>源文件 SHA256（大写十六进制）。</summary>
    public string Sha256Source { get; set; } = string.Empty;

    /// <summary>目标文件 SHA256（大写十六进制）。</summary>
    public string Sha256Target { get; set; } = string.Empty;

    /// <summary>字节数与 SHA256 是否一致。</summary>
    public bool Sha256Match { get; set; }

    /// <summary>本次生效的覆盖策略：Skip / Overwrite / Rename。</summary>
    public string Policy { get; set; } = string.Empty;

    /// <summary>是否因同名而按策略改名（Rename 生效时为 true）。</summary>
    public bool Renamed { get; set; }

    /// <summary>是否发生了覆盖（Overwrite 且目标已存在）。</summary>
    public bool Overwritten { get; set; }

    /// <summary>是否本次新建了站点子目录。</summary>
    public bool DirectoryCreated { get; set; }

    /// <summary>复制耗时（毫秒）。</summary>
    public double ElapsedMilliseconds { get; set; }

    /// <summary>一行式描述，供状态栏与追溯日志复用。</summary>
    public string Describe()
    {
        if (Success)
        {
            string verb = Overwritten ? "已覆盖同名文件" : (Renamed ? "已上传（重名改名）" : "已上传");
            return verb + "（" + TargetPath + "，" + TargetBytes.ToString() + " 字节，SHA256 一致）";
        }

        return (Skipped ? "未上传：" : "失败：") + Message;
    }
}
