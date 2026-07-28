namespace TestApp.ServicePluginContract
{
    public interface IServicePlugin
    {
        string ServiceId { get; }
        void Execute();
    }
}
