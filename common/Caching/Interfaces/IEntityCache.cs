using System.Linq.Expressions;

namespace Findy.Common.Caching
{
    /// <summary>
    /// IEntityCache
    /// </summary>
    /// <typeparam name="TEntity"></typeparam>
    public interface IEntityCache<TEntity> where TEntity : class
    {
        /// <summary>
        /// Insert the specified entity
        /// </summary>
        /// <param name="entity">The entity</param>
        /// <returns>The id of inserted entity</returns>
        int Insert(TEntity entity);

        /// <summary>
        /// Insert the asynchronous
        /// </summary>
        /// <param name="entity">The entity</param>
        /// <returns>The id of inserted entity</returns>
        Task<int> InsertAsync(TEntity entity);

        /// <summary>
        /// Update the specified entity
        /// </summary>
        /// <param name="entity">The entity</param>
        /// <returns></returns>
        bool Update(TEntity entity);

        /// <summary>
        /// Update the asynchronous
        /// </summary>
        /// <param name="entity">The entity</param>
        /// <returns></returns>
        Task<bool> UpdateAsync(TEntity entity);

        /// <summary>
        /// Insert the specified entity
        /// </summary>
        /// <param name="entity">The entity</param>
        /// <returns>The id of inserted entity</returns>
        bool InsertOrUpdate(TEntity entity);

        /// <summary>
        /// Insert the asynchronous
        /// </summary>
        /// <param name="entity">The entity</param>
        /// <returns>The id of inserted entity</returns>
        Task<bool> InsertOrUpdateAsync(TEntity entity);

        /// <summary>
        /// Delete the specified entity
        /// </summary>
        /// <param name="entity">The entity</param>
        /// <returns></returns>
        bool Delete(TEntity entity);

        /// <summary>
        /// Delete the asynchronous
        /// </summary>
        /// <param name="entity">The entity</param>
        /// <returns></returns>
        /// <returns></returns>
        Task<bool> DeleteAsync(TEntity entity);

        /// <summary>
        /// Clear all entities
        /// </summary>
        /// <returns></returns>
        bool Clear();

        /// <summary>
        /// Clear all entities
        /// </summary>
        /// <returns></returns>
        Task<bool> ClearAsync();

        /// <summary>
        /// The count of all entities
        /// </summary>
        /// <returns></returns>
        int Count();

        /// <summary>
        /// The count of all entities
        /// </summary>
        /// <returns></returns>
        Task<int> CountAsync();

        /// <summary>
        /// Gets the Entity with specified predicate
        /// </summary>
        /// <param name="predicate"></param>
        /// <returns></returns>
        TEntity Single(Expression<Func<TEntity, bool>> predicate);

        /// <summary>
        /// Gets the Entity with specified predicate
        /// </summary>
        /// <param name="predicate"></param>
        /// <returns></returns>
        Task<TEntity> SingleAsync(Expression<Func<TEntity, bool>> predicate);

        /// <summary>
        /// Gets the Entity with specified predicate
        /// </summary>
        /// <param name="predicate"></param>
        /// <returns></returns>
        TEntity FirstOrDefault(Expression<Func<TEntity, bool>> predicate);

        /// <summary>
        /// Gets the Entity with specified predicate
        /// </summary>
        /// <param name="predicate"></param>
        /// <returns></returns>
        Task<TEntity> FirstOrDefaultAsync(Expression<Func<TEntity, bool>> predicate);

        /// <summary>
        /// Gets the list
        /// </summary>
        /// <returns></returns>
        List<TEntity> GetList(Expression<Func<TEntity, bool>> predicate);

        /// <summary>
        /// Gets the list asynchronous
        /// </summary>
        /// <returns></returns>
        Task<List<TEntity>> GetListAsync(Expression<Func<TEntity, bool>> predicate);

        /// <summary>
        /// Gets the list
        /// </summary>
        /// <returns></returns>
        List<TEntity> GetAll();

        /// <summary>
        /// Gets the list asynchronous
        /// </summary>
        /// <returns></returns>
        Task<IEnumerable<TEntity>> GetAllAsync();

        /// <summary>
        /// Queries the specified query
        /// </summary>
        /// <param name="querySql">The query.</param>
        /// <param name="parameters">The parameters.</param>
        /// <returns></returns>
        IEnumerable<TEntity> Query(string querySql, object parameters = null);

        /// <summary>
        /// Queries the asynchronous
        /// </summary>
        /// <param name="querySql">The query</param>
        /// <param name="parameters">The parameters</param>
        /// <returns></returns>
        Task<IEnumerable<TEntity>> QueryAsync(string querySql, object parameters = null);

        /// <summary>
        /// Executes the given query text
        /// </summary>
        /// <param name="executeSql">The query.</param>
        /// <param name="parameters">The parameters.</param>
        /// <returns></returns>
        int Execute(string executeSql, object parameters = null);

        /// <summary>
        /// Executes as async the given query text
        /// </summary>
        /// <param name="executeSql"></param>
        /// <param name="parameters"></param>
        Task<int> ExecuteAsync(string executeSql, object parameters = null);
    }
}