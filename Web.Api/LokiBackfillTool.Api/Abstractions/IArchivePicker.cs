namespace PMI.LokiBackfillTool.Api.Abstractions;

/// <summary>
/// 压缩包选择器契约。
///
/// 后端类库是纯 net8.0 项目，不能直接弹出 Windows 文件对话框；
/// 由宿主（LokiBackfillTool 的 WPF 层）注入具体实现，未注入时使用无头实现并如实告知前端。
/// </summary>
public interface IArchivePicker
{
    /// <summary>当前宿主是否具备弹出选择对话框的能力。</summary>
    bool IsAvailable { get; }

    /// <summary>弹出文件选择对话框；用户取消或宿主不支持时返回 null。</summary>
    Task<string?> PickArchiveAsync(string? initialDirectory, CancellationToken cancellationToken = default);
}
