using TestApp.ServicePluginContract;

namespace TestApp.ServicePlugins
{
    public class Service1 : IService1
    {
        public string ServiceId { get; }

        public Service1(string serviceId)
        {
            ServiceId = serviceId;
        }

        public void Execute()
        {
            Console.WriteLine($"Execute service: {ServiceId}");
        }
    }
}
