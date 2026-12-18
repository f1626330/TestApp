namespace PMI.LokiBackfillTool.Api.Services;

using PMI.LokiBackfillTool.Api.Abstractions;

/// <summary>
/// 无头运行（独立后端服务、CI 冒烟）时的选择器实现：不弹窗，直接返回 null，
/// 前端通过 <see cref="IsAvailable"/>=false 隐藏「浏览」按钮并提示手工输入路径。
/// </summary>
public sealed class HeadlessArchivePicker : IArchivePicker
{
    public bool IsAvailable => false;

    public Task<string?> PickArchiveAsync(string? initialDirectory, CancellationToken cancellationToken = default)
        => Task.FromResult<string?>(null);
}
