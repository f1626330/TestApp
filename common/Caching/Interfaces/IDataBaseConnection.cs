using LinqToDB.Data;

namespace Findy.Common.Caching.DBConnection
{
    public interface IDataBaseConnection
    {
        /// <summary>
        /// Get database connection,can support the extension of a variety of databases(Sqlite,MySql,SQLServer...)
        /// </summary>
        /// <returns></returns>
        DataConnection GetDataConnection();
    }
}