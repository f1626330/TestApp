

using LinqToDB.Data;
using LinqToDB.DataProvider.SQLite;

namespace Findy.Common.Caching.DBConnection
{
    /// <summary>
    /// Provides implementation to connect SQLite database
    /// 
    /// Author: Findy.Zhou
    /// </summary>
    public class SqliteCacheConnection : IDataBaseConnection
    {
        private const string cachedFileName = "ISWCache.db";
        private const string connectionString = "Data Source={0}";

        private static object instanceLock = new();
        private static SqliteCacheConnection instance;

        private readonly string cachedRootPath = "Findy\\Cache";

        private SqliteCacheConnection()
        {
#if USE_DEVELOP_DBFILE
            cachedRootPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), cachedRootPath, "Develop");
#else
            cachedRootPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), cachedRootPath);
#endif
        }

        public static SqliteCacheConnection Get
        {
            get
            {
                if (instance == null)
                {
                    lock (instanceLock)
                    {
                        instance ??= new SqliteCacheConnection();
                    }
                }

                return instance;
            }
        }

        /// <summary>
        /// Get Sqlite database connection
        /// </summary>
        /// <returns></returns>
        public DataConnection GetDataConnection()
        {
            lock (this)
            {
                if (!Directory.Exists(cachedRootPath))
                {
                    Directory.CreateDirectory(cachedRootPath);
                }
                DataConnection conn = SQLiteTools.CreateDataConnection(string.Format(connectionString, Path.Combine(cachedRootPath, cachedFileName)));
                return conn;
            }
        }
    }
}