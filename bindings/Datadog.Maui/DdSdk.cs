/*
 * Unless explicitly stated otherwise all files in this repository are licensed under the Apache License Version 2.0.
 * This product includes software developed at Datadog (https://www.datadoghq.com/).
 * Copyright 2026-Present Datadog, Inc.
 */

#if ANDROID
using NativeDatadogWrapper = Datadog.Android.Binding.DatadogWrapper;
#elif IOS
using Foundation;
using NativeDatadogWrapper = Datadog.iOS.Binding.DatadogWrapper;
#endif
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Datadog.Maui.Configuration;

namespace Datadog.Maui
{
    public static class DdSdk
    {
        internal interface INativeBridge
        {
            bool Initialize(
                string clientToken,
                string environment,
                string? service,
                string site,
                string verbosity,
                string trackingConsent,
                string? batchSize,
                string? uploadFrequency,
                string? batchProcessingLevel,
                Dictionary<string, object>? proxyConfiguration,
                Dictionary<string, object>? firstPartyHosts,
                bool nativeCrashReportEnabled,
                Dictionary<string, object>? additionalConfiguration);

            void SetTrackingConsent(string consent);
            void AddAttribute(string key, object value);
            void AddAttributes(Dictionary<string, object> attributes);
            void RemoveAttribute(string key);
            void RemoveAttributes(List<string> keys);
            void SetUserInfo(string id, string? name, string? email, Dictionary<string, object> extraInfo);
            void AddUserExtraInfo(Dictionary<string, object> extraInfo);
            void ClearUserInfo();
            void SetAccountInfo(string id, string? name, Dictionary<string, object> extraInfo);
            void AddAccountExtraInfo(Dictionary<string, object> extraInfo);
            void ClearAccountInfo();
            void Flush();
        }

        internal static DdSdkConfiguration? Configuration { get; private set; }

        /// <summary>
        /// Copy of <see cref="DdSdkConfiguration.FirstPartyHosts"/> taken at <see cref="Initialize"/>,
        /// the list the native SDKs were given. The C# resource tracker reads this rather than the
        /// caller's (mutable) configuration, so hosts added after initialization can't make it trace
        /// requests the native layer doesn't know about (e.g. Android's view trace-rate gate).
        /// </summary>
        internal static List<FirstPartyHost>? FirstPartyHosts { get; private set; }

        internal static INativeBridge? testBridge;
        private static readonly ConcurrentDictionary<string, object> _globalAttributes = new();
        private static readonly object _userInfoLock = new();
        private static DdUserInfo? _userInfo;
        private static readonly object _accountInfoLock = new();
        private static DdAccountInfo? _accountInfo;

        public static bool Initialize(DdSdkConfiguration config)
        {
            Configuration = config;
            FirstPartyHosts = config.FirstPartyHosts?
                .Select(h => new FirstPartyHost
                {
                    Match = h.Match,
                    HeaderTypes = new List<TracingHeaderType>(h.HeaderTypes ?? new List<TracingHeaderType>()),
                })
                .ToList();
            InternalLog.Verbosity = config.Verbosity;

            // Convert enums to lowercase strings for native bridge
            var verbosity = (config.Verbosity ?? SdkVerbosity.ERROR).ToString().ToLowerInvariant();
            var site = ConvertSite(config.Site);
            var trackingConsent = ConvertTrackingConsent(config.TrackingConsent);
            var batchSize = config.BatchSize?.ToString().ToLowerInvariant();
            var uploadFrequency = config.UploadFrequency?.ToString().ToLowerInvariant();
            var batchProcessingLevel = config.BatchProcessingLevel?.ToString().ToLowerInvariant();

            InternalLog.Log(
                $"DdSdk.Initialize called with env={config.Environment}, site={site}, consent={trackingConsent}",
                SdkVerbosity.DEBUG
            );

            var mergedConfig = BuildAdditionalConfiguration(
                config.AdditionalConfiguration,
                config.Version,
                config.VersionSuffix
            );

            var proxyConfig = ConvertProxyConfiguration(config.ProxyConfiguration);

            // Convert first-party hosts to a flat dictionary: host -> comma-separated header types
            Dictionary<string, object>? firstPartyHosts = null;
            if (FirstPartyHosts != null && FirstPartyHosts.Count > 0)
            {
                firstPartyHosts = BuildFirstPartyHostsDictionary(FirstPartyHosts);
            }

            var sdkInitialized = false;

            if (testBridge is not null)
            {
                sdkInitialized = testBridge.Initialize(
                    config.ClientToken,
                    config.Environment,
                    config.Service,
                    site,
                    verbosity,
                    trackingConsent,
                    batchSize,
                    uploadFrequency,
                    batchProcessingLevel,
                    proxyConfig,
                    firstPartyHosts,
                    config.NativeCrashReportEnabled,
                    mergedConfig);
            }
            else
            {
#if ANDROID
            var context = global::Android.App.Application.Context;

            IDictionary<string, Java.Lang.Object>? androidConfig = null;
            if (mergedConfig != null)
            {
                androidConfig = ToJavaDictionary(mergedConfig);
            }

            IDictionary<string, Java.Lang.Object>? androidProxyConfig = null;
            if (proxyConfig != null)
            {
                androidProxyConfig = new Dictionary<string, Java.Lang.Object>();
                foreach (var kvp in proxyConfig)
                {
                    androidProxyConfig[kvp.Key] = kvp.Value switch
                    {
                        string s => new Java.Lang.String(s),
                        int i => Java.Lang.Integer.ValueOf(i),
                        bool b => Java.Lang.Boolean.ValueOf(b),
                        long l => Java.Lang.Long.ValueOf(l),
                        double d => Java.Lang.Double.ValueOf(d),
                        _ => new Java.Lang.String(kvp.Value?.ToString() ?? "")
                    };
                }
            }

            IDictionary<string, Java.Lang.Object>? androidHosts = null;
            if (firstPartyHosts != null)
            {
                androidHosts = new Dictionary<string, Java.Lang.Object>();
                foreach (var kvp in firstPartyHosts)
                {
                    androidHosts[kvp.Key] = new Java.Lang.String(kvp.Value?.ToString() ?? "");
                }
            }

            sdkInitialized = NativeDatadogWrapper.Initialize(
                context,
                config.ClientToken,
                config.Environment,
                config.Service,
                site,
                verbosity,
                trackingConsent,
                batchSize,
                uploadFrequency,
                batchProcessingLevel,
                androidProxyConfig,
                androidHosts,
                config.NativeCrashReportEnabled,
                androidConfig
            );
#elif IOS
                NSDictionary? iosConfig = null;
                if (mergedConfig != null)
                {
                    iosConfig = ToNSDictionary(mergedConfig);
                }

                NSDictionary? iosProxyConfig = null;
                if (proxyConfig != null)
                {
                    iosProxyConfig = NSDictionary.FromObjectsAndKeys(
                        proxyConfig.Values.Select(v => NSObject.FromObject(v)).ToArray(),
                        proxyConfig.Keys.Select(k => (NSObject)new NSString(k)).ToArray()
                    );
                }

                NSDictionary? iosHosts = null;
                if (firstPartyHosts != null)
                {
                    iosHosts = NSDictionary.FromObjectsAndKeys(
                        firstPartyHosts.Values.Select(v => NSObject.FromObject(v)).ToArray(),
                        firstPartyHosts.Keys.Select(k => (NSObject)new NSString(k)).ToArray()
                    );
                }

                sdkInitialized = NativeDatadogWrapper.Initialize(
                    config.ClientToken,
                    config.Environment,
                    config.Service,
                    site,
                    verbosity,
                    trackingConsent,
                    batchSize,
                    uploadFrequency,
                    batchProcessingLevel,
                    iosProxyConfig,
                    iosHosts,
                    config.NativeCrashReportEnabled,
                    iosConfig
                );
#endif
            }

            if (sdkInitialized)
            {
                ReportInitializationTelemetry(config);
            }

            InternalLog.Log($"DdSdk.Initialize completed: {sdkInitialized}", SdkVerbosity.INFO);
            return sdkInitialized;
        }

        private static void ReportInitializationTelemetry(DdSdkConfiguration config)
        {
            var fields = new Dictionary<string, object>
            {
                ["initializationType"] = "manual",
                ["useProxy"] = config.ProxyConfiguration != null,
                ["useFirstPartyHosts"] = config.FirstPartyHosts != null && config.FirstPartyHosts.Count > 0,
                ["trackNativeErrors"] = config.NativeCrashReportEnabled,
            };

            var mauiVersion = GetMauiVersion();
            if (mauiVersion != null)
            {
                fields["mauiVersion"] = mauiVersion;
            }

            InternalTelemetry.ReportConfiguration(fields);

            // Visible at INFO verbosity so the caller can confirm the configuration
            // telemetry call actually fired through the C# -> native bridge. The
            // native SDK still gates emission on telemetry + configurationTelemetry
            // samplers (see DdRumConfiguration.ConfigurationTelemetrySampleRate).
            var summary = string.Join(", ", fields.Select(kvp => $"{kvp.Key}={kvp.Value}"));
            InternalLog.Log($"DdSdk.ReportInitializationTelemetry sent: {summary}", SdkVerbosity.INFO);
        }

        private static string? GetMauiVersion()
        {
            try
            {
                return typeof(Microsoft.Maui.Controls.Application).Assembly.GetName().Version?.ToString();
            }
            catch
            {
                return null;
            }
        }

        public static void SetTrackingConsent(TrackingConsent consent)
        {
            var consentString = ConvertTrackingConsent(consent);

            InternalLog.Log(
                $"Setting tracking consent to {consentString}",
                SdkVerbosity.DEBUG
            );

            if (testBridge is not null)
            {
                testBridge.SetTrackingConsent(consentString);
                return;
            }

#if ANDROID
            NativeDatadogWrapper.SetTrackingConsent(consentString);
#elif IOS
            NativeDatadogWrapper.SetTrackingConsent(consentString);
#endif
        }

        /// <summary>
        /// Add a global attribute that will be attached to all future events.
        /// The attribute is stored both locally (for C#-level access) and on the native SDK.
        /// </summary>
        public static void AddAttribute(string key, object value)
        {
            InternalLog.Log($"DdSdk.AddAttribute: {key}", SdkVerbosity.DEBUG);

            _globalAttributes[key] = value;

            if (testBridge is not null)
            {
                testBridge.AddAttribute(key, value);
                return;
            }

#if ANDROID
            NativeDatadogWrapper.AddAttribute(key, ToJavaObject(value));
#elif IOS
            NativeDatadogWrapper.AddAttribute(key, ToNSObject(value));
#endif
        }

        /// <summary>
        /// Add multiple global attributes at once.
        /// Each attribute is stored both locally and on the native SDK.
        /// </summary>
        public static void AddAttributes(Dictionary<string, object> attributes)
        {
            InternalLog.Log($"DdSdk.AddAttributes: {attributes.Count} attributes", SdkVerbosity.DEBUG);

            foreach (var kvp in attributes)
            {
                _globalAttributes[kvp.Key] = kvp.Value;
            }

            if (testBridge is not null)
            {
                testBridge.AddAttributes(attributes);
                return;
            }

#if ANDROID
            NativeDatadogWrapper.AddAttributes(ToJavaDictionary(attributes));
#elif IOS
            NativeDatadogWrapper.AddAttributes(ToNSDictionary(attributes));
#endif
        }

        /// <summary>
        /// Remove a previously added global attribute.
        /// The attribute is removed both locally and from the native SDK.
        /// </summary>
        public static void RemoveAttribute(string key)
        {
            InternalLog.Log($"DdSdk.RemoveAttribute: {key}", SdkVerbosity.DEBUG);

            _globalAttributes.TryRemove(key, out _);

            if (testBridge is not null)
            {
                testBridge.RemoveAttribute(key);
                return;
            }

#if ANDROID
            NativeDatadogWrapper.RemoveAttribute(key);
#elif IOS
            NativeDatadogWrapper.RemoveAttribute(key);
#endif
        }

        /// <summary>
        /// Remove multiple global attributes at once.
        /// Each attribute is removed both locally and from the native SDK.
        /// </summary>
        public static void RemoveAttributes(List<string> keys)
        {
            InternalLog.Log($"DdSdk.RemoveAttributes: {keys.Count} keys", SdkVerbosity.DEBUG);

            foreach (var key in keys)
            {
                _globalAttributes.TryRemove(key, out _);
            }

            if (testBridge is not null)
            {
                testBridge.RemoveAttributes(keys);
                return;
            }

#if ANDROID
            NativeDatadogWrapper.RemoveAttributes(keys);
#elif IOS
            var iosArray = NSArray.FromStrings(keys.ToArray());
            NativeDatadogWrapper.RemoveAttributes(iosArray);
#endif
        }

        /// <summary>
        /// Returns a snapshot of all currently set global attributes.
        /// Returns a copy — mutations to the returned dictionary do not affect the SDK state.
        /// </summary>
        public static Dictionary<string, object> GetAttributes()
        {
            return new Dictionary<string, object>(_globalAttributes);
        }

        /// <summary>
        /// Clears all local attributes. For testing only.
        /// </summary>
        internal static void ClearAttributesForTesting()
        {
            _globalAttributes.Clear();
        }

        // ── User Info ────────────────────────────────────────

        public static void SetUserInfo(string id, string? name = null, string? email = null,
                                        Dictionary<string, object>? extraInfo = null)
        {
            InternalLog.Log($"DdSdk.SetUserInfo: id={id}", SdkVerbosity.DEBUG);

            var extra = extraInfo ?? new Dictionary<string, object>();

            lock (_userInfoLock)
            {
                _userInfo = new DdUserInfo
                {
                    Id = id,
                    Name = name,
                    Email = email,
                    ExtraInfo = extra.Count > 0 ? new Dictionary<string, object>(extra) : null
                };
            }

            if (testBridge is not null)
            {
                testBridge.SetUserInfo(id, name, email, extra);
                return;
            }

#if ANDROID
            NativeDatadogWrapper.SetUserInfo(id, name, email, ToJavaDictionary(extra));
#elif IOS
            NativeDatadogWrapper.SetUserInfo(id, name, email, ToNSDictionary(extra));
#endif
        }

        public static void AddUserExtraInfo(Dictionary<string, object> extraInfo)
        {
            InternalLog.Log($"DdSdk.AddUserExtraInfo: {extraInfo.Count} attributes", SdkVerbosity.DEBUG);

            lock (_userInfoLock)
            {
                if (_userInfo == null)
                {
                    InternalLog.Log("DdSdk.AddUserExtraInfo: No user set. Call SetUserInfo first.", SdkVerbosity.WARN);
                    return;
                }

                _userInfo.ExtraInfo ??= new Dictionary<string, object>();
                foreach (var kvp in extraInfo)
                {
                    _userInfo.ExtraInfo[kvp.Key] = kvp.Value;
                }
            }

            if (testBridge is not null)
            {
                testBridge.AddUserExtraInfo(extraInfo);
                return;
            }

#if ANDROID
            NativeDatadogWrapper.AddUserExtraInfo(ToJavaDictionary(extraInfo));
#elif IOS
            NativeDatadogWrapper.AddUserExtraInfo(ToNSDictionary(extraInfo));
#endif
        }

        public static void ClearUserInfo()
        {
            InternalLog.Log("DdSdk.ClearUserInfo", SdkVerbosity.DEBUG);

            lock (_userInfoLock)
            {
                _userInfo = null;
            }

            if (testBridge is not null)
            {
                testBridge.ClearUserInfo();
                return;
            }

#if ANDROID
            NativeDatadogWrapper.ClearUserInfo();
#elif IOS
            NativeDatadogWrapper.ClearUserInfo();
#endif
        }

        public static DdUserInfo? GetUserInfo()
        {
            lock (_userInfoLock)
            {
                if (_userInfo == null) return null;
                return new DdUserInfo
                {
                    Id = _userInfo.Id,
                    Name = _userInfo.Name,
                    Email = _userInfo.Email,
                    ExtraInfo = _userInfo.ExtraInfo != null
                        ? new Dictionary<string, object>(_userInfo.ExtraInfo)
                        : null
                };
            }
        }

        // ── Account Info ─────────────────────────────────────

        public static void SetAccountInfo(string id, string? name = null,
                                           Dictionary<string, object>? extraInfo = null)
        {
            InternalLog.Log($"DdSdk.SetAccountInfo: id={id}", SdkVerbosity.DEBUG);

            var extra = extraInfo ?? new Dictionary<string, object>();

            lock (_accountInfoLock)
            {
                _accountInfo = new DdAccountInfo
                {
                    Id = id,
                    Name = name,
                    ExtraInfo = extra.Count > 0 ? new Dictionary<string, object>(extra) : null
                };
            }

            if (testBridge is not null)
            {
                testBridge.SetAccountInfo(id, name, extra);
                return;
            }

#if ANDROID
            NativeDatadogWrapper.SetAccountInfo(id, name, ToJavaDictionary(extra));
#elif IOS
            NativeDatadogWrapper.SetAccountInfo(id, name, ToNSDictionary(extra));
#endif
        }

        public static void AddAccountExtraInfo(Dictionary<string, object> extraInfo)
        {
            InternalLog.Log($"DdSdk.AddAccountExtraInfo: {extraInfo.Count} attributes", SdkVerbosity.DEBUG);

            lock (_accountInfoLock)
            {
                if (_accountInfo == null)
                {
                    InternalLog.Log("DdSdk.AddAccountExtraInfo: No account set. Call SetAccountInfo first.", SdkVerbosity.WARN);
                    return;
                }

                _accountInfo.ExtraInfo ??= new Dictionary<string, object>();
                foreach (var kvp in extraInfo)
                {
                    _accountInfo.ExtraInfo[kvp.Key] = kvp.Value;
                }
            }

            if (testBridge is not null)
            {
                testBridge.AddAccountExtraInfo(extraInfo);
                return;
            }

#if ANDROID
            NativeDatadogWrapper.AddAccountExtraInfo(ToJavaDictionary(extraInfo));
#elif IOS
            NativeDatadogWrapper.AddAccountExtraInfo(ToNSDictionary(extraInfo));
#endif
        }

        public static void ClearAccountInfo()
        {
            InternalLog.Log("DdSdk.ClearAccountInfo", SdkVerbosity.DEBUG);

            lock (_accountInfoLock)
            {
                _accountInfo = null;
            }

            if (testBridge is not null)
            {
                testBridge.ClearAccountInfo();
                return;
            }

#if ANDROID
            NativeDatadogWrapper.ClearAccountInfo();
#elif IOS
            NativeDatadogWrapper.ClearAccountInfo();
#endif
        }

        public static DdAccountInfo? GetAccountInfo()
        {
            lock (_accountInfoLock)
            {
                if (_accountInfo == null) return null;
                return new DdAccountInfo
                {
                    Id = _accountInfo.Id,
                    Name = _accountInfo.Name,
                    ExtraInfo = _accountInfo.ExtraInfo != null
                        ? new Dictionary<string, object>(_accountInfo.ExtraInfo)
                        : null
                };
            }
        }

        /// <summary>
        /// Force the SDK to upload all buffered data immediately.
        /// </summary>
        /// <remarks>
        /// On Android this also shuts down the SDK's upload executors;
        /// the SDK should not be used after calling Flush() in the same
        /// process. Intended for end-of-test or end-of-process draining.
        /// </remarks>
        public static void Flush()
        {
            InternalLog.Log("DdSdk.Flush", SdkVerbosity.DEBUG);

            if (testBridge is not null)
            {
                testBridge.Flush();
                return;
            }

#if ANDROID
            NativeDatadogWrapper.Flush();
#elif IOS
            NativeDatadogWrapper.Flush();
#endif
        }

        internal static void ClearUserAndAccountInfoForTesting()
        {
            lock (_userInfoLock) { _userInfo = null; }
            lock (_accountInfoLock) { _accountInfo = null; }
        }

        internal static string ConvertSite(DatadogSite site) => site switch
        {
            DatadogSite.Us1 => "us1",
            DatadogSite.Us3 => "us3",
            DatadogSite.Us5 => "us5",
            DatadogSite.Eu1 => "eu1",
            DatadogSite.Ap1 => "ap1",
            DatadogSite.Ap2 => "ap2",
            DatadogSite.Us1Fed => "us1_fed",
            _ => "us1"
        };

        internal static string ConvertTrackingConsent(TrackingConsent consent) => consent switch
        {
            TrackingConsent.Granted => "granted",
            TrackingConsent.NotGranted => "not_granted",
            TrackingConsent.Pending => "pending",
            _ => "pending"
        };

        internal static string ConvertProxyType(ProxyType type) => type switch
        {
            ProxyType.Http => "http",
            ProxyType.Https => "https",
            ProxyType.Socks => "socks",
            _ => "http"
        };

        internal static Dictionary<string, object>? ConvertProxyConfiguration(ProxyConfiguration? proxy)
        {
            if (proxy is null)
                return null;

            var dict = new Dictionary<string, object>
            {
                ["type"] = ConvertProxyType(proxy.Type),
                ["address"] = proxy.Address,
                ["port"] = proxy.Port
            };

            if (proxy.Type == ProxyType.Socks && (proxy.Username != null || proxy.Password != null))
            {
                InternalLog.Log(
                    "SOCKS proxy with authentication is not supported. Credentials will be ignored.",
                    SdkVerbosity.WARN
                );
            }
            else
            {
                if (proxy.Username != null)
                    dict["username"] = proxy.Username;
                if (proxy.Password != null)
                    dict["password"] = proxy.Password;
            }

            return dict;
        }

        /// <summary>
        /// Merges Version and VersionSuffix into the additionalConfiguration dictionary
        /// as the reserved keys _dd.version and _dd.version_suffix.
        /// Any other internal keys are passed directly
        /// via AdditionalConfiguration and flow through unchanged.
        /// Returns null when all three inputs are null/empty.
        /// </summary>
        internal static Dictionary<string, object>? BuildAdditionalConfiguration(
            Dictionary<string, object>? additionalConfiguration,
            string? version,
            string? versionSuffix)
        {
            Dictionary<string, object>? merged = additionalConfiguration != null
                ? new(additionalConfiguration)
                : null;

            // Report cross-platform source and SDK version
            merged ??= new Dictionary<string, object>();
            merged["_dd.source"] = "maui";
            merged["_dd.sdk_version"] = GetSdkVersion();

            if (version != null)
            {
                merged["_dd.version"] = version;
            }

            if (versionSuffix != null)
            {
                merged["_dd.version_suffix"] = versionSuffix;
            }

            return merged;
        }

        private static string GetSdkVersion()
        {
            return typeof(DdSdk).Assembly
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
                ?.InformationalVersion ?? "0.0.0";
        }

#if ANDROID
        /// <summary>
        /// Recursively converts a C# object to its Java equivalent.
        /// Supports primitives, strings, Dictionary → HashMap, and List → ArrayList.
        /// </summary>
        internal static Java.Lang.Object ToJavaObject(object? value)
        {
            return value switch
            {
                string s => new Java.Lang.String(s),
                int i => Java.Lang.Integer.ValueOf(i),
                bool b => Java.Lang.Boolean.ValueOf(b),
                long l => Java.Lang.Long.ValueOf(l),
                double d => Java.Lang.Double.ValueOf(d),
                IDictionary<string, object> dict => ToJavaHashMap(dict),
                System.Collections.IDictionary dict => ToJavaHashMapFromNonGeneric(dict),
                System.Collections.IEnumerable list => ToJavaList(list),
                _ => new Java.Lang.String(value?.ToString() ?? "")
            };
        }

        private static Java.Util.HashMap ToJavaHashMap(IDictionary<string, object> dict)
        {
            var map = new Java.Util.HashMap();
            foreach (var kvp in dict)
            {
                map.Put(kvp.Key, ToJavaObject(kvp.Value));
            }
            return map;
        }

        private static Java.Util.HashMap ToJavaHashMapFromNonGeneric(System.Collections.IDictionary dict)
        {
            var map = new Java.Util.HashMap();
            foreach (System.Collections.DictionaryEntry entry in dict)
            {
                map.Put(entry.Key?.ToString() ?? "", ToJavaObject(entry.Value));
            }
            return map;
        }

        internal static IDictionary<string, Java.Lang.Object> ToJavaDictionary(IDictionary<string, object> dict)
        {
            var result = new Dictionary<string, Java.Lang.Object>();
            foreach (var kvp in dict)
            {
                result[kvp.Key] = ToJavaObject(kvp.Value);
            }
            return result;
        }

        private static Java.Lang.Object ToJavaList(System.Collections.IEnumerable list)
        {
            var arrayList = new Java.Util.ArrayList();
            foreach (var item in list)
            {
                arrayList.Add(ToJavaObject(item));
            }
            return arrayList;
        }
#elif IOS
        /// <summary>
        /// Recursively converts a C# object to its NSObject equivalent.
        /// Supports primitives, strings, Dictionary → NSDictionary, and List → NSArray.
        /// </summary>
        internal static NSObject ToNSObject(object? value)
        {
            return value switch
            {
                null => NSNull.Null,
                string s => new NSString(s),
                bool b => NSNumber.FromBoolean(b),
                int i => NSNumber.FromInt32(i),
                long l => NSNumber.FromInt64(l),
                double d => NSNumber.FromDouble(d),
                float f => NSNumber.FromFloat(f),
                IDictionary<string, object> dict => ToNSDictionary(dict),
                System.Collections.IDictionary dict => ToNSDictionaryFromNonGeneric(dict),
                System.Collections.IEnumerable list => ToNSArray(list),
                _ => new NSString(value.ToString() ?? "")
            };
        }

        internal static NSDictionary ToNSDictionary(IDictionary<string, object> dict)
        {
            var keys = dict.Keys.Select(k => (NSObject)new NSString(k)).ToArray();
            var values = dict.Values.Select(v => ToNSObject(v)).ToArray();
            return NSDictionary.FromObjectsAndKeys(values, keys);
        }

        private static NSDictionary ToNSDictionaryFromNonGeneric(System.Collections.IDictionary dict)
        {
            var keys = new System.Collections.Generic.List<NSObject>();
            var values = new System.Collections.Generic.List<NSObject>();
            foreach (System.Collections.DictionaryEntry entry in dict)
            {
                keys.Add(new NSString(entry.Key?.ToString() ?? ""));
                values.Add(ToNSObject(entry.Value));
            }
            return NSDictionary.FromObjectsAndKeys(values.ToArray(), keys.ToArray());
        }

        private static NSArray ToNSArray(System.Collections.IEnumerable list)
        {
            var items = new System.Collections.Generic.List<NSObject>();
            foreach (var item in list)
            {
                items.Add(ToNSObject(item));
            }
            return NSArray.FromNSObjects(items.ToArray());
        }
#endif

        /// <summary>
        /// Converts a list of FirstPartyHost into a flat dictionary
        /// where keys are host matches and values are comma-separated header type strings.
        /// e.g. { "api.example.com": "datadog,tracecontext", "cdn.example.com": "b3" }
        ///
        /// Entries with the same Match are merged (union of header types) and blank
        /// matches are skipped, mirroring FirstPartyHostMatcher so the native layer
        /// sees the same effective hosts the managed resource tracker traces.
        /// </summary>
        internal static Dictionary<string, object> BuildFirstPartyHostsDictionary(
            List<FirstPartyHost> hosts)
        {
            var merged = new Dictionary<string, List<TracingHeaderType>>();
            foreach (var host in hosts)
            {
                if (string.IsNullOrWhiteSpace(host.Match))
                {
                    continue;
                }

                if (!merged.TryGetValue(host.Match, out var types))
                {
                    types = new List<TracingHeaderType>();
                    merged[host.Match] = types;
                }

                foreach (var type in host.HeaderTypes)
                {
                    if (!types.Contains(type))
                    {
                        types.Add(type);
                    }
                }
            }

            var dict = new Dictionary<string, object>(merged.Count);
            foreach (var (match, types) in merged)
            {
                dict[match] = string.Join(",", types.Select(ConvertTracingHeaderType));
            }
            return dict;
        }

        internal static string ConvertTracingHeaderType(TracingHeaderType headerType) => headerType switch
        {
            TracingHeaderType.Datadog => "datadog",
            TracingHeaderType.B3 => "b3",
            TracingHeaderType.B3Multi => "b3multi",
            TracingHeaderType.TraceContext => "tracecontext",
            _ => "datadog"
        };
    }
}
