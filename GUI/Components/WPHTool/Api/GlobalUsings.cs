// WPHTool 使用 Microsoft.NET.Sdk（WPF 组件），不会自动引入 Web SDK 的隐式 using。
// 迁移过来的后端源码依赖下列命名空间，这里统一补齐。
global using Microsoft.AspNetCore.Builder;
global using Microsoft.AspNetCore.Hosting;
global using Microsoft.AspNetCore.Http;
global using Microsoft.AspNetCore.Mvc;
global using Microsoft.Extensions.Configuration;
global using Microsoft.Extensions.DependencyInjection;
global using Microsoft.Extensions.Hosting;
global using Microsoft.Extensions.Logging;
global using Microsoft.Extensions.Options;
