using System.IO;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Encodings.Web;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;
using Npgsql;
using PMI.WPHTool.Api.Common;
using PMI.WPHTool.Api.Configuration;

namespace PMI.WPHTool.Api.Services;

/// <summary>
/// 等价 com.wph.tool.config.ds.MachineConfigService：机台数据源注册中心。
///
/// <p>负责连接池（NpgsqlDataSource）的创建/销毁、当前机台切换、探活与配置持久化。
/// 切换、保存、删除均加同一把锁（低频且必须互斥）；探活只覆盖状态字段，不影响路由。
/// 一台机台都没配置也属于合法状态：服务正常启动，查询时报「未配置机台数据源」。
/// </summary>
public class MachineConfigService
{
    /// <summary>等价 PlaceholderDataSource.MSG 的语义文案。</summary>
    public const string PlaceholderMessage = "当前未配置机台数据源，请先在【机台管理】中添加并切换机台";

    private static readonly JsonSerializerOptions PersistJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly ILogger<MachineConfigService> _logger;
    private readonly WphOptions _options;
    private readonly object _gate = new();

    private readonly Dictionary<string, MachineConfig> _registry = new(StringComparer.Ordinal);
    private readonly Dictionary<string, NpgsqlDataSource> _pools = new(StringComparer.Ordinal);

    private volatile string? _currentKey;

    /// <summary>最近一次探活完成时间（UTC ticks）。0 表示本次进程内还没探活过。</summary>
    private long _lastProbeTicks;

    /// <summary>探活启动锁 + 进行中的探活任务，保证同一时刻只跑一轮探活。</summary>
    private readonly object _probeStartGate = new();
    private Task? _inflightProbe;

    public MachineConfigService(IOptions<WphOptions> options, ILogger<MachineConfigService> logger)
    {
        _options = options.Value;
        _logger = logger;
    }

    public string? CurrentKey => _currentKey;

    // ------------------------------------------------------------------ 初始化

    public void Init()
    {
        LoadPersisted();

        if (_registry.Count == 0 && _options.Machines is { Count: > 0 })
        {
            foreach (var m in _options.Machines)
            {
                var c = m.Copy();
                if (IsBlank(c.Key))
                {
                    c.Key = GenKey(c.Name);
                }
                _registry[c.Key!] = c;
            }
        }

        if (_registry.Count == 0)
        {
            _currentKey = null;
            _logger.LogWarning("未配置任何机台数据源，服务以空配置启动；请在前端【机台管理】中添加机台");
            return;
        }

        var defKey = FirstNonBlank(_currentKey, _options.DefaultMachine, _registry.Keys.FirstOrDefault());
        if (defKey == null || !_registry.ContainsKey(defKey))
        {
            defKey = _registry.Keys.First();
        }
        Activate(defKey, false);
        _logger.LogInformation("机台数据源初始化完成，共 {Count} 台，当前使用 [{Key}] {Name}",
            _registry.Count, _currentKey, _registry[_currentKey!].Name);
    }

    // ------------------------------------------------------------------ 查询

    /// <summary>前端下拉/抽屉用：密码脱敏，按名称排序。</summary>
    public List<MachineConfig> ListForApi()
    {
        var list = _registry.Values.Select(m => m.Masked()).ToList();
        list.Sort((a, b) => string.CompareOrdinal(a.Name ?? string.Empty, b.Name ?? string.Empty));
        return list;
    }

    public MachineConfig? GetByKey(string key)
    {
        return _registry.TryGetValue(key, out var m) ? m : null;
    }

    public MachineConfig? GetCurrent()
    {
        if (IsBlank(_currentKey))
        {
            return null;
        }
        return _registry.TryGetValue(_currentKey!, out var m) ? m.Masked() : null;
    }

    // ------------------------------------------------------------------ 增改删

    /// <summary>新开机台或更新已有配置（key 为空视为新增）。</summary>
    public MachineConfig Save(MachineConfig? input)
    {
        if (input == null)
        {
            throw new ArgumentException("请求体不能为空");
        }
        Validate(input);

        lock (_gate)
        {
            var key = IsBlank(input.Key) ? GenKey(input.Name) : input.Key!.Trim();
            _registry.TryGetValue(key, out var old);

            var target = input.Copy();
            target.Key = key;

            if (old != null)
            {
                // 编辑时密码留空 = 不修改原密码
                if (IsBlank(target.Password))
                {
                    target.Password = old.Password;
                }
                target.Status = old.Status;
                target.LastTestAt = old.LastTestAt;
            }
            else
            {
                target.Status = "unknown";
                target.LastTestAt = null;
            }

            foreach (var other in _registry.Values)
            {
                if (other.Key != key && other.Name != null
                    && string.Equals(other.Name, target.Name, StringComparison.OrdinalIgnoreCase))
                {
                    throw new ArgumentException("机台名称已存在：" + target.Name);
                }
            }

            _registry[key] = target;

            // 已有连接池则重建，保证新连接参数生效
            ClosePool(key);
            if (IsBlank(_currentKey))
            {
                Activate(key, true);
                _logger.LogInformation("首台机台 [{Key}] 保存后自动设为当前数据源", key);
            }
            else if (key == _currentKey)
            {
                Activate(key, false);
            }
            SavePersisted();
            _logger.LogInformation("机台配置已保存 [{Key}] {Name} -> {Host}:{Port}", key, target.Name, target.Host, target.Port);
            return target.Masked();
        }
    }

    /// <summary>删除机台配置（当前使用中的不可删）。</summary>
    public void Remove(string key)
    {
        lock (_gate)
        {
            if (IsBlank(key) || !_registry.ContainsKey(key))
            {
                throw new ArgumentException("机台不存在：" + key);
            }
            if (key == _currentKey)
            {
                throw new InvalidOperationException("当前正在使用的数据源不可删除，请先切换到其它机台");
            }
            _registry.Remove(key);
            ClosePool(key);
            SavePersisted();
            _logger.LogInformation("机台配置已删除 [{Key}]", key);
        }
    }

    // ------------------------------------------------------------------ 测试 / 切换

    /// <summary>测试指定机台连通性，并把结果写回状态字段。</summary>
    public async Task<ProbeResult> TestAsync(string key)
    {
        var m = RequireConfig(key);
        var r = await ProbeAsync(m);
        ApplyProbeResult(m, r);
        return r;
    }

    /// <summary>测试一份还没保存的配置，不落库、不改状态；编辑态密码留空时沿用已保存的密码。</summary>
    public async Task<ProbeResult> ProbeDraftAsync(MachineConfig? draft)
    {
        if (draft == null)
        {
            throw new ArgumentException("请求体不能为空");
        }
        var m = draft.Copy();
        Validate(m);
        if (IsBlank(m.Password) && !IsBlank(m.Key))
        {
            var exist = GetByKey(m.Key!);
            if (exist != null)
            {
                m.Password = exist.Password;
            }
        }
        return await ProbeAsync(m);
    }

    /// <summary>切换当前数据源：先探活，成功才切。</summary>
    public async Task<Dictionary<string, object?>> SwitchToAsync(string key)
    {
        var m = RequireConfig(key);
        var r = await ProbeAsync(m);
        ApplyProbeResult(m, r);
        if (!r.Ok)
        {
            throw new InvalidOperationException("连接失败：" + r.Message);
        }

        lock (_gate)
        {
            Activate(key, true);
        }
        _logger.LogInformation("数据源已切换到 [{Key}] {Name} ({Elapsed}ms)", key, m.Name, r.ElapsedMs);

        return new Dictionary<string, object?>
        {
            ["currentKey"] = key,
            ["name"] = m.Name,
            ["host"] = m.Host,
            ["port"] = m.Port,
            ["dbName"] = m.DbName,
            ["elapsedMs"] = r.ElapsedMs
        };
    }

    /// <summary>定时探活，供下拉的状态灯使用。</summary>
    public async Task ProbeAllAsync()
    {
        List<MachineConfig> snapshot;
        lock (_gate)
        {
            snapshot = _registry.Values.ToList();
        }
        foreach (var m in snapshot)
        {
            try
            {
                ApplyProbeResult(m, await ProbeAsync(m));
            }
            catch (Exception e)
            {
                _logger.LogDebug("机台 {Key} 探活异常: {Message}", m.Key, e.Message);
            }
        }

        Interlocked.Exchange(ref _lastProbeTicks, DateTime.UtcNow.Ticks);
    }

    /// <summary>
    /// 保证接口返回前状态字段已是真实探活结果：状态未知或已过期时先跑一轮探活。
    ///
    /// <p>首屏「数据源连接灯」只拉一次 /api/config/machines，而后台定时探活有 initialDelay，
    /// 页面加载通常早于首轮探活，导致状态一直是 unknown（灰灯）。此方法在接口侧补齐，
    /// 让响应体直接带回 online/offline。并发调用共享同一轮探活；超出等待上限时先返回现有状态，
    /// 后台探活仍会完成并回写，不影响后续手动测试。
    /// </summary>
    public async Task<bool> EnsureProbedAsync(int waitTimeoutMs = 5000)
    {
        if (_registry.Count == 0)
        {
            return true;
        }
        if (IsProbeFresh())
        {
            return true;
        }

        Task probe;
        lock (_probeStartGate)
        {
            _inflightProbe ??= RunProbeAllAsync();
            probe = _inflightProbe;
        }

        var timeout = waitTimeoutMs > 0 ? waitTimeoutMs : 5000;
        var finished = await Task.WhenAny(probe, Task.Delay(timeout)).ConfigureAwait(false);
        if (!ReferenceEquals(finished, probe))
        {
            _logger.LogDebug("等待探活完成超时({Timeout}ms)，本次先返回现有状态", timeout);
            return false;
        }
        await probe.ConfigureAwait(false);
        return true;
    }

    private async Task RunProbeAllAsync()
    {
        try
        {
            await ProbeAllAsync().ConfigureAwait(false);
        }
        catch (Exception e)
        {
            _logger.LogDebug("探活任务异常: {Message}", e.Message);
        }
        finally
        {
            lock (_probeStartGate)
            {
                _inflightProbe = null;
            }
        }
    }

    /// <summary>状态是否新鲜：所有机台都有明确状态，且最近一轮探活在探活间隔内。</summary>
    private bool IsProbeFresh()
    {
        var last = Interlocked.Read(ref _lastProbeTicks);
        if (last == 0)
        {
            return false;
        }
        var ttl = Math.Max(1000, _options.Datasource.ProbeIntervalMs);
        if ((DateTime.UtcNow - new DateTime(last, DateTimeKind.Utc)).TotalMilliseconds >= ttl)
        {
            return false;
        }
        lock (_gate)
        {
            foreach (var m in _registry.Values)
            {
                if (IsBlank(m.Status) || string.Equals(m.Status, "unknown", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }
        }
        return true;
    }

    // ------------------------------------------------------------------ 连接获取

    /// <summary>按当前机台打开一个连接；未配置机台时抛 InvalidOperationException。</summary>
    public async Task<NpgsqlConnection> OpenConnectionAsync(CancellationToken cancellationToken = default)
    {
        var key = _currentKey;
        NpgsqlDataSource? ds = null;
        if (!IsBlank(key))
        {
            _pools.TryGetValue(key!, out ds);
        }
        if (ds == null)
        {
            throw new InvalidOperationException(PlaceholderMessage);
        }
        var conn = ds.CreateConnection();
        await conn.OpenAsync(cancellationToken);
        return conn;
    }

    // ------------------------------------------------------------------ 内部实现

    private void Activate(string key, bool persist)
    {
        var m = RequireConfig(key);
        if (!_pools.TryGetValue(key, out var ds))
        {
            ds = CreateDataSource(m);
            _pools[key] = ds;
            _logger.LogInformation("创建连接池 [{Key}] {Url}", key, m.JdbcUrl());
        }
        _currentKey = key;
        if (persist)
        {
            SavePersisted();
        }
    }

    private NpgsqlDataSource CreateDataSource(MachineConfig m)
    {
        var builder = new NpgsqlDataSourceBuilder(BuildConnectionString(m, false));
        return builder.Build();
    }

    private void ClosePool(string key)
    {
        if (_pools.Remove(key, out var ds))
        {
            try
            {
                ds.Dispose();
            }
            catch (Exception e)
            {
                _logger.LogWarning("关闭连接池 [{Key}] 失败: {Message}", key, e.Message);
            }
        }
    }

    /// <summary>等价 MachineConfig#jdbcUrl() 的连接语义（PG 驱动参数）。</summary>
    private string BuildConnectionString(MachineConfig m, bool probe)
    {
        var ds = _options.Datasource;
        var builder = new NpgsqlConnectionStringBuilder
        {
            Host = string.IsNullOrWhiteSpace(m.Host) ? "127.0.0.1" : m.Host!.Trim(),
            Port = int.TryParse(m.Port, out var p) ? p : 5432,
            Database = m.DbName,
            Username = m.Username,
            Password = m.Password,
            ApplicationName = "wphTool",
            SearchPath = "public",
            Pooling = true,
            MaxPoolSize = Math.Max(1, ds.MaximumPoolSize),
            MinPoolSize = Math.Max(0, ds.MinimumIdle),
            Timeout = probe
                ? Math.Max(1, ds.ProbeTimeoutSeconds)
                : (int)Math.Max(1, ds.ConnectionTimeoutMs / 1000),
            CommandTimeout = 300,
            ConnectionIdleLifetime = (int)Math.Max(10, ds.IdleTimeoutMs / 1000)
        };
        return builder.ConnectionString;
    }

    private async Task<ProbeResult> ProbeAsync(MachineConfig m)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var timeout = TimeSpan.FromSeconds(Math.Max(1, _options.Datasource.ProbeTimeoutSeconds) + 2);
            await using var conn = new NpgsqlConnection(BuildConnectionString(m, true));
            await conn.OpenAsync().WaitAsync(timeout);
            await using var cmd = new NpgsqlCommand("SELECT 1", conn);
            await cmd.ExecuteScalarAsync().WaitAsync(timeout);
            return new ProbeResult { Ok = true, Message = "连接成功", ElapsedMs = sw.ElapsedMilliseconds };
        }
        catch (Exception e)
        {
            return new ProbeResult { Ok = false, Message = Readable(e), ElapsedMs = sw.ElapsedMilliseconds };
        }
    }

    private static void ApplyProbeResult(MachineConfig m, ProbeResult r)
    {
        m.Status = r.Ok ? "online" : "offline";
        m.LastTestAt = DateTime.Now.ToString("MM-dd HH:mm");
    }

    private static string Readable(Exception e)
    {
        var msg = e.Message;
        if (string.IsNullOrEmpty(msg))
        {
            return e.GetType().Name;
        }
        return msg.Length > 180 ? msg.Substring(0, 180) + "..." : msg;
    }

    private MachineConfig RequireConfig(string? key)
    {
        if (!IsBlank(key) && _registry.TryGetValue(key!, out var m))
        {
            return m;
        }
        throw new ArgumentException("机台不存在：" + key);
    }

    private void Validate(MachineConfig m)
    {
        if (IsBlank(m.Name))
        {
            throw new ArgumentException("机台名称不能为空");
        }
        if (m.Name!.Trim().Length > 32)
        {
            throw new ArgumentException("机台名称不超过 32 个字符");
        }
        if (IsBlank(m.Host))
        {
            throw new ArgumentException("数据库地址不能为空");
        }
        if (!System.Text.RegularExpressions.Regex.IsMatch(m.Host!.Trim(), "^[A-Za-z0-9._-]+$"))
        {
            throw new ArgumentException("数据库地址只能包含字母、数字、点、下划线和短横线");
        }
        var port = (m.Port ?? string.Empty).Trim();
        if (!System.Text.RegularExpressions.Regex.IsMatch(port, "^\\d{1,5}$"))
        {
            throw new ArgumentException("端口必须是 1-65535 的数字");
        }
        var portValue = int.Parse(port);
        if (portValue < 1 || portValue > 65535)
        {
            throw new ArgumentException("端口必须是 1-65535 的数字");
        }
        m.Port = port;
        if (IsBlank(m.DbName))
        {
            throw new ArgumentException("数据库名不能为空");
        }
        if (IsBlank(m.Username))
        {
            throw new ArgumentException("数据库用户名不能为空");
        }
        m.Name = m.Name.Trim();
        m.Host = m.Host.Trim();
        m.DbName = m.DbName.Trim();
        m.Username = m.Username!.Trim();
    }

    private string GenKey(string? source)
    {
        var baseKey = source == null
            ? "machine"
            : System.Text.RegularExpressions.Regex.Replace(source.ToLowerInvariant(), "[^a-z0-9]+", "");
        if (baseKey.Length == 0)
        {
            baseKey = "machine";
        }
        var key = baseKey;
        var i = 2;
        while (_registry.ContainsKey(key))
        {
            key = baseKey + i++;
        }
        return key;
    }

    // ------------------------------------------------------------------ 持久化

    private string ConfigPath()
    {
        var cfg = string.IsNullOrWhiteSpace(_options.ConfigFile) ? "config/wph-machines.json" : _options.ConfigFile;
        return Path.IsPathRooted(cfg) ? cfg : Path.Combine(AppContext.BaseDirectory, cfg);
    }

    private void LoadPersisted()
    {
        var path = ConfigPath();
        if (!File.Exists(path))
        {
            _logger.LogInformation("未找到机台配置文件 {Path}，使用 appsettings.json 中的初始配置", path);
            return;
        }
        try
        {
            var model = JsonSerializer.Deserialize<PersistModel>(File.ReadAllText(path), PersistJsonOptions);
            if (model?.Machines != null)
            {
                foreach (var m in model.Machines)
                {
                    if (!IsBlank(m.Key))
                    {
                        _registry[m.Key!] = m;
                    }
                }
            }
            _currentKey = model?.CurrentMachine;
            _logger.LogInformation("已从 {Path} 载入 {Count} 台机台配置", path, _registry.Count);
        }
        catch (Exception e)
        {
            _logger.LogWarning("机台配置文件解析失败({Path})，使用 appsettings.json 中的初始配置: {Message}", path, e.Message);
            _registry.Clear();
        }
    }

    private void SavePersisted()
    {
        var path = ConfigPath();
        try
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }
            var model = new PersistModel
            {
                CurrentMachine = _currentKey,
                Machines = _registry.Values.ToList()
            };
            File.WriteAllText(path, JsonSerializer.Serialize(model, PersistJsonOptions));
        }
        catch (Exception e)
        {
            _logger.LogWarning("机台配置持久化失败({Path}): {Message}", path, e.Message);
        }
    }

    private static bool IsBlank(string? s)
    {
        return string.IsNullOrWhiteSpace(s);
    }

    private static string? FirstNonBlank(params string?[] values)
    {
        foreach (var v in values)
        {
            if (!IsBlank(v))
            {
                return v;
            }
        }
        return null;
    }
}

/// <summary>等价 @Scheduled 的定时探活（initialDelay 5s，fixedDelay 60s）。</summary>
public class MachineProbeHostedService : BackgroundService
{
    private readonly MachineConfigService _service;
    private readonly WphOptions _options;

    public MachineProbeHostedService(MachineConfigService service, IOptions<WphOptions> options)
    {
        _service = service;
        _options = options.Value;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMilliseconds(Math.Max(0, _options.Datasource.ProbeInitialDelayMs)), stoppingToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            // 走 EnsureProbedAsync 复用同一轮探活，避免与首屏接口探活重复并发
            await _service.EnsureProbedAsync(60000);
            try
            {
                await Task.Delay(TimeSpan.FromMilliseconds(Math.Max(1000, _options.Datasource.ProbeIntervalMs)), stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }
}
