namespace Findy.Common.Caching.Models
{
    /// <summary>
    /// IEntity
    /// </summary>
    /// <typeparam name="T"></typeparam>
    public interface IEntity<T>
    {
        /// <summary>
        /// Id
        /// </summary>
        T Id { get; set; }

        /// <summary>
        /// UpdateTime
        /// </summary>
        DateTime? UpdateTime { get; set; }
    }

    /// <summary>
    /// IEntity
    /// </summary>
    public interface IEntity : IEntity<int>;
}