using System.Reflection;

namespace PMI.Common.Utils.Interface
{
    public interface IVersionRecorder
    {
        public void RecordVersion(Assembly assembly);
        public void RecordVersion(string componentName, string version);
    }
}
