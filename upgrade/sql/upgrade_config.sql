-- ===========================================================================
--  Upgrade: set Config.Value of param "ViewPluginConfig" to the plugin
--  configuration shipped in this package.
--
--  Inputs, all generated at run time (never edit by hand):
--    _param_name.txt        value of Config.ParamName
--    _ts.time               readable upgrade time, written in the same form
--                           the trigger uses for ConfigHistory.EntryTime;
--                           rollback matches that row by this value
--    ViewPluginConfig.json  the new Config.Value
--
--  History: the database trigger ConfigParamChanged (AFTER UPDATE OF Value
--  ON Config) already stores the pre-update value, so this script never
--  inserts history itself. It only stamps that fresh row with the upgrade
--  timestamp (the rollback anchor). When the trigger is absent, step 4 writes
--  an equivalent anchor row so that rollback always finds one.
-- ===========================================================================

BEGIN IMMEDIATE;

-- Upgrade context: param name + timestamp
CREATE TEMP TABLE IF NOT EXISTS _ctx (k TEXT PRIMARY KEY, v TEXT);
DELETE FROM _ctx;
INSERT INTO _ctx (k, v) VALUES
  ('paramName', trim(replace(replace(readfile('_param_name.txt'), char(13), ''), char(10), ''))),
  ('ts',        trim(replace(replace(readfile('_ts.time'),        char(13), ''), char(10), '')));

-- 1) Keep the pre-upgrade value, needed only when the trigger is missing
INSERT INTO _ctx (k, v)
SELECT 'oldValue', c.Value
  FROM Config c
 WHERE c.ParamName = (SELECT v FROM _ctx WHERE k = 'paramName');

-- 2) Overwrite Config.Value with ViewPluginConfig.json
--    (the trigger writes the old value into ConfigHistory here)
UPDATE Config
   SET Value      = CAST(readfile('ViewPluginConfig.json') AS TEXT),
       UpdateTime = datetime('now', 'localtime')
 WHERE ParamName = (SELECT v FROM _ctx WHERE k = 'paramName');

SELECT 'Config updated rows = ' || changes();

-- 3) Stamp the history row just written by the trigger with the upgrade
--    timestamp, making it the rollback anchor
UPDATE ConfigHistory
   SET EntryTime = (SELECT v FROM _ctx WHERE k = 'ts')
 WHERE Id = (SELECT MAX(h.Id)
               FROM ConfigHistory h
              WHERE h.ParamId = (SELECT c.Id
                                   FROM Config c
                                  WHERE c.ParamName = (SELECT v FROM _ctx WHERE k = 'paramName')))
   AND EXISTS (SELECT 1 FROM sqlite_master
                WHERE type = 'trigger' AND name = 'ConfigParamChanged');

-- 4) Fallback: no trigger, write the anchor row ourselves
INSERT INTO ConfigHistory (ParamId, ChangeRecord, EntryTime)
SELECT c.Id, (SELECT v FROM _ctx WHERE k = 'oldValue'), (SELECT v FROM _ctx WHERE k = 'ts')
  FROM Config c
 WHERE c.ParamName = (SELECT v FROM _ctx WHERE k = 'paramName')
   AND NOT EXISTS (SELECT 1 FROM sqlite_master
                    WHERE type = 'trigger' AND name = 'ConfigParamChanged');

COMMIT;
