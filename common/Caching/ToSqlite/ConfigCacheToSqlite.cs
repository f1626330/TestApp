using PMI.Common.Caching.Models;

namespace PMI.Common.Caching.ToSqlite
{
    /// <summary>
    /// Provides implementation for caching configuration data to SQLite database
    /// 
    /// </summary>
    public class ConfigCacheToSqlite : EntityCacheDBHelper<ConfigCache>, IConfigCache
    {
        /// <summary>
        /// constructor
        /// </summary>
        public ConfigCacheToSqlite()
        {
        }

        #region override methods

        internal override string CheckTableExistOrNotSql()
        {
            return @"
SELECT count( * )
  FROM sqlite_master
 WHERE type = 'table' AND
       name = 'Config';
";
        }

        internal override string CreateTableSql()
        {
            return @"
CREATE TABLE Config (
    Id                      INTEGER         PRIMARY KEY ASC AUTOINCREMENT,
    ParamName               VARCHAR (50),
    Category                VARCHAR (50),
    Instrument              VARCHAR (50),
    DateType                VARCHAR (50),
    Value                   VARCHAR (50),
    DefaultValue            VARCHAR (50),
    Readonly                BOOL            NOT NULL DEFAULT(false),
    Hidden                  BOOL            NOT NULL DEFAULT(false),
    Deleted                 BOOL            NOT NULL DEFAULT(false),
    UpdateTime              DATETIME        NOT NULL DEFAULT (datetime('now', 'localtime'))
);

CREATE TABLE ConfigHistory(
    Id                      INTEGER         PRIMARY KEY ASC AUTOINCREMENT,
    ParamId                 INTEGER,
    ChangeRecord                 VARCHAR (200),
    EntryTime               DATETIME        NOT NULL DEFAULT (datetime('now', 'localtime'))
);

CREATE TRIGGER ConfigParamChanged AFTER UPDATE OF Value 
ON Config
WHEN old.Value IS NOT NULL AND new.Value IS NOT old.Value
BEGIN
   INSERT INTO ConfigHistory(ParamId, ChangeRecord) VALUES (new.Id, old.Value);
END;
";
        }

        #endregion override methods
    }
}