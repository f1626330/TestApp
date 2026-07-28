namespace Assets
{

    public class ContentItem : BindableBase
    {
        private string _name;
        private ContentControl content;

        public ContentItem(ContentControl contentView, string name)
        {
            Content = contentView;
            Name = name;
        }

        public string Name
        {
            get => _name;
            set => SetProperty(ref _name, value);
        }

        public ContentControl Content
        {
            get => content;
            set => SetProperty(ref content, value);
        }
    }
}