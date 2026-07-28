namespace Findy.Common.Caching.ToSqlite
{
    public class DBTypeMap
    {
        public static string GetDbType(Type type)
        {
            if (TypeMapArray.TryGetValue(type, out var dbType))
                return dbType;
            throw new Exception($"unsurport type ({type}) to convert to DBType");
        }

        private static Dictionary<Type, string> TypeMapArray = new()
        {
            [typeof(byte)] = "CHAR",
            [typeof(sbyte)] = "CHAR",
            [typeof(short)] = "INT",
            [typeof(ushort)] = "INT",
            [typeof(int)] = "INT",
            [typeof(uint)] = "INT",
            [typeof(long)] = "INT64",
            [typeof(ulong)] = "INT64",
            [typeof(float)] = "FLOAT",
            [typeof(double)] = "DOUBLE",
            [typeof(decimal)] = "DECIMAL",
            [typeof(bool)] = "BOOLEAN",
            [typeof(string)] = "VARCHAR(150)",
            [typeof(char)] = "CHAR",
            [typeof(Guid)] = "GUID",
            [typeof(DateTime)] = "DATETIME",

            [typeof(byte?)] = "CHAR",
            [typeof(sbyte?)] = "CHAR",
            [typeof(short?)] = "INT",
            [typeof(ushort?)] = "INT",
            [typeof(int?)] = "INT",
            [typeof(uint?)] = "INT",
            [typeof(long?)] = "INT64",
            [typeof(ulong?)] = "INT64",
            [typeof(float?)] = "FLOAT",
            [typeof(double?)] = "DOUBLE",
            [typeof(decimal?)] = "DECIMAL",
            [typeof(bool?)] = "BOOLEAN",
            [typeof(char?)] = "CHAR",
            [typeof(Guid?)] = "GUID",
            [typeof(DateTime?)] = "DATETIME",
        };
    }
}