using Microsoft.AspNetCore.Mvc;
using PMI.WPHTool.Api.Common;
using PMI.WPHTool.Api.Configuration;
using PMI.WPHTool.Api.Services;

namespace PMI.WPHTool.Api.Controllers;

/// <summary>
/// 等价 com.wph.tool.controller.MachineConfigController：/api/config 下 6 个接口。
/// 错误统一包装为「xxx失败：原因」，与 Java 版文案一致。
/// </summary>
[ApiController]
[Route("api/config")]
public class MachineConfigController : ControllerBase
{
    private readonly MachineConfigService _machines;
    private readonly ILogger<MachineConfigController> _logger;

    public MachineConfigController(MachineConfigService machines, ILogger<MachineConfigController> logger)
    {
        _machines = machines;
        _logger = logger;
    }

    /// <summary>机台列表（密码脱敏）+ 当前机台。</summary>
    [HttpGet("machines")]
    public async Task<Result<Dictionary<string, object?>>> ListMachines()
    {
        try
        {
            // 首屏状态灯只拉一次本接口：状态未知/过期时先探活，保证返回即带真实 online/offline
            await _machines.EnsureProbedAsync();
            var machines = _machines.ListForApi();
            var current = _machines.GetCurrent();
            return Result.Ok(new Dictionary<string, object?>
            {
                ["current"] = current,
                ["machines"] = machines
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "查询机台列表失败");
            return Result.Error<Dictionary<string, object?>>(1, "查询机台列表失败：" + ex.Message);
        }
    }

    /// <summary>新增或更新机台配置（key 为空视为新增）。</summary>
    [HttpPost("machines")]
    public Result<MachineConfig> SaveMachine([FromBody] MachineConfig? config)
    {
        try
        {
            return Result.Ok(_machines.Save(config));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "保存机台配置失败");
            return Result.Error<MachineConfig>(1, "保存失败：" + ex.Message);
        }
    }

    /// <summary>删除机台配置（当前使用中的机台禁止删除）。</summary>
    [HttpDelete("machines/{key}")]
    public Result<object> RemoveMachine(string key)
    {
        try
        {
            _machines.Remove(key);
            return Result.Ok<object>(null);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "删除机台配置失败: {Key}", key);
            return Result.Error<object>(1, "删除失败：" + ex.Message);
        }
    }

    /// <summary>测试已保存的机台（临时连接 SELECT 1）。</summary>
    [HttpPost("machines/{key}/test")]
    public async Task<Result<Dictionary<string, object?>>> TestMachine(string key)
    {
        try
        {
            var probe = await _machines.TestAsync(key);
            var saved = _machines.GetByKey(key);
            return Result.Ok(new Dictionary<string, object?>
            {
                ["ok"] = probe.Ok,
                ["message"] = probe.Message,
                ["elapsedMs"] = probe.ElapsedMs,
                ["status"] = saved?.Status,
                ["lastTestAt"] = saved?.LastTestAt
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "测试机台失败: {Key}", key);
            return Result.Error<Dictionary<string, object?>>(1, "测试失败：" + ex.Message);
        }
    }

    /// <summary>测试草稿配置（不落库、不影响当前连接池）。</summary>
    [HttpPost("test")]
    public async Task<Result<Dictionary<string, object?>>> TestDraft([FromBody] MachineConfig? draft)
    {
        try
        {
            var probe = await _machines.ProbeDraftAsync(draft);
            return Result.Ok(new Dictionary<string, object?>
            {
                ["ok"] = probe.Ok,
                ["message"] = probe.Message,
                ["elapsedMs"] = probe.ElapsedMs
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "测试草稿机台配置失败");
            return Result.Error<Dictionary<string, object?>>(1, "测试失败：" + ex.Message);
        }
    }

    /// <summary>切换当前机台（先探活，成功后重建连接池并持久化）。</summary>
    [HttpPost("switch/{key}")]
    public async Task<Result<Dictionary<string, object?>>> SwitchMachine(string key)
    {
        try
        {
            return Result.Ok(await _machines.SwitchToAsync(key));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "切换机台失败: {Key}", key);
            return Result.Error<Dictionary<string, object?>>(1, "切换失败：" + ex.Message);
        }
    }
}
