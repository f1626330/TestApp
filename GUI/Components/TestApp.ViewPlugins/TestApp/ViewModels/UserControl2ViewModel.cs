using TestApp.ServicePluginContract;

namespace TestApp.ViewPlugins.ViewModels
{
    public class UserControl2ViewModel : BindableBase, INavigationAware
    {
        public IServicePluginProvider ServiceProvider { get; }
        public UserControl2ViewModel(IServicePluginProvider serviceProvider)
            => ServiceProvider = serviceProvider;

        public bool IsNavigationTarget(NavigationContext navigationContext)
        {
            return true;
        }

        public void OnNavigatedFrom(NavigationContext navigationContext)
        {

        }

        public void OnNavigatedTo(NavigationContext navigationContext)
        {

        }
    }
}
