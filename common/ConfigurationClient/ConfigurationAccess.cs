using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Grpc.Net.Client;
using Findy.ConfigurationService;
using System.Text.Json;
using System.Text.Json.Serialization;
using static Findy.ConfigurationClient.IConfigurationAccess;
using static Findy.ConfigurationService.ConfigurationService;

namespace Findy.ConfigurationClient
{
    /// <summary>
    /// Provides a access channel for ConfigurationService
    /// 
    /// </summary>
    public class ConfigurationAccess : IConfigurationAccess
    {
        string instrument;
        readonly ConfigurationServiceClient _Client;
        public ConfigDicts? CfgDicts { get; }

        public ConfigurationAccess()
        {
            var httpClientHandler = new HttpClientHandler
            {
                ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator
            };
            var httpClient = new HttpClient(httpClientHandler);

            string address = "https://localhost:7085";
            var startupConfig = StartupConfiguration.StartupConfiguration.Load();
            if (startupConfig?.ConfigurationService != null)
            {
                address = $"{startupConfig?.ConfigurationService.IpAddress}:{startupConfig?.ConfigurationService.Port}";
            }
            instrument = StartupConfiguration.StartupConfiguration.Instrument;

            var _Channel = GrpcChannel.ForAddress(address, new GrpcChannelOptions { HttpClient = httpClient });
            _Client = new ConfigurationServiceClient(_Channel);

            CfgDicts = GetParam<ConfigDicts>("ConfigDicts");
        }

        public JsonSerializerOptions JsonSerializerOptions { get; set; } = new()
        {
            Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
            WriteIndented = true
        };

        public List<T>? GetParams<T>(string paramName, CategoryType category = CategoryType.System, bool addIfAbsence = true, List<T>? defaultValue = default)
        {
            GetParamsRequest request = new()
            {
                ParamName = paramName,
                Category = category
            };

            var header = new Metadata
            {
                { nameof(instrument), instrument }
            };
            GetParamsReply? reply = _Client.GetParams(request, header);
            if (!(reply?.ParamList?.Count > 0) && addIfAbsence)
            {
                AddParameter(paramName, defaultValue, DataType.String, category);
                return defaultValue;
            }

            var type = typeof(T);
            var configs = new List<T>();
            if (!string.IsNullOrEmpty(type.FullName))
            {
                reply.ParamList.ToList().ForEach(param =>
                {
                    var config = JsonSerializer.Deserialize<List<T>>(param.ValueS, JsonSerializerOptions);
                    config?.ForEach(p => configs.Add(p));
                });
            }
            else
            {
                reply.ParamList.ToList().ForEach(param =>
                {
                    var tParam = (T)Convert.ChangeType(param.ValueS, typeof(T));
                    if (tParam != null)
                        configs.Add(tParam);
                });
            }

            return configs;
        }
        
        public void AddParameter(string pName, object val, DataType dataType, CategoryType categoryType)
        {
            var ser = JsonSerializer.Serialize(val, new JsonSerializerOptions { WriteIndented = true, IncludeFields = true });

            var ap = new AddParamRequest
            {
                ParamName = pName,
                Value = ser,
                Datatype = dataType,
                Category = categoryType
            };
            _Client.AddParam(ap);
        }

        public List<AtomicParam>? GetParams(CategoryType category)
        {
            var request = new GetParamsRequest
            {
                Category = category
            };

            var header = new Metadata
            {
                { nameof(instrument), instrument }
            };
            var reply = _Client.GetParams(request, header);

            return reply?.ParamList.ToList();
        }

        public T? GetParam<T>(string paramName, CategoryType category = CategoryType.System, bool addIfAbsence = true, T? defaultValue = default)
        {
            var request = new GetParamsRequest
            {
                ParamName = paramName,
                Category = category
            };

            var header = new Metadata
            {
                { nameof(instrument), instrument }
            };
            GetParamsReply? reply = _Client.GetParams(request, header);
            if (!(reply?.ParamList?.Count > 0) && addIfAbsence)
            {
                AddParameter(paramName, defaultValue, DataType.String, category);
                return defaultValue;
            }

            var type = typeof(T);
            if (!string.IsNullOrEmpty(type.FullName) && (type.FullName.Contains("Findy") || type.FullName.StartsWith("System.Collections.Generic") || type.FullName.StartsWith("System.Collections.Concurrent")))
            {
                return JsonSerializer.Deserialize<T>(reply.ParamList[0].ValueS, JsonSerializerOptions);
            }

            return (T)Convert.ChangeType(reply.ParamList[0].ValueS, typeof(T));
        }

        public List<CategoryType>? GetCategories()
        {
            var request = new Empty();
            var header = new Metadata
            {
                { nameof(instrument), instrument }
            };
            var reply = _Client.GetCategories(request, header);

            return reply?.Categories.ToList();
        }

        public void SetInstrument(string instrument)
        {
            this.instrument = instrument;
        }

        public void SetParamValue<T>(string paramName, T paramValue, CategoryType category = CategoryType.System)
        {
            string value;

            var type = typeof(T);
            if (!string.IsNullOrEmpty(type.FullName) && (type.FullName.Contains("Findy") || type.FullName.StartsWith("System.Collections.Generic")))
            {
                value = JsonSerializer.Serialize(paramValue, JsonSerializerOptions);
            }
            else
            {
                value = (string)Convert.ChangeType(paramValue, typeof(T));
            }

            var request = new SetParamValueRequest
            {
                ParamName = paramName,
                Value = value,
                Category = category
            };

            var header = new Metadata
            {
                { nameof(instrument), instrument }
            };
            _Client.SetParamValue(request, header);
        }

        /// <summary>
        /// Subscribe to the parameter update notification and register callback.
        /// </summary>
        /// <param name="category"></param>
        /// <param name="paramName"></param>
        /// <param name="cb"></param>
        /// <returns></returns>
        public async Task SubscribeParamUpdate(CategoryType category, string paramName, Action<string, string> cb)
        {
            if (cb is null)
            {
                return;
            }

            var header = new Metadata
            {
                { nameof(instrument), instrument }
            };
            SubscribeParamRequest request = new();
            request.Categories.Add(category);
            using AsyncServerStreamingCall<AtomicParam> streaming = _Client.SubscribeParam(request, header);
            while (await streaming.ResponseStream.MoveNext())
            {
                AtomicParam update = streaming.ResponseStream.Current;
                if (update.ParamName.Equals(paramName))
                {
                    cb(paramName, update.ValueS);
                }
                else
                {
                    string[] items = update.ParamName.Split('_');
                    if (items.Length == 2 && items[1].Equals(paramName))
                    {
                        cb(items[0], update.ValueS);
                    }
                }
            }
        }
    }
}