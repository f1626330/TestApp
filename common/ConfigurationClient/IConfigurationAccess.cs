using Findy.ConfigurationService;

namespace Findy.ConfigurationClient
{
    /// <summary>
    /// Access channel interface for ConfigurationService
    /// 
    /// Author: Findy.Zhou
    /// </summary>
    public interface IConfigurationAccess
    {
        ConfigDicts? CfgDicts { get; }
        void SetInstrument(string instrument);
        void SetParamValue<T>(string paramName, T paramValue, CategoryType category = CategoryType.System);
        List<CategoryType>? GetCategories();
        List<AtomicParam>? GetParams(CategoryType category);
        T? GetParam<T>(string paramName, CategoryType category = CategoryType.System, bool addIfAbsence = true, T? defaultValue = default);
        List<T>? GetParams<T>(string paramName, CategoryType category = CategoryType.System, bool addIfAbsence = true, List<T>? defaultValue = default);        
        Task SubscribeParamUpdate(CategoryType category, string paramName, Action<string, string> cb);
        void AddParameter(string pName, object val, DataType dataType = DataType.String, CategoryType categoryType = CategoryType.System);

        class ConfigDicts
        {
            public Dictionary<string, int>? IntValueDict { get; set; }
            public Dictionary<string, string>? StringValueDict { get; set; }
        }
    }
}
