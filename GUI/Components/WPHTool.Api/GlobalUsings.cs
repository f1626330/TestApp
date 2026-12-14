// PMI.WPHTool.Api 使用 Microsoft.NET.Sdk（普通类库），不会像 Web SDK 那样
// 自动引入 ASP.NET Core 的隐式 using，这里统一补齐后端源码依赖的命名空间。
global using Microsoft.AspNetCore.Builder;
global using Microsoft.AspNetCore.Hosting;
global using Microsoft.AspNetCore.Http;
global using Microsoft.AspNetCore.Mvc;
global using Microsoft.Extensions.Configuration;
global using Microsoft.Extensions.DependencyInjection;
global using Microsoft.Extensions.Hosting;
global using Microsoft.Extensions.Logging;
global using Microsoft.Extensions.Options;
