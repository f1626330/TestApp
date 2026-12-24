
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;

namespace TestApp.GUI.ViewModels
{
    public class AboutViewModel : BindableBase, INavigationAware
    {
        public class VersionInfo
        {
            public string Name { get; set; }
            public string Version { get; set; }

        }
        public ObservableCollection<VersionInfo> VersionInfos { get; set; } = [];
        public AboutViewModel(IConfigurationAccess configAccess)
        {
            var versions = configAccess.GetParam<Dictionary<string, string>>("Version");
            foreach (var item in versions)
            {
                var newVersion = item.Value;
                var verItems = item.Value.Split(".");
                if (verItems.Length == 4)
                {
                    var lastVer = verItems[3];
                    newVersion = $"{item.Value[..item.Value.LastIndexOf(".")]}.{lastVer}";
                }
                VersionInfos.Add(new VersionInfo { Name = item.Key, Version = newVersion });
            }
            LicenseDelegateCommand = new DelegateCommand(OnLicense);
        }

        private void OnLicense()
        {
            var file = Path.Combine(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location), "Licenses.pdf");
            Process.Start(new ProcessStartInfo(file) { UseShellExecute = true });
        }

        public DelegateCommand LicenseDelegateCommand { get; }

        public bool IsNavigationTarget(NavigationContext navigationContext)
        {
            return true;
        }

        public void OnNavigatedFrom(NavigationContext navigationContext)
        {

        }

        public void OnNavigatedTo(NavigationContext navigationContext)
        {
            // TODO:
        }
    }
}
