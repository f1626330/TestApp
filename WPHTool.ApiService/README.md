---
AIGC:
    Label: "1"
    ContentProducer: 001191440300708461136T1XGW3
    ProduceID: bfe0a1200db5f55e729e9817ed90cb1a_37521328f70c11f191f5525400f8a581
    ReservedCode1: nI7zxOtDntoTxdxEdXxkkbap0TWIZMG1vM6jURhY/2lVsBkyi+Y79bq1M/cKLhpnnVZP9jvifLQxwQ9+EOPRwoMLnVlFNfPj640QqrVXmPvV5mAR6Sl8UJaT8RtLzTc92VAhAgpLibYZdqA2kKBvYHgqq2e9UxuXTaG9Y9ykL5XlixsAS0NR0jzjqV0=
    ContentPropagator: 001191440300708461136T1XGW3
    PropagateID: bfe0a1200db5f55e729e9817ed90cb1a_37521328f70c11f191f5525400f8a581
    ReservedCode2: nI7zxOtDntoTxdxEdXxkkbap0TWIZMG1vM6jURhY/2lVsBkyi+Y79bq1M/cKLhpnnVZP9jvifLQxwQ9+EOPRwoMLnVlFNfPj640QqrVXmPvV5mAR6Sl8UJaT8RtLzTc92VAhAgpLibYZdqA2kKBvYHgqq2e9UxuXTaG9Y9ykL5XlixsAS0NR0jzjqV0=
---

# PMI.WPHTool.ApiService

WPHTool Web API 的独立后端服务宿主，用于把原本只能跑在 WPF 插件进程内的 API 部署成常驻服务。

## 一套代码，两种部署

| | 插件内嵌 | 独立后端服务 |
| --- | --- | --- |
| 宿主项目 | `C:\TestApp\GUI\Components\WPHTool`（WPF 插件） | `C:\TestApp\WPHTool.ApiService` |
| 启动位置 | `LocalApiHost` 在 GUI 进程内启动 Kestrel | `Program.cs` 由 `dotnet` 直接托管 |
| 监听地址 | `http://127.0.0.1:{动态端口}` | `http://0.0.0.0:18080`（`Urls` 可改） |
| CORS | 不启用（页面与 API 同源） | 启用（`UseWphApi(enableCors: true)`） |
| 静态页面 | 由插件嵌入资源提供 `wph.html` | 不托管页面，只提供 API |
| 装配代码 | 同一个 `PMI.WPHTool.Api.WphApiHost` | 同一个 `PMI.WPHTool.Api.WphApiHost` |

共享类库：`C:\TestApp\GUI\Components\WPHTool.Api`（包含了全部控制器、业务服务、数据访问、DTO、异常中间件与机台配置种子资源）。**API 与业务代码只此一份**，两个宿主都只做装配。

## 项目结构

```
C:\TestApp
├─ GUI\Components
│  ├─ WPHTool            # WPF 插件：视图 + 进程内 Kestrel + 静态页面（WebContent）
│  └─ WPHTool.Api        # ★ 共享类库：Web API 与业务逻辑（唯一代码源）
└─ WPHTool.ApiService    # ★ 独立 Web API 后端服务宿主
```

## 运行

```powershell
cd C:\TestApp\WPHTool.ApiService
dotnet run
# 或指定端口
dotnet run --urls http://0.0.0.0:18080
```

验证：

| 端点 | 说明 |
| --- | --- |
| `GET /` | 服务自述信息 |
| `GET /actuator/health` | 存活探针，返回 `{"status":"UP"}` |
| `GET /api/config/machines` | 机台列表（密码脱敏） |
| `POST /api/config/machines` / `POST /api/config/switch/{key}` | 机台维护与切换 |
| `GET /api/spans/...` | span 查询、时间线、导出等 |

## 发布

```powershell
dotnet publish -c Release -o C:\Deploy\WphApi
C:\Deploy\WphApi\PMI.WPHTool.ApiService.exe
```

## 配置

配置节与插件模式完全一致，均为 `Wph`：

- `Wph:ConfigFile`：机台配置文件，默认 `config/wph-machines.json`，相对路径基于**运行目录**（`AppContext.BaseDirectory`）。
- 首次启动时若文件不存在，共享类库会从嵌入资源 `PMI.WPHTool.Api.config.wph-machines.json` 播种一份，因此插件与独立服务各自的运行目录互不影响。
- `Wph:Datasource`：连接池与探活参数。
- `Wph:DefaultMachine`：默认机台 key。
- `Wph:ShowSql`：是否打印 SQL（排障用）。

> 注意：插件模式下 `AppContext.BaseDirectory` 是 GUI 运行目录；独立服务模式下是服务自身目录。部署时不要把两边的 `config/wph-machines.json` 搞混。
*（内容由AI生成，仅供参考）*
