using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PMI.Common.Configs;
using System.Windows.Controls;
using System.Windows.Media;
using TestApp.GUI.Services;
using TestApp.ServicePlugins;
using TestApp.ServicePluginContract;
using Common.Utils;

namespace TestApp.GUI
{
    public partial class App
    {
        private static Mutex mutex;
        private IHost _host;
        private readonly ILogger<App> _logger;
        private readonly ConfigurationGrpcHost _configurationGrpcHost;

        public App()
        {
            // 日志设施必须先于其他组件创建：内嵌宿主通过它写应用日志。
            var product = AssemblyAttributeReader.GetProduct<App>();
            var loggerFactory = LoggerProvider.GetLoggerFactory($"{product}.log");
            _logger = loggerFactory.CreateLogger<App>();
            _configurationGrpcHost = new ConfigurationGrpcHost(loggerFactory);

            InitializeComponent();
        }

        protected override void ConfigureModuleCatalog(IModuleCatalog moduleCatalog)
        {

        }

        protected override void OnStartup(StartupEventArgs e)
        {
            const string mutexName = "SingleInstanceGUIAppMutex";

            mutex = new Mutex(true, mutexName, out bool createdNew);

            if (!createdNew)
            {
                _logger.LogWarning("检测到已有 GUI 实例在运行，当前进程退出。");
                MessageBox.Show("Another instance of the GUI application is already running.");
                Current.Shutdown(); // Shut down the new instance
                return;
            }

            // 单体部署：在 GUI 进程内托管 ConfigurationService 的 gRPC 服务。
            // 必须在 Prism 构造 Shell 之前完成——MainPageViewModel 创建时即通过 IConfigurationAccess 读取配置参数。
            // 若外部 ConfigurationService.exe 已在运行，则自动沿用外部服务，不重复监听端口。
            _configurationGrpcHost.StartAsync().GetAwaiter().GetResult();

            // 替换 Prism 默认的 ViewModel 类型解析器。默认解析器用 Type.GetType(assemblyQualifiedName)，
            // 只能搜索 Default ALC，无法找到通过自定义 AssemblyLoadContext 加载的插件程序集中的
            // ViewModel 类型，导致 AutoWireViewModel 静默失败。
            // 改为用 viewType.Assembly.GetType() 按约定查找，可穿透 ALC 隔离边界。
            ViewModelLocationProvider.SetDefaultViewTypeToViewModelTypeResolver(viewType =>
            {
                var fullName = viewType.FullName!;
                var vmFullName = fullName.Replace(".Views.", ".ViewModels.");
                var suffix = fullName.EndsWith("View") ? "Model" : "ViewModel";
                return viewType.Assembly.GetType($"{vmFullName}{suffix}");
            });

            base.OnStartup(e);
            RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.Default;  // Force render on graphics card if available. 
            DispatcherUnhandledException += OnAppDispatcherUnhandledException;
            NotificationHandler.Attach();

            _logger.LogInformation("TestApp.GUI 启动完成（内嵌配置服务：{Embedded}）。", _configurationGrpcHost.IsEmbedded);
        }

        protected override void OnExit(ExitEventArgs e)
        {
            _logger.LogInformation("TestApp.GUI 正在退出。");

            mutex.ReleaseMutex();
            mutex.Dispose();

            // 退出路径必须限时：单体模式下内嵌服务与本进程客户端的长连接会拖慢停止，
            // 超时后不再等待，端口与连接随进程退出释放，避免宿主卡在退出界面。
            try
            {
                _configurationGrpcHost.StopAsync().Wait(TimeSpan.FromSeconds(3));
            }
            catch (Exception)
            {
                // 退出路径不抛异常，避免影响进程正常结束。
            }

            _host?.StopAsync();
            base.OnExit(e);

            // 应用日志随进程结束释放，确保缓冲区落盘。
            LoggerProvider.LoggerFactoryDict.Values.ToList().ForEach(lf => lf.Dispose());
        }

        private void OnAppDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            _logger.LogError(e.Exception, "未处理异常。");
            NotificationHandler.Notify("An unexpected exception has occurred: " + e.Exception.Message);
            e.Handled = true; // Prevent application from crashing
        }

        protected override void RegisterTypes(IContainerRegistry containerRegistry)
        {
            containerRegistry.Register<IConfigurationProvider>();
            containerRegistry.Register<IConfigurationAccess, ConfigurationAccess>();
            containerRegistry.Register<IVersionRecorder, VersionRecorder>();
            containerRegistry.RegisterSingleton<ITypeInjector, TypeInjector>();
            containerRegistry.RegisterSingleton(typeof(IPluginLoader<>), typeof(PluginLoader<>));

            // UserControl 插件工厂：无参构造，忽略 PluginConfig
            Func<Type, PluginConfig, UserControl?> viewPluginFactory = (t, _) => Activator.CreateInstance(t) as UserControl;
            containerRegistry.RegisterInstance(viewPluginFactory);

            // IServicePlugin 插件工厂：带参构造，PluginConfig.PluginName 作为构造函数参数传入
            // Service1(string serviceId) 等实现借此获取服务标识。
            Func<Type, PluginConfig, IServicePlugin?> servicePluginFactory = (t, cfg) =>
                Activator.CreateInstance(t, args: [cfg.PluginName]) as IServicePlugin;
            containerRegistry.RegisterInstance(servicePluginFactory);
            containerRegistry.RegisterSingleton<IServicePluginProvider, ServicePluginProvider>();
            containerRegistry.RegisterForNavigation<MainPage>();            
        }

        protected override Window CreateShell()
        {
            var versionRecorder = Container.Resolve<IVersionRecorder>();
            versionRecorder.RecordVersion(Assembly.GetExecutingAssembly());

            return Container.Resolve<MainPage>();
        }
    }
}