namespace PMI.WPHTool.Api.Configuration;

/// <summary>
/// 等价 Spring 的 wph.* 配置段（application.yml）。
/// </summary>
public class WphOptions
{
    public const string SectionName = "Wph";

    /// <summary>默认机台 key（等价 wph.datasource.default-machine）。</summary>
    public string? DefaultMachine { get; set; }

    /// <summary>是否打印 SQL（仅用于排障）。</summary>
    public bool ShowSql { get; set; }

    /// <summary>机台连接池参数（等价 wph.datasource.*）。</summary>
    public WphDataSourceOptions Datasource { get; set; } = new();

    /// <summary>trace 相关开关（等价 wph.trace.*）。</summary>
    public WphTraceOptions Trace { get; set; } = new();

    /// <summary>页面功能开关（等价 wph.features.*），通过 /api/config/features 下发给前端。</summary>
    public WphFeatureOptions Features { get; set; } = new();
}

/// <summary>
/// wph-settings.json 顶层的 DataSource 节点：机台数据源清单。
///
/// <p>该节点取代了原先独立的 config/wph-machines.json，是机台清单的唯一来源与持久化位置；
/// 运行期的增删改由 <see cref="WphSettingsStore"/> 定点写回同一份 wph-settings.json。
/// 顶层独立成节（而不是塞进 Wph 下）是为了让"业务数据"与"Options 配置"边界清晰。
/// </summary>
public class MachineDataSourceOptions
{
    public const string SectionName = "DataSource";

    /// <summary>当前使用的机台 key。</summary>
    public string? CurrentMachine { get; set; }

    /// <summary>机台列表。</summary>
    public List<MachineConfig> Machines { get; set; } = new();
}

public class WphDataSourceOptions
{
    public int MaximumPoolSize { get; set; } = 6;
    public int MinimumIdle { get; set; } = 1;
    public long ConnectionTimeoutMs { get; set; } = 10000;
    public long IdleTimeoutMs { get; set; } = 60000;
    public int ProbeTimeoutSeconds { get; set; } = 3;
    public long ProbeInitialDelayMs { get; set; } = 5000;
    public long ProbeIntervalMs { get; set; } = 60000;
}

public class WphTraceOptions
{
    /// <summary>
    /// 等价 wph.trace.clean-getinfo-attributes，默认 false。
    /// 开启后 /api/spans/trace/{traceId} 会执行表级删除：attributes LIKE '%getInfo%'。
    /// </summary>
    public bool CleanGetInfoAttributes { get; set; }
}

/// <summary>
/// 前端功能开关（等价 wph.features.*）。由后端配置统一下发，取代原 WebContent/js/wph-config.js。
/// </summary>
public class WphFeatureOptions
{
    /// <summary>
    /// 时间线视图按钮是否显示（等价 wph.features.timeline）。
    /// 默认 true，保持原 wph-config.js 的既有行为；显式配置 false 即隐藏按钮。
    /// </summary>
    public bool Timeline { get; set; } = true;
}

/// <summary>
/// 等价 com.wph.tool.config.ds.MachineConfig（字段顺序与 Java 保持一致）。
/// </summary>
public class MachineConfig
{
    public string? Key { get; set; }
    public string? Name { get; set; }
    public string? Host { get; set; }
    public string Port { get; set; } = "5432";
    public string DbName { get; set; } = "bfi200";
    public string Username { get; set; } = "postgres";
    public string? Password { get; set; }
    public string? Remark { get; set; }
    public string Status { get; set; } = "unknown";
    public string? LastTestAt { get; set; }

    /// <summary>等价 MachineConfig#jdbcUrl()，仅用于展示与日志（不参与 .NET 实际连接）。</summary>
    public string JdbcUrl()
    {
        return $"jdbc:postgresql://{Host}:{Port}/{DbName}?currentSchema=public&ApplicationName=wphTool";
    }

    public MachineConfig Copy()
    {
        return new MachineConfig
        {
            Key = Key,
            Name = Name,
            Host = Host,
            Port = Port,
            DbName = DbName,
            Username = Username,
            Password = Password,
            Remark = Remark,
            Status = Status,
            LastTestAt = LastTestAt
        };
    }

    /// <summary>对外输出用：密码不回显。</summary>
    public MachineConfig Masked()
    {
        var c = Copy();
        c.Password = null;
        return c;
    }
}

/// <summary>等价 MachineConfigService.ProbeResult。</summary>
public class ProbeResult
{
    public bool Ok { get; set; }
    public string? Message { get; set; }
    public long ElapsedMs { get; set; }
}
