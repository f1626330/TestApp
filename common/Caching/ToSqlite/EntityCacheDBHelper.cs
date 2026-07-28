using LinqToDB;
using LinqToDB.Data;
using Findy.Common.Caching.DBConnection;
using Findy.Common.Caching.Models;
using System.Linq.Expressions;

namespace Findy.Common.Caching.ToSqlite
{
    /// <summary>
    /// Provides implementation to operate SQLite database
    /// 
    /// Author: Findy.Zhou
    /// </summary>
    /// <typeparam name="TEntity"></typeparam>
    public abstract class EntityCacheDBHelper<TEntity> : IEntityCache<TEntity> where TEntity : class, IEntity
    {
        #region private fields
        private IDataBaseConnection dbCon;
        protected static ReaderWriterLockSlim readWriteLock = new();

        #endregion private fields

        #region constructor

        /// <summary>
        /// constructor
        /// </summary>
        public EntityCacheDBHelper()
        {
            dbCon = SqliteCacheConnection.Get;

            //initializ the cache table
            InitCacheTable();
        }

        #endregion constructor

        #region public methods

        /// <summary>
        /// Insert the specified entity
        /// </summary>
        /// <param name="entity">The entity</param>
        /// <returns>The id of inserted entity</returns>
        public int Insert(TEntity entity)
        {
            using var dbConnection = GetDbConnection();
            using var transaction = dbConnection.BeginTransaction();
            var result = dbConnection.InsertWithIdentity(entity);
            transaction.Commit();
            return Convert.ToInt32(result);
        }

        /// <summary>
        /// Insert the asynchronous
        /// </summary>
        /// <param name="entity">The entity</param>
        /// <returns>The id of inserted entity</returns>
        public async Task<int> InsertAsync(TEntity entity)
        {
            await using (GetDbConnection())
            {
                return await Task.FromResult(Insert(entity));
            }
        }

        /// <summary>
        /// Update the specified entity
        /// </summary>
        /// <param name="entity">The entity</param>
        /// <returns></returns>
        public bool Update(TEntity entity)
        {
            using var dbConnection = GetDbConnection();
            using var transaction = dbConnection.BeginTransaction();
            entity.UpdateTime = DateTime.UtcNow;
            var result = dbConnection.Update(entity);
            transaction.Commit();
            return result > 0;
        }

        /// <summary>
        /// Update the asynchronous
        /// </summary>
        /// <param name="entity">The entity</param>
        /// <returns></returns>
        public async Task<bool> UpdateAsync(TEntity entity)
        {
            await using var dbConnection = GetDbConnection();
            entity.UpdateTime = DateTime.UtcNow;
            return await dbConnection.UpdateAsync(entity) > 0;
        }

        /// <summary>
        /// Insert the specified entity
        /// </summary>
        /// <param name="entity">The entity</param>
        /// <returns>The id of inserted entity</returns>
        public bool InsertOrUpdate(TEntity entity)
        {
            var isExist = false;
            using (var dbConnection = GetDbConnection())
            {
                var model = dbConnection.GetTable<TEntity>().FirstOrDefault(p => p.Id == entity.Id);
                if (model != null)
                {
                    isExist = true;
                }
            }

            if (isExist)
            {
                return Update(entity);
            }
            return Insert(entity) > 0;
        }

        /// <summary>
        /// Insert the asynchronous
        /// </summary>
        /// <param name="entity">The entity</param>
        /// <returns>The id of inserted entity</returns>
        public Task<bool> InsertOrUpdateAsync(TEntity entity)
        {
            return Task.FromResult(InsertOrUpdate(entity));
        }

        /// <summary>
        /// Delete the specified entity
        /// </summary>
        /// <param name="entity">The entity</param>
        /// <returns></returns>
        public bool Delete(TEntity entity)
        {
            using var dbConnection = GetDbConnection();
            using var transaction = dbConnection.BeginTransaction();
            var result = dbConnection.Delete(entity);
            transaction.Commit();
            return result > 0;
        }

        /// <summary>
        /// Delete the data by condiction
        /// </summary>
        /// <param name="entity">The entity</param>
        /// <returns></returns>
        public bool Delete(IList<TEntity> datas)
        {
            using var dbConnection = GetDbConnection();
            using var transaction = dbConnection.BeginTransaction();
            var result = dbConnection.Delete(datas);
            transaction.Commit();
            return result > 0;
        }

        /// <summary>
        /// Delete the asynchronous
        /// </summary>
        /// <param name="entity">The entity</param>
        /// <returns></returns>
        /// <returns></returns>
        public async Task<bool> DeleteAsync(TEntity entity)
        {
            await using var dbConnection = GetDbConnection();
            return await dbConnection.DeleteAsync(entity) > 0;
        }

        /// <summary>
        /// Clear all entities
        /// </summary>
        /// <returns></returns>
        public bool Clear()
        {
            using var dbConnection = GetDbConnection();
            using var transaction = dbConnection.BeginTransaction();
            var result = dbConnection.GetTable<TEntity>().Delete();
            transaction.Commit();
            return result > 0;
        }

        /// <summary>
        /// Clear all entities
        /// </summary>
        /// <returns></returns>
        public async Task<bool> ClearAsync()
        {
            await using var dbConnection = GetDbConnection();
            return await dbConnection.GetTable<TEntity>().DeleteAsync() > 0;
        }

        /// <summary>
        /// The count of all entities
        /// </summary>
        /// <returns></returns>
        public int Count()
        {
            using var dbConnection = GetDbConnection();
            return dbConnection.GetTable<TEntity>().Count();
        }

        /// <summary>
        /// The count of all entities
        /// </summary>
        /// <returns></returns>
        public async Task<int> CountAsync()
        {
            await using var dbConnection = GetDbConnection();
            return await dbConnection.GetTable<TEntity>().CountAsync();
        }

        /// <summary>
        /// Gets the Entity with specified predicate
        /// </summary>
        /// <param name="predicate"></param>
        /// <returns></returns>
        public TEntity Single(Expression<Func<TEntity, bool>> predicate)
        {
            using var dbConnection = GetDbConnection();
            using var transaction = dbConnection.BeginTransaction();
            var item = dbConnection.GetTable<TEntity>().SingleOrDefault(predicate);
            transaction.Commit();
            return item;
        }

        /// <summary>
        /// Gets the Entity with specified predicate
        /// </summary>
        /// <param name="predicate"></param>
        /// <returns></returns>
        public async Task<TEntity> SingleAsync(Expression<Func<TEntity, bool>> predicate)
        {
            await using var dbConnection = GetDbConnection();
            return await dbConnection.GetTable<TEntity>().SingleOrDefaultAsync(predicate);
        }

        /// <summary>
        /// Gets the Entity with specified predicate
        /// </summary>
        /// <param name="predicate"></param>
        /// <returns></returns>
        public TEntity FirstOrDefault(Expression<Func<TEntity, bool>> predicate)
        {
            using var dbConnection = GetDbConnection();
            using var transaction = dbConnection.BeginTransaction();
            var item = dbConnection.GetTable<TEntity>().FirstOrDefault(predicate);
            transaction.Commit();
            return item;
        }

        /// <summary>
        /// Gets the Entity with specified predicate
        /// </summary>
        /// <param name="predicate"></param>
        /// <returns></returns>
        public async Task<TEntity> FirstOrDefaultAsync(Expression<Func<TEntity, bool>> predicate)
        {
            await using var dbConnection = GetDbConnection();
            return await dbConnection.GetTable<TEntity>().FirstOrDefaultAsync(predicate);
        }

        /// <summary>
        /// Gets the list
        /// </summary>
        /// <returns></returns>
        public List<TEntity> GetList(Expression<Func<TEntity, bool>> predicate)
        {
            using var dbConnection = GetDbConnection();
            using var transaction = dbConnection.BeginTransaction();
            var datas = dbConnection.GetTable<TEntity>().Where(predicate).ToList();
            transaction.Commit();
            return datas;
        }

        /// <summary>
        /// Gets the list asynchronous
        /// </summary>
        /// <returns></returns>
        public async Task<List<TEntity>> GetListAsync(Expression<Func<TEntity, bool>> predicate)
        {
            await using (GetDbConnection())
            {
                return await Task.FromResult(GetList(predicate));
            }
        }

        /// <summary>
        /// Gets the list
        /// </summary>
        /// <returns></returns>
        public List<TEntity> GetAll()
        {
            using var dbConnection = GetDbConnection();
            using var transaction = dbConnection.BeginTransaction();
            var datas = dbConnection.GetTable<TEntity>().ToList();
            transaction.Commit();
            return datas;
        }

        /// <summary>
        /// Gets the list asynchronous
        /// </summary>
        /// <returns></returns>
        public async Task<IEnumerable<TEntity>> GetAllAsync()
        {
            await using (GetDbConnection())
            {
                return await Task.FromResult(GetAll());
            }
        }

        /// <summary>
        /// Queries the specified query
        /// </summary>
        /// <param name="querySql">The query.</param>
        /// <param name="parameters">The parameters.</param>
        /// <returns></returns>
        public IEnumerable<TEntity> Query(string querySql, object parameters = null)
        {
            using var dbConnection = GetDbConnection();
            return dbConnection.Query<TEntity>(querySql, parameters);
        }

        /// <summary>
        /// Queries the asynchronous
        /// </summary>
        /// <param name="querySql">The query</param>
        /// <param name="parameters">The parameters</param>
        /// <returns></returns>
        public async Task<IEnumerable<TEntity>> QueryAsync(string querySql, object parameters = null)
        {
            await using var dbConnection = GetDbConnection();
            return await dbConnection.QueryProcAsync<TEntity>(querySql, parameters);
        }

        /// <summary>
        /// Executes the given query text
        /// </summary>
        /// <param name="executeSql">The query.</param>
        /// <param name="parameters">The parameters.</param>
        /// <returns></returns>
        public int Execute(string executeSql, object parameters = null)
        {
            using var dbConnection = GetDbConnection();
            using var transaction = dbConnection.BeginTransaction();
            var result = dbConnection.Execute(executeSql, parameters);
            transaction.Commit();
            return result;
        }

        /// <summary>
        /// Executes as async the given query text
        /// </summary>
        /// <param name="executeSql"></param>
        /// <param name="parameters"></param>
        public async Task<int> ExecuteAsync(string executeSql, object parameters = null)
        {
            await using var dbConnection = GetDbConnection();
            return await dbConnection.ExecuteAsync(executeSql, parameters);
        }

        #endregion public methods

        #region abstract methods

        /// <summary>
        /// CheckTableExistOrNotSql
        /// </summary>
        /// <returns></returns>
        internal abstract string CheckTableExistOrNotSql();

        internal abstract string CreateTableSql();

        internal virtual void InitializeData()
        {
        }

        internal virtual void UpdateTableColumn()
        {
            try
            {
                readWriteLock.EnterWriteLock();

                var _type = typeof(TEntity);
                var tablename = $"{_type.Name}s";
                string queryStr = $"select sql from sqlite_master where name = '{tablename}'";
                using var dbConnection = GetDbConnection();
                var sql = dbConnection.Query<string>(queryStr).FirstOrDefault();

                if (!string.IsNullOrEmpty(sql))
                {
                    using var transaction = dbConnection.BeginTransaction();
                    foreach (var item in _type.GetProperties())
                    {
                        var columnname = item.Name;

                        if (!sql.Contains(columnname))
                        {
                            var type = DBTypeMap.GetDbType(item.PropertyType);

                            string alterstr = $"alter table {tablename} add column {columnname} {type}";  //部分列可能有默认值(default)或者约束(constraint),此处未考虑
                            dbConnection.Execute(alterstr);
                        }
                    }

                    transaction.Commit();
                }
            }
            finally
            {
                readWriteLock.ExitWriteLock();
            }
        }

        #endregion abstract methods

        #region private methods

        /// <summary>
        /// get db connection
        /// </summary>
        /// <returns></returns>
        protected DataConnection GetDbConnection()
        {
            return dbCon.GetDataConnection();
        }

        /// <summary>
        /// init cache database
        /// </summary>
        private void InitCacheTable()
        {
            try
            {
                readWriteLock.EnterWriteLock();

                using var dbConnection = GetDbConnection();
                using var transaction = dbConnection.BeginTransaction();
                if (dbConnection.Execute<int>(CheckTableExistOrNotSql()) <= 0)
                {
                    dbConnection.Execute(CreateTableSql());
                    transaction.Commit();
                }
            }
            finally
            {
                readWriteLock.ExitWriteLock();
            }

            UpdateTableColumn();
        }

        #endregion private methods
    }
}