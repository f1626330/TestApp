using System.Windows.Controls;

namespace TestApp.ViewPlugins.Views
{
    /// <summary>
    /// Interaction logic for UserControl2.xaml
    /// </summary>
    public partial class UserControl2 : UserControl
    {
        public string ViewName => "UserControl2";
        public string RegionName => ""; // 使用默认 Region
        public UserControl2()
        {
            InitializeComponent();
        }
    }
}
