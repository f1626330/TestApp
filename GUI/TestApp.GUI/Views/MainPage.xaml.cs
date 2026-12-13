using Findy.Common.Configs;
using System.Windows.Controls;

namespace TestApp.GUI.Selector
{
    public class CategoryIconSelector : DataTemplateSelector
    {
        public override DataTemplate SelectTemplate(object item, DependencyObject container)
        {
            var category = (item as PluginConfig)?.PluginName ?? "";
            var key = (string.IsNullOrEmpty(category) ? "IconDefault" :$"Icon{category}");

            // 优先从逻辑树查找；快速重载场景下 ContentPresenter 可能尚未接入逻辑树，
            // 此时回退到 MainWindow 的资源字典以确保资源一定被找到
            if (container is FrameworkElement fe)
            {
                var result = (fe.TryFindResource(key) as DataTemplate) ?? (fe.TryFindResource("IconDefault") as DataTemplate);
                if (result != null) return result;
            }
            return Application.Current?.MainWindow?.TryFindResource(key) as DataTemplate;
        }
    }
}

namespace TestApp.GUI.Views
{
    public partial class MainPage
    {
        public MainPage()
        {
            InitializeComponent();
            var vm = DataContext as MainPageViewModel;
            if (vm.ApplicationConfig!.ShowTaskBar)
            {
                MaxHeight = SystemParameters.MaximizedPrimaryScreenHeight;
            }

            Assembly assembly = Assembly.GetEntryAssembly() ?? Assembly.GetExecutingAssembly();
            // Title (from AssemblyMetadata injected from csproj Product property, or fallback to file name)
            var appTitle = assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
                                    .FirstOrDefault(a => a.Key == "Product")?.Value;
            Title = string.IsNullOrWhiteSpace(appTitle) ? System.IO.Path.GetFileNameWithoutExtension(assembly.Location) : appTitle;

            //var version = assembly.GetName().Version;
            //if (version != null)
            //{
            //    Title += string.Format($" V{version.Major}.{version.Minor}.{version.Build}.{version.Revision:D4}");
            //}
        }

        private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

        private void MaximizeRestore_Click(object sender, RoutedEventArgs e) => WindowState = (WindowState == WindowState.Maximized) ? WindowState.Normal : WindowState.Maximized;

        private void Close_Click(object sender, RoutedEventArgs e)
        {
            MessageBoxResult result = MessageBox.Show("Are you sure you want to shutdown application?", "Confirmation", MessageBoxButton.OKCancel, MessageBoxImage.Question);
            if (result != MessageBoxResult.Cancel)
            {
                Close();
            }
        }
        private void Border_MouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e) => DragMove();
    }
}
