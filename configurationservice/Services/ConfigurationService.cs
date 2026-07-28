using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Findy.Common;
using Findy.Common.Caching;
using Findy.Common.Caching.Models;
using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;

namespace Findy.ConfigurationService.Services
{
    /// <summary>
    /// Provides implementation for the rpc methods(ConfigurationService.proto)
    /// </summary>
    public class ConfigurationService : Findy.ConfigurationService.ConfigurationService.ConfigurationServiceBase
    {
        readonly ILogger _Logger;
        private const string AccessID = "AccessID";
        private static ConcurrentDictionary<int, AtomicParam> atomicValueDict = new();
        private static ConcurrentDictionary<string, Channel<AtomicParam>> topicSubscriberAtomicValueDict = new();
        private JsonSerializerOptions JsonSerializerOptions { get; set; } = new() { WriteIndented = true };
        public ConfigurationService(ILogger<ConfigurationService> logger)
        {
            _Logger = logger;
            RecordSoftwareVersion();
        }

        public override Task<ResultReply> AddParam(AddParamRequest request, ServerCallContext context)
        {
            var ret = new ResultReply { ErrorCode = EventCode.Unknown };
            try
            {
                checkAccessId(context);
                var instrument = getInstrumentName(context);

                if (!request.VerifyData(instrument))
                {
                    ret.ErrorCode = EventCode.ConfigInvalidData;
                    return Task.FromResult(ret);
                }

                var entity = request.ToConfigCacheEntity(instrument);
                var cachedEntity = ConfigCacheMgr.SqliteCache.FirstOrDefault(p => p.ParamName.ToLower() == entity.ParamName.ToLower()
                                                                                    && p.Category.ToLower() == entity.Category.ToLower()
                                                                                    && p.Instrument.ToLower() == entity.Instrument.ToLower());
                if (cachedEntity is not null)
                {
                    ret.ErrorCode = EventCode.ConfigAddExistingParam;
                    return Task.FromResult(ret);
                }

                if (ConfigCacheMgr.SqliteCache.InsertOrUpdate(entity))
                {
                    ret.ErrorCode = EventCode.Success;
                    AddOrUpdate(entity.ToConfigAtomicValue());
                }
            }
            catch (Exception ex)
            {
                ret.ErrorCode = EventCode.Unknown;
                _Logger.LogError(ex, "Failed AddAtomicValue({request},{context})", request, context);
            }

            return Task.FromResult(ret);
        }

        public override Task<GetParamsReply> GetParams(GetParamsRequest request, ServerCallContext context)
        {
            var result = new GetParamsReply();
            try
            {
                checkAccessId(context);
                var instrument = getInstrumentName(context);

                var predicate = PredicateBuilder.GetTrue<ConfigCache>();
                if (!string.IsNullOrEmpty(instrument)) predicate = predicate.And(p => p.Instrument.ToLower() == instrument.ToLower());
                if (!string.IsNullOrEmpty(request.ParamName)) predicate = predicate.And(p => p.ParamName.ToLower() == request.ParamName.ToLower());
                if (!string.IsNullOrEmpty(request.Category.ToString())) predicate = predicate.And(p => p.Category.ToLower() == request.Category.ToString().ToLower());
                var entitys = ConfigCacheMgr.SqliteCache.GetList(predicate);
                entitys?.ForEach(obj =>
                {
                    result.ParamList.Add(obj.ToConfigAtomicValue());
                });
            }
            catch (Exception ex)
            {
                _Logger.LogError(ex, "Failed GetAtomicValues({request},{context})", request, context);
            }

            return Task.FromResult(result);
        }

        public override async Task SubscribeParam(SubscribeParamRequest request, IServerStreamWriter<AtomicParam> responseStream, ServerCallContext context)
        {
            try
            {
                checkAccessId(context);
                var instrument = getInstrumentName(context).ToLower();
                _Logger.LogInformation("Subscribe param from instrument: {instrument}, request: {request}", instrument, request);

                // We need to send something out the channel when it is opened or it will timeout.
                var predicate = PredicateBuilder.GetFalse<ConfigCache>();
                request?.Categories.ToList().ForEach(tp =>
                {
                    predicate = predicate.Or(it => it.Category.ToString().ToLower() == tp.ToString().ToLower());
                });
                if (!string.IsNullOrEmpty(instrument))
                {
                    predicate = predicate.And(p => p.Instrument.ToLower() == instrument);
                }
                var entitys = ConfigCacheMgr.SqliteCache.GetList(predicate);
                entitys?.ForEach(obj =>
                {
                    AddOrUpdate(obj.ToConfigAtomicValue());
                });

                if (!string.IsNullOrEmpty(instrument) && topicSubscriberAtomicValueDict.TryGetValue(instrument, out Channel<AtomicParam>? value))
                {
                    while (!context.CancellationToken.IsCancellationRequested)
                    {
                        var atomicValue = await value.Reader.ReadAsync(context.CancellationToken).ConfigureAwait(false);
                        await responseStream.WriteAsync(atomicValue, context.CancellationToken).ConfigureAwait(false);
                    }
                }
            }
            catch (Exception ex)
            {
                if (ex is OperationCanceledException)
                {
                    _Logger.LogWarning("Subscribe param stream on the request:{request} is cancelled.", request);
                }
                else
                {
                    _Logger.LogError(ex, "Failure occurred on the subscribe param stream for the request:{request}", request);
                }
            }
        }

        public override Task<ResultReply> SetParamValue(SetParamValueRequest request, ServerCallContext context)
        {
            var ret = new ResultReply { ErrorCode = EventCode.Success };
            try
            {
                checkAccessId(context);
                var instrument = getInstrumentName(context);

                var entity = ConfigCacheMgr.SqliteCache.FirstOrDefault(p => p.ParamName.ToLower() == request.ParamName.ToLower()
                                                                            && p.Category.ToLower() == request.Category.ToString().ToLower()
                                                                            && p.Instrument.ToLower() == instrument.ToLower());
                if (entity is null)
                {
                    ret.ErrorCode = EventCode.ConfigSetUnknownParam;
                    return Task.FromResult(ret);
                }

                if (entity.Value != request.Value)
                {
                    entity.Value = request.Value;
                    if (ConfigCacheMgr.SqliteCache.Update(entity))
                    {
                        ret.ErrorCode = EventCode.Success;
                        AddOrUpdate(entity.ToConfigAtomicValue());
                    }
                }
            }
            catch (Exception ex)
            {
                ret.ErrorCode = EventCode.Unknown;
                _Logger.LogError(ex, "Failed SetAtomicValue({request},{context})", request, context);
            }

            return Task.FromResult(ret);
        }

        public override Task<ResultReply> SetParamDefaultValue(SetParamValueRequest request, ServerCallContext context)
        {
            var ret = new ResultReply { ErrorCode = EventCode.Success };
            try
            {
                checkAccessId(context);
                var instrument = getInstrumentName(context);

                var entity = ConfigCacheMgr.SqliteCache.FirstOrDefault(p => p.ParamName.ToLower() == request.ParamName.ToLower()
                                                                            && p.Category.ToLower() == request.Category.ToString().ToLower()
                                                                            && p.Instrument.ToLower() == instrument.ToLower());
                if (entity is null)
                {
                    ret.ErrorCode = EventCode.ConfigSetUnknownParam;
                    return Task.FromResult(ret);
                }

                if (entity.DefaultValue != request.Value)
                {
                    entity.DefaultValue = request.Value;
                    if (ConfigCacheMgr.SqliteCache.Update(entity))
                    {
                        ret.ErrorCode = EventCode.Success;
                        AddOrUpdate(entity.ToConfigAtomicValue());
                    }
                }
            }
            catch (Exception ex)
            {
                ret.ErrorCode = EventCode.Unknown;
                _Logger.LogError(ex, "Failed SetAtomicDefaultValue({request},{context})", request, context);
            }

            return Task.FromResult(ret);
        }

        public override Task<ResultReply> SetParamDeleted(SetParamAccessRequest request, ServerCallContext context)
        {
            var ret = new ResultReply { ErrorCode = EventCode.Success };
            try
            {
                checkAccessId(context);
                var instrument = getInstrumentName(context);

                var entity = ConfigCacheMgr.SqliteCache.FirstOrDefault(p => p.ParamName.ToLower() == request.ParamName.ToLower()
                                                                            && p.Category.ToLower() == request.Category.ToString().ToLower()
                                                                            && p.Instrument.ToLower() == instrument.ToLower());
                if (entity is null)
                {
                    ret.ErrorCode = EventCode.ConfigSetUnknownParam;
                    return Task.FromResult(ret);
                }

                if (entity.Deleted != request.Value)
                {
                    entity.Deleted = request.Value;
                    if (ConfigCacheMgr.SqliteCache.Update(entity))
                    {
                        ret.ErrorCode = EventCode.Success;
                        AddOrUpdate(entity.ToConfigAtomicValue());
                    }
                }
            }
            catch (Exception ex)
            {
                ret.ErrorCode = EventCode.Unknown;
                _Logger.LogError(ex, "Failed SetAtomicValueDeleted({request},{context})", request, context);
            }

            return Task.FromResult(ret);
        }

        public override Task<ResultReply> SetParamHidden(SetParamAccessRequest request, ServerCallContext context)
        {
            var ret = new ResultReply { ErrorCode = EventCode.Success };
            try
            {
                checkAccessId(context);
                var instrument = getInstrumentName(context);

                var entity = ConfigCacheMgr.SqliteCache.FirstOrDefault(p => p.ParamName.ToLower() == request.ParamName.ToLower()
                                                                            && p.Category.ToLower() == request.Category.ToString().ToLower()
                                                                            && p.Instrument.ToLower() == instrument.ToLower());
                if (entity is null)
                {
                    ret.ErrorCode = EventCode.ConfigSetUnknownParam;
                    return Task.FromResult(ret);
                }

                if (entity.Hidden != request.Value)
                {
                    entity.Hidden = request.Value;
                    if (ConfigCacheMgr.SqliteCache.Update(entity))
                    {
                        ret.ErrorCode = EventCode.Success;
                        AddOrUpdate(entity.ToConfigAtomicValue());
                    }
                }
            }
            catch (Exception ex)
            {
                ret.ErrorCode = EventCode.Unknown;
                _Logger.LogError(ex, "Failed SetAtomicValueHidden({request},{context})", request, context);
            }

            return Task.FromResult(ret);
        }

        public override Task<ResultReply> SetParamReadonly(SetParamAccessRequest request, ServerCallContext context)
        {
            var ret = new ResultReply { ErrorCode = EventCode.Success };
            try
            {
                checkAccessId(context);
                var instrument = getInstrumentName(context);

                var entity = ConfigCacheMgr.SqliteCache.FirstOrDefault(p => p.ParamName.ToLower() == request.ParamName.ToLower()
                                                                            && p.Category.ToLower() == request.Category.ToString().ToLower()
                                                                            && p.Instrument.ToLower() == instrument.ToLower());
                if (entity is null)
                {
                    ret.ErrorCode = EventCode.ConfigSetUnknownParam;
                    return Task.FromResult(ret);
                }

                if (entity.Readonly != request.Value)
                {
                    entity.Readonly = request.Value;
                    if (ConfigCacheMgr.SqliteCache.Update(entity))
                    {
                        ret.ErrorCode = EventCode.Success;
                        AddOrUpdate(entity.ToConfigAtomicValue());
                    }
                }
            }
            catch (Exception ex)
            {
                ret.ErrorCode = EventCode.Unknown;
                _Logger.LogError(ex, "Failed SetAtomicValueReadonly({request},{context})", request, context);
            }

            return Task.FromResult(ret);
        }

        public override Task<GetCategoriesReply> GetCategories(Empty request, ServerCallContext context)
        {
            var result = new GetCategoriesReply();
            try
            {
                checkAccessId(context);
                var instrument = getInstrumentName(context);

                var predicate = PredicateBuilder.GetTrue<ConfigCache>();
                if (!string.IsNullOrEmpty(instrument)) predicate = predicate.And(p => p.Instrument.ToLower() == instrument.ToLower());
                var entitys = ConfigCacheMgr.SqliteCache.GetList(predicate);
                entitys?.ForEach(obj =>
                {
                    var category = (CategoryType)System.Enum.Parse(typeof(CategoryType), obj.Category, true);
                    if (!result.Categories.Contains(category))
                    {
                        result.Categories.Add(category);
                    }
                });
            }
            catch (Exception ex)
            {
                _Logger.LogError(ex, "Failed GetCategories({request},{context})", request, context);
            }

            return Task.FromResult(result);
        }

        public override Task<GetInstrumentsReply> GetInstruments(Empty request, ServerCallContext context)
        {
            var result = new GetInstrumentsReply();
            try
            {
                checkAccessId(context);

                var entitys = ConfigCacheMgr.SqliteCache.GetAll();
                entitys?.ForEach(obj =>
                {
                    if (!result.Instruments.Contains(obj.Instrument))
                    {
                        result.Instruments.Add(obj.Instrument);
                    }
                });
            }
            catch (Exception ex)
            {
                _Logger.LogError(ex, "Failed GetInstruments({request},{context})", request, context);
            }

            return Task.FromResult(result);
        }

        private static void AddOrUpdate(AtomicParam av)
        {
            atomicValueDict.AddOrUpdate(av.Id, av, (key, value) => av);
            if (!topicSubscriberAtomicValueDict.ContainsKey(av.Instrument.ToLower()))
            {
                topicSubscriberAtomicValueDict.TryAdd(av.Instrument.ToLower(), Channel.CreateUnbounded<AtomicParam>());
            }
            foreach (var key in topicSubscriberAtomicValueDict.Keys)
            {
                topicSubscriberAtomicValueDict[key].Writer.TryWrite(av);
            }
        }

        /// <summary>
        /// Get and check a request's AccessID
        /// </summary>
        /// <param name="context"></param>
        /// <returns></returns>
        /// <exception cref="MemberAccessException"></exception>
        private static void checkAccessId(ServerCallContext context)
        {
            // Here should be invoke the service certificate verification
            // TBD @Findy.Zhou 2023/08/17

            if (context != null)
            {
                string accessKey = context.RequestHeaders.GetValue(AccessID.ToLower());
                //if (accessKey is null || !topicSubscriberAtomicValueDict.ContainsKey(accessKey))
                //{
                //    throw new MemberAccessException($"Failed to check access credential:{accessKey}");
                //}
            }
        }

        /// <summary>
        /// Get InstrumentName from ServerCallContext
        /// </summary>
        /// <param name="context"></param>
        /// <returns></returns>
        private static string getInstrumentName(ServerCallContext context)
        {
            string ret = "SeqQ200";
            if (context != null)
            {
                var instrument = context.RequestHeaders.GetValue("instrument");
                if (!string.IsNullOrEmpty(instrument))
                {
                    ret = instrument;
                }
                // TODO: When multiple instruments need to be distinguished, the user needs to be reminded to specify the instrument.
            }

            return ret;
        }

        private void RecordSoftwareVersion()
        {
            try
            {
                var appName = Assembly.GetExecutingAssembly().GetName();
                var gitHash = Assembly.GetExecutingAssembly().GetCustomAttributes(typeof(AssemblyInformationalVersionAttribute), false) as AssemblyInformationalVersionAttribute[];
                if (appName.Name != null && appName.Version != null)
                {
                    var version = appName.Version;
                    string strVersion = $"{appName.Version.Major}.{appName.Version.Minor}.{appName.Version.Build}";
#if DEBUG
                    if (gitHash?.Length > 0 && !string.IsNullOrEmpty(gitHash[0].InformationalVersion))
                    {
                        strVersion = $"{appName.Version.Major}.{appName.Version.Minor}.{appName.Version.Build}-{gitHash[0].InformationalVersion}";
                    }
#endif
                    var getReq = new GetParamsRequest
                    {
                        ParamName = "Version",
                        Category = CategoryType.System
                    };
                    var verParam = GetParams(getReq, null);
                    if (verParam != null && verParam.Result.ParamList.Count > 0)
                    {
                        bool needUpdate = false;
                        var options = new JsonSerializerOptions
                        {
                            Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
                        };
                        var versions = JsonSerializer.Deserialize<Dictionary<string, string>>(verParam.Result.ParamList[0].ValueS, options);
                        if (versions != null && versions.TryGetValue(appName.Name, out string? value))
                        {
                            if (!value.Equals(strVersion))
                            {
                                needUpdate = true;
                                versions[appName.Name] = strVersion;
                            }
                        }
                        else
                        {
                            needUpdate = true;
                            versions ??= [];
                            versions.Add(appName.Name, strVersion);
                        }
                        if (needUpdate)
                        {
                            var strVersions = JsonSerializer.Serialize(versions, JsonSerializerOptions);
                            var setReq = new SetParamValueRequest
                            {
                                ParamName = getReq.ParamName,
                                Category = CategoryType.System,
                                Value = strVersions
                            };
                            SetParamValue(setReq, null);
                        }
                    }
                    else
                    {
                        var versions = new Dictionary<string, string>
                        {
                            { appName.Name, strVersion }
                        };
                        var strVersions = JsonSerializer.Serialize(versions, JsonSerializerOptions);
                        var addReq = new AddParamRequest
                        {
                            ParamName = "Version",
                            Category = CategoryType.System,
                            Datatype = DataType.String,
                            Value = strVersions,
                            Readonly = true
                        };

                        AddParam(addReq, null);
                    }
                }
            }
            catch (Exception ex)
            {
                _Logger.LogError(ex, "Failed to record software version");
            }
        }
    }
}