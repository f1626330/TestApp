namespace TestApp.ServicePluginContract
{
    public interface IServicePluginProvider
    {
        T? GetService<T>() where T : IServicePlugin;
    }
}
