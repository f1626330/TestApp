using TestApp.ServicePluginContract;

namespace TestApp.ViewPlugins.ViewModels
{
    public class UserControl1ViewModel : BindableBase, INavigationAware
    {
        public string NavigateInput { set; get; }

        public IServicePluginProvider ServiceProvider { get; }
        public UserControl1ViewModel(IServicePluginProvider serviceProvider)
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
            var NavigateInput = navigationContext.Parameters.GetValue<string>("InputData");
            var service = ServiceProvider.GetService<IService1>();
            service?.Execute();
        }
    }
}
