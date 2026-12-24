using PMI.Assets.Configs;
using PMI.Assets.Converters;
using PMI.Common.Configs;
using PMI.ConfigurationService;
using System.Collections.ObjectModel;
using System.Windows.Controls;

namespace TestApp.GUI.ViewModels
{
    public class MainPageViewModel : BindableBase
    {
        public DelegateCommand ReloadPluginDelegateCommand { get; private set; }
        
        private ObservableCollection<Tuple<string, string>> _pluginCategories = [];
        public ObservableCollection<Tuple<string, string>> PluginCategories
        {
            get => _pluginCategories;
            private set => SetProperty(ref _pluginCategories, value);
        }

        private Tuple<string, string> _selectedCategory;
        public Tuple<string, string> SelectedCategory
        {
            get => _selectedCategory;
            set
            {
                if (SetProperty(ref _selectedCategory, value) && value != null)
                {
                    Application.Current.Dispatcher.BeginInvoke(() =>
                    {
                        _RegionManger.RequestNavigate("ContentRegion", $"{value.Item2}", new NavigationParameters { { "InputData", "Can input data here" } });
                    });
                }
            }
        }

        private AboutView _AboutView;
        public AboutView AboutView
        {
            get => _AboutView;
            set => SetProperty(ref _AboutView, value);
        }

        private IRegionManager _RegionManger;
        public ApplicationConfig ApplicationConfig { get; set; }
        public MainPageViewModel(IContainerProvider container, IPluginLoader<UserControl> pluginLoader)
        {
            _RegionManger = container.Resolve<IRegionManager>();
            var configurationAccess = container.Resolve<IConfigurationAccess>();
            ApplicationConfig = configurationAccess?.GetParam("ApplicationConfig", CategoryType.System, true, new ApplicationConfig())!;
            ChangeLanguage(ApplicationConfig.Language);
            AboutView = new AboutView();

            var pluginConfigs = configurationAccess?.GetParams<PluginConfig>("ViewPluginConfig", CategoryType.System, true, [])!;
            ReloadPluginDelegateCommand = new DelegateCommand(() =>
            {
                var viewPlugins = _RegionManger.LoadPlugins(pluginLoader, pluginConfigs);
                PluginCategories = viewPlugins as ObservableCollection<Tuple<string, string>>;
                SelectedCategory = PluginCategories.FirstOrDefault();
            });
            ReloadPluginDelegateCommand.Execute();
        }

        private static void ChangeLanguage(string cultureCode)
        {
            switch (cultureCode)
            {
                case "zh-CN":
                    Application.Current.Resources.MergedDictionaries.RemoveAt(0);
                    break;
                default:
                    Application.Current.Resources.MergedDictionaries.RemoveAt(1);
                    break;
            }
        }
    }
}