using Findy.Common.Caching.ToSqlite;

namespace Findy.Common.Caching
{
    /// <summary>
    /// The manager role is responsible for caching configuration data
    /// 
    /// </summary>
    public class ConfigCacheMgr
    {
        private static IConfigCache _sqliteCache;

        /// <summary>
        /// sqlite cache
        /// </summary>
        public static IConfigCache SqliteCache => _sqliteCache ??= new ConfigCacheToSqlite();
    }
}