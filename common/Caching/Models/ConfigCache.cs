using LinqToDB.Mapping;

namespace Findy.Common.Caching.Models
{
    /// <summary>
    /// Entity define for config table
    /// 
    /// Author: Findy.Zhou
    /// </summary>
    [Table(Name = "Config")]
    public class ConfigCache : IEntity
    {
        /// <summary>
        /// Id
        /// </summary>
        [Column, PrimaryKey, Identity]
        public int Id { get; set; } = -1;

        /// <summary>
        /// parameter's name
        /// </summary>
        [Column]
        public string ParamName { get; set; }

        /// <summary>
        /// Mark parameter's Category
        /// </summary>
        [Column]
        public string Category { get; set; }

        /// <summary>
        /// Mark parameter's Instrument
        /// </summary>
        [Column]
        public string Instrument { get; set; }

        /// <summary>
        /// Mark parameter's datatype
        /// </summary>
        [Column]
        public string DateType { get; set; }

        /// <summary>
        /// its current value
        /// </summary>
        [Column]
        public string Value { get; set; }

        /// <summary>
        /// its default value
        /// </summary>
        [Column]
        public string DefaultValue { get; set; } = "";

        /// <summary>
        /// mark this value just readonly in UI
        /// </summary>
        [Column]
        public bool Readonly { get; set; }

        /// <summary>
        /// mark this value not displayed in UI
        /// </summary>
        [Column]
        public bool Hidden { get; set; }

        /// <summary>
        /// mark this value is deleted
        /// </summary>
        [Column]
        public bool Deleted { get; set; }

        /// <summary>
        /// Latest UpdateTime
        /// </summary>
        [Column]
        public DateTime? UpdateTime { get; set; } = DateTime.UtcNow;

        public override string ToString()
        {
            return $"{Id}-{Category}-{ParamName}-{Value}-{DefaultValue}-{Readonly}-{Hidden}-{Deleted}-{UpdateTime}";
        }
    }
}