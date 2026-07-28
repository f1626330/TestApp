using System.Windows.Controls;

namespace TestApp.ViewPlugins.Views
{
    /// <summary>
    /// Interaction logic for UserControl1.xaml
    /// </summary>
    public partial class UserControl1 : UserControl
    {
        public string ViewName => "UserControl1";
        public string RegionName => ""; // 使用默认 Region
        public UserControl1()
        {
            InitializeComponent();
        }
    }
}
