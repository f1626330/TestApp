using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Findy.Common.Configs;
using System.Windows.Controls;
using System.Windows.Media;
using TestApp.ServicePlugins;
using TestApp.ServicePluginContract;

namespace TestApp.GUI
{
    public partial class App
    {
        private static Mutex mutex;
        private IHost _host;

        public App()
        {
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
                MessageBox.Show("Another instance of the GUI application is already running.");
                Current.Shutdown(); // Shut down the new instance
                return;
            }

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
        }

        protected override void OnExit(ExitEventArgs e)
        {
            mutex.ReleaseMutex();
            mutex.Dispose();
            _host?.StopAsync();
            base.OnExit(e);
        }
        private void OnAppDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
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