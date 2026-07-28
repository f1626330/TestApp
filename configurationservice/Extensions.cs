using Findy.Common;
using Findy.Common.Caching.Models;

namespace Findy.ConfigurationService
{
    /// <summary>
    /// Provides implementation for the extension methods
    /// 
    /// Author: Findy.Zhou
    /// </summary>
    public static class Extensions
    {
        public static bool VerifyData(this AddParamRequest rv, string instrument)
        {
            bool ret = true;
            var cc = rv.ToConfigCacheEntity(instrument);
            var av = cc.ToConfigAtomicValue();
            ret &= !string.IsNullOrEmpty(av.ParamName);
            ret &= !string.IsNullOrEmpty(av.Category.ToString());
            ret &= !string.IsNullOrEmpty(av.Instrument);
            ret &= !av.IsNull;

            return ret;
        }

        public static ConfigCache ToConfigCacheEntity(this AddParamRequest rv, string instrument)
        {
            var entity = new ConfigCache
            {
                ParamName = rv.ParamName,
                Category = rv.Category.ToString(),
                DateType = rv.Datatype.ToString(),
                Value = rv.Value,
                DefaultValue = rv.DefaultValue,
                Hidden = rv.Hidden,
                Readonly = rv.Readonly,
                Instrument = instrument
            };
            return entity;
        }

        public static AtomicParam ToConfigAtomicValue(this ConfigCache cc)
        {
            var entity = new AtomicParam { ValueS = cc.Value };
            if (cc.DateType == DataType.Bool.ToString() && bool.TryParse(cc.Value, out bool bvalue))
            {
                entity.ValueB = bvalue;
                entity.Datatype = DataType.Bool;
            }
            else if (cc.DateType == DataType.Int32.ToString() && int.TryParse(cc.Value, out int ivalue))
            {
                entity.ValueI = ivalue;
                entity.Datatype = DataType.Int32;
            }
            else if (cc.DateType == DataType.Float.ToString() && float.TryParse(cc.Value, out float fvalue))
            {
                entity.ValueF = fvalue;
                entity.Datatype = DataType.Float;
            }
            else if (cc.DateType == DataType.Double.ToString() && double.TryParse(cc.Value, out double dvalue))
            {
                entity.ValueD = dvalue;
                entity.Datatype = DataType.Double;
            }
            else if (cc.DateType == DataType.String.ToString() && !string.IsNullOrEmpty(cc.Value))
            {
                entity.ValueS = cc.Value;
                entity.Datatype = DataType.String;
            }
            else
            {
                entity.IsNull = true;
            }

            entity.ParamName = cc.ParamName;
            entity.Category = (CategoryType)Enum.Parse(typeof(CategoryType), cc.Category, true);
            entity.IsHidden = cc.Hidden;
            entity.IsReadonly = cc.Readonly;
            entity.Id = cc.Id;
            entity.Instrument = cc.Instrument;

            return entity;
        }

        public static void SetErrorCode(this ResultReply rr, EventCode errorCode)
        {
            rr.ErrorCode = errorCode;

            // Should be lookup a resource file to get the ErrorMessage for the ErrorCode
            // TBD: 
        }

    }
}
