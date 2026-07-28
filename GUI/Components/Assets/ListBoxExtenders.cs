namespace Assets
{
    public class ListBoxExtenders : DependencyObject
    {
        private static bool _IsAutoScroll;

        public static readonly DependencyProperty AutoScrollToEndProperty = DependencyProperty.RegisterAttached("AutoScrollToEnd",
            typeof(bool),
            typeof(ListBoxExtenders),
            new UIPropertyMetadata(default(bool), OnAutoScrollToEndChanged));

        public static bool GetAutoScrollToEnd(DependencyObject obj)
        {
            return (bool)obj.GetValue(AutoScrollToEndProperty);
        }

        public static void SetAutoScrollToEnd(DependencyObject obj, bool value)
        {
            obj.SetValue(AutoScrollToEndProperty, value);
        }

        public static void OnAutoScrollToEndChanged(DependencyObject s, DependencyPropertyChangedEventArgs e)
        {
            if (s is ListBox listBox)
            {
                var listBoxItems = listBox.Items;
                var data = listBoxItems.SourceCollection as INotifyCollectionChanged;
                _IsAutoScroll = (bool)e.NewValue;

                var scrollToEndHandler = new NotifyCollectionChangedEventHandler(
                    (_, _) =>
                    {
                        if (listBox.Items.Count > 0)
                        {
                            if (!_IsAutoScroll)
                                return;

                            var lastItem = listBox.Items[^1];
                            listBoxItems.MoveCurrentTo(lastItem);
                            listBox.ScrollIntoView(lastItem);
                        }
                    });

                if ((bool)e.NewValue)
                    data!.CollectionChanged += scrollToEndHandler;
                else
                    data!.CollectionChanged -= scrollToEndHandler;
            }
        }
    }
}