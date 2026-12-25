-- ===========================================================================
--  Rollback: put Config.Value back to the value it had before that upgrade.
--
--  Inputs, written by upgrade.bat / rollback.bat (never edit by hand):
--    _param_name.txt  value of Config.ParamName
--    _ts.time         readable time of the backup being rolled back
--
--  Anchor: the ConfigHistory row with ParamId = Config.Id and
--  EntryTime = ts (plain string compare, both sides use the SQLite
--  'YYYY-MM-DD HH:MM:SS' form). Its ChangeRecord holds the pre-upgrade
--  value, which becomes the new Config.Value. Matching by equality (not
--  greater-or-equal) keeps the row written by this rollback from being taken
--  as the pre-upgrade value on a second run.
--
--  No matching row: nothing is changed (Value is never set to NULL).
-- ===========================================================================

BEGIN IMMEDIATE;

CREATE TEMP TABLE IF NOT EXISTS _ctx (k TEXT PRIMARY KEY, v TEXT);
DELETE FROM _ctx;
INSERT INTO _ctx (k, v) VALUES
  ('paramName', trim(replace(replace(readfile('_param_name.txt'), char(13), ''), char(10), ''))),
  ('ts',        trim(replace(replace(readfile('_ts.time'),        char(13), ''), char(10), '')));

UPDATE Config
   SET Value = (SELECT h.ChangeRecord
                  FROM ConfigHistory h
                 WHERE h.ParamId = Config.Id
                   AND h.EntryTime = (SELECT v FROM _ctx WHERE k = 'ts')
                 ORDER BY h.Id DESC
                 LIMIT 1),
       UpdateTime = datetime('now', 'localtime')
 WHERE ParamName = (SELECT v FROM _ctx WHERE k = 'paramName')
   AND EXISTS (SELECT 1
                 FROM ConfigHistory h
                WHERE h.ParamId = Config.Id
                  AND h.EntryTime = (SELECT v FROM _ctx WHERE k = 'ts'));

SELECT 'Config restored rows = ' || changes();

COMMIT;
