
namespace Assets
{
    public static class HostViewer
    {
        public static Window PopoutControl(Control control, string title, Window? owner = null)
        {
            var window = new Window
            {
                WindowStyle = WindowStyle.ToolWindow,
                ShowInTaskbar = false,
                Content = control,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                Title = title,
                Background = control.Background,
                Width = 600,
                Height = 400,
                Owner = owner ?? Application.Current.MainWindow
            };
            window.Show();
            window.SizeToContent = SizeToContent.Manual;
            return window;
        }
    }
}