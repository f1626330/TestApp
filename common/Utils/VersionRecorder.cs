using PMI.Common.Utils.Interface;
using PMI.ConfigurationClient;
using System.Reflection;
using System.Text.Json;

namespace PMI.Common.Utils
{
    public class VersionRecorder(IConfigurationAccess configAccess) : IVersionRecorder
    {
        static readonly object _LockObj = new();

        public void RecordVersion(Assembly assembly)
        {
            lock (_LockObj)
            {
                AssemblyName appName = assembly.GetName();                
                if (appName.Name != null && appName.Version != null)
                {
                    string strVersion = $"{appName.Version.Major}.{appName.Version.Minor}.{appName.Version.Build}";
#if DEBUG
                    var gitHash = assembly.GetCustomAttributes(typeof(AssemblyInformationalVersionAttribute), false) as AssemblyInformationalVersionAttribute[];
                    if (gitHash?.Length > 0 && !string.IsNullOrEmpty(gitHash[0].InformationalVersion))
                    {
                        strVersion = $"{appName.Version.Major}.{appName.Version.Minor}.{appName.Version.Build}-{gitHash[0].InformationalVersion.Substring(gitHash[0].InformationalVersion.Length - 7)}";
                    }
#endif
                    RecordVersion(appName.Name, strVersion);
                }
            }
        }

        public void RecordVersion(string componentName, string versionStr)
        {
            lock (_LockObj)
            {
                var lastVersion = configAccess.GetParam<Dictionary<string, string>>("Version") ?? [];
                if (!lastVersion.TryGetValue(componentName, out var currentVersion) || currentVersion != versionStr)
                {
                    lastVersion[componentName] = versionStr;
                    configAccess.SetParamValue("Version", JsonSerializer.Serialize(lastVersion,
                        new JsonSerializerOptions { WriteIndented = true }));
                }
            }
        }
    }
}