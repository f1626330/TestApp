namespace Findy.Common.Utils.Interface
{
    public interface ITypeInjector
    {
        public IList<Tuple<string, Version>> InjectedAssemblyVersions { get; }
        void UnloadAssemblies();
        public bool GetAssemblyVersion(string assemblyName, out Version? version, out string? gitSHA);
        public Type? GetDeviceType(string typeFullName, string assemblyFilePath);
    }
}
