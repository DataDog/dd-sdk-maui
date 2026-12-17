/*
 * Unless explicitly stated otherwise all files in this repository are licensed under the Apache License Version 2.0.
 * This product includes software developed at Datadog (https://www.datadoghq.com/).
 * Copyright 2026-Present Datadog, Inc.
 */

package com.datadog.wrapper

import android.content.Context
import android.util.Log
import com.datadog.android.Datadog
import com.datadog.android.api.feature.Feature
import com.datadog.android.api.feature.FeatureSdkCore
import com.datadog.android.rum.GlobalRumMonitor
import com.datadog.android.rum.Rum
import com.datadog.android.rum.RumConfiguration
import com.datadog.android.rum._RumInternalProxy
import com.datadog.android.rum.RumActionType
import com.datadog.android.rum.RumAttributes
import com.datadog.android.rum.RumErrorSource
import com.datadog.android.rum.RumResourceKind
import com.datadog.android.rum.RumResourceMethod
import com.datadog.android.rum.tracking.ActivityViewTrackingStrategy
import com.datadog.android.rum.configuration.VitalsUpdateFrequency
import com.datadog.android.rum.ExperimentalRumApi
import com.datadog.android.rum.operations.FailureReason
import com.datadog.android.rum.RumSessionListener

class DdRum {
    companion object {
        // Must match TracingInterceptor.OKHTTP_INTERCEPTOR_SAMPLE_RATE in dd-sdk-android-okhttp
        // and RumViewScope.TRACE_SAMPLE_RATE in dd-sdk-android-rum.
        internal const val TRACE_SAMPLE_RATE_KEY = "okhttp_interceptor_sample_rate"

        // Stored for future resource tracking configuration
        var initialResourceThreshold: Double? = null
            private set

        // Cached session ID, updated via RumSessionListener.
        // Read synchronously by the C# layer for distributed tracing sampling.
        @Volatile
        var cachedSessionId: String? = null
            private set

        // For testing: reset static state between tests
        internal fun resetForTesting() {
            initialResourceThreshold = null
            cachedSessionId = null
        }

        // -- Mapping helpers --

        @JvmStatic
        fun mapVitalsUpdateFrequency(frequency: String): VitalsUpdateFrequency =
            when (frequency.lowercase()) {
                "never" -> VitalsUpdateFrequency.NEVER
                "rare" -> VitalsUpdateFrequency.RARE
                "average" -> VitalsUpdateFrequency.AVERAGE
                "frequent" -> VitalsUpdateFrequency.FREQUENT
                else -> VitalsUpdateFrequency.AVERAGE
            }

        @JvmStatic
        fun mapErrorSource(source: String): RumErrorSource =
            when (source.lowercase()) {
                "network" -> RumErrorSource.NETWORK
                "source" -> RumErrorSource.SOURCE
                "console" -> RumErrorSource.CONSOLE
                "webview" -> RumErrorSource.WEBVIEW
                else -> RumErrorSource.CUSTOM
            }

        @JvmStatic
        fun mapActionType(type: String): RumActionType =
            when (type.lowercase()) {
                "tap" -> RumActionType.TAP
                "scroll" -> RumActionType.SCROLL
                "swipe" -> RumActionType.SWIPE
                "click" -> RumActionType.CLICK
                "back" -> RumActionType.BACK
                else -> RumActionType.CUSTOM
            }

        @JvmStatic
        fun mapResourceMethod(method: String): RumResourceMethod =
            when (method.lowercase()) {
                "post" -> RumResourceMethod.POST
                "put" -> RumResourceMethod.PUT
                "delete" -> RumResourceMethod.DELETE
                "head" -> RumResourceMethod.HEAD
                "patch" -> RumResourceMethod.PATCH
                "connect" -> RumResourceMethod.CONNECT
                "trace" -> RumResourceMethod.TRACE
                "options" -> RumResourceMethod.OPTIONS
                else -> RumResourceMethod.GET
            }

        @JvmStatic
        fun mapResourceKind(kind: String): RumResourceKind =
            when (kind.lowercase()) {
                "xhr" -> RumResourceKind.XHR
                "native" -> RumResourceKind.NATIVE
                "fetch" -> RumResourceKind.FETCH
                "document" -> RumResourceKind.DOCUMENT
                "beacon" -> RumResourceKind.BEACON
                "image" -> RumResourceKind.IMAGE
                "font" -> RumResourceKind.FONT
                "css" -> RumResourceKind.CSS
                "media" -> RumResourceKind.MEDIA
                "js" -> RumResourceKind.JS
                else -> RumResourceKind.OTHER
            }

        @JvmStatic
        fun mapFailureReason(reason: String): FailureReason =
            when (reason.lowercase()) {
                "abandoned" -> FailureReason.ABANDONED
                "other" -> FailureReason.OTHER
                else -> FailureReason.ERROR
            }

        // -- Enable --

        @JvmStatic
        fun enableRum(configuration: Map<String, Any?>) {
            try {
                val applicationId = configuration["applicationId"] as? String
                if (applicationId.isNullOrEmpty()) {
                    Log.w("DatadogWrapper", "DdRum.enableRum: applicationId is required.")
                    return
                }

                val builder = RumConfiguration.Builder(applicationId)

                // Session sample rate
                (configuration["sessionSampleRate"] as? Number)?.let {
                    builder.setSessionSampleRate(it.toFloat())
                }

                // Telemetry sample rate
                (configuration["telemetrySampleRate"] as? Number)?.let {
                    builder.setTelemetrySampleRate(it.toFloat())
                }

                // Configuration telemetry sample rate (extra sampler, applied on top of
                // telemetrySampleRate, controls the rate of `_dd.configuration` events).
                // dd-sdk-android exposes no public setter, but the inner sampler reads
                // its rate from RumConfiguration.additionalConfig at build time. The
                // tag string is dd-sdk-android-internal (RumFeature.DD_TELEMETRY_CONFIG_SAMPLE_RATE_TAG);
                // setting it via _RumInternalProxy.setAdditionalConfiguration is the
                // same path dd-sdk-flutter uses for this override.
                (configuration["configurationTelemetrySampleRate"] as? Number)?.let {
                    _RumInternalProxy.setAdditionalConfiguration(
                        builder,
                        mapOf("_dd.telemetry.configuration_sample_rate" to it.toFloat())
                    )
                }

                // Vitals update frequency
                (configuration["vitalsUpdateFrequency"] as? String)?.let {
                    builder.setVitalsUpdateFrequency(mapVitalsUpdateFrequency(it))
                }

                // Native view tracking
                if (configuration["nativeViewTracking"] == true) {
                    builder.useViewTrackingStrategy(ActivityViewTrackingStrategy(false))
                } else {
                    // Explicitly disable native Activity view tracking.
                    // The Android SDK defaults to ActivityViewTrackingStrategy if not set,
                    // which would track MainActivity alongside MAUI's automatic view tracking.
                    builder.useViewTrackingStrategy(null)
                }

                // Native interaction tracking
                if (configuration["nativeInteractionTracking"] == true) {
                    builder.trackUserInteractions()
                } else {
                    builder.disableUserInteractionTracking()
                }

                // Long task threshold
                (configuration["nativeLongTaskThresholdMs"] as? Number)?.let {
                    builder.trackLongTasks(it.toLong())
                }

                // Track frustrations
                (configuration["trackFrustrations"] as? Boolean)?.let {
                    builder.trackFrustrations(it)
                }

                // Track background events
                (configuration["trackBackgroundEvents"] as? Boolean)?.let {
                    builder.trackBackgroundEvents(it)
                }

                // Track non-fatal ANRs (Android only)
                (configuration["trackNonFatalAnrs"] as? Boolean)?.let {
                    builder.trackNonFatalAnrs(it)
                }

                // Custom endpoint
                (configuration["customEndpoint"] as? String)?.let {
                    if (it.isNotBlank()) {
                        builder.useCustomEndpoint(it)
                    }
                }

                // Initial resource threshold (stored for resource tracking configuration)
                initialResourceThreshold = (configuration["initialResourceThreshold"] as? Number)?.toDouble()

                // Install the cross-platform telemetry-configuration mapper so any
                // fields the C# layer accumulated via DdTelemetry.reportConfiguration
                // are written into emitted TelemetryConfigurationEvents.
                DdTelemetry.installConfigurationMapper(builder)

                // Cache session ID whenever a new RUM session starts so the C# layer
                // can use it for deterministic distributed-tracing sampling (Knuth factor).
                builder.setSessionListener(object : RumSessionListener {
                    override fun onSessionStarted(sessionId: String, isDiscarded: Boolean) {
                        cachedSessionId = sessionId
                    }
                })

                val rumConfig = builder.build()
                Rum.enable(rumConfig, Datadog.getInstance())

                // MAUI traces requests in C#, so native RUM can't learn the trace sample rate from
                // the native instrumentation; publish it in the tracing feature context, where RUM
                // reads it to report the view's `trace_sample_rate`.
                // Clamped like the C# tracker and the native RateBasedSampler, so the view reports
                // the rate traces are actually sampled at.
                // Published only when first-party hosts are set, as on iOS: without them C# traces
                // nothing, and the write would also override the rate other tracers (e.g. WebView)
                // report under the same key.
                val resourceTraceSampleRate = (configuration["resourceTraceSampleRate"] as? Number)
                    ?.toFloat()?.coerceIn(0f, 100f)
                val sdkCore = Datadog.getInstance() as? FeatureSdkCore
                if (DatadogWrapper.hasFirstPartyHosts && resourceTraceSampleRate != null && sdkCore != null) {
                    // The core drops context writes to unregistered features, so register a no-op
                    // stand-in when Trace isn't enabled. DdTrace.enableTrace carries the rate over
                    // when the real Trace feature replaces the stand-in along with its context.
                    if (sdkCore.getFeature(Feature.TRACING_FEATURE_NAME) == null) {
                        sdkCore.registerFeature(object : Feature {
                            override val name: String = Feature.TRACING_FEATURE_NAME
                            override fun onInitialize(appContext: Context) = Unit
                            override fun onStop() = Unit
                        })
                    }

                    // RUM reads the rate as a Float, and treats any other type as no rate. A native
                    // OkHttp interceptor in the host app overwrites it with its own whenever it traces.
                    sdkCore.updateFeatureContext(Feature.TRACING_FEATURE_NAME) {
                        it[TRACE_SAMPLE_RATE_KEY] = resourceTraceSampleRate
                    }
                }
            } catch (e: Exception) {
                Log.e("DatadogWrapper", "DdRum.enableRum failed", e)
            }
        }

        // -- Session ID --

        @JvmStatic
        fun getCurrentSessionId(): String? = cachedSessionId

        // -- Add Error --

        @JvmStatic
        fun addError(
            message: String,
            source: String,
            stacktrace: String,
            context: Map<String, Any?>,
            timestampMs: Long
        ) {
            try {
                val attributes = context.toMutableMap()
                if (timestampMs > 0) {
                    attributes[RumAttributes.INTERNAL_TIMESTAMP] = timestampMs
                }
                attributes["_dd.error.source_type"] = "maui"

                GlobalRumMonitor.get().addErrorWithStacktrace(
                    message = message,
                    source = mapErrorSource(source),
                    stacktrace = stacktrace,
                    attributes = attributes
                )
            } catch (e: Exception) {
                Log.e("DatadogWrapper", "DdRum.addError failed", e)
            }
        }

        // -- Views --

        @JvmStatic
        fun startView(key: String, name: String, context: Map<String, Any?>, timestampMs: Long) {
            try {
                val attributes = context.toMutableMap()
                if (timestampMs > 0) attributes[RumAttributes.INTERNAL_TIMESTAMP] = timestampMs
                GlobalRumMonitor.get().startView(key, name, attributes)
            } catch (e: Exception) {
                Log.e("DatadogWrapper", "DdRum.startView failed", e)
            }
        }

        @JvmStatic
        fun stopView(key: String, context: Map<String, Any?>, timestampMs: Long) {
            try {
                val attributes = context.toMutableMap()
                if (timestampMs > 0) attributes[RumAttributes.INTERNAL_TIMESTAMP] = timestampMs
                GlobalRumMonitor.get().stopView(key, attributes)
            } catch (e: Exception) {
                Log.e("DatadogWrapper", "DdRum.stopView failed", e)
            }
        }

        // -- Actions --

        @JvmStatic
        fun startAction(type: String, name: String, context: Map<String, Any?>, timestampMs: Long) {
            try {
                val attributes = context.toMutableMap()
                if (timestampMs > 0) attributes[RumAttributes.INTERNAL_TIMESTAMP] = timestampMs
                GlobalRumMonitor.get().startAction(mapActionType(type), name, attributes)
            } catch (e: Exception) {
                Log.e("DatadogWrapper", "DdRum.startAction failed", e)
            }
        }

        @JvmStatic
        fun stopAction(type: String, name: String, context: Map<String, Any?>, timestampMs: Long) {
            try {
                val attributes = context.toMutableMap()
                if (timestampMs > 0) attributes[RumAttributes.INTERNAL_TIMESTAMP] = timestampMs
                GlobalRumMonitor.get().stopAction(mapActionType(type), name, attributes)
            } catch (e: Exception) {
                Log.e("DatadogWrapper", "DdRum.stopAction failed", e)
            }
        }

        @JvmStatic
        fun addAction(type: String, name: String, context: Map<String, Any?>, timestampMs: Long) {
            try {
                val attributes = context.toMutableMap()
                if (timestampMs > 0) attributes[RumAttributes.INTERNAL_TIMESTAMP] = timestampMs
                GlobalRumMonitor.get().addAction(mapActionType(type), name, attributes)
            } catch (e: Exception) {
                Log.e("DatadogWrapper", "DdRum.addAction failed", e)
            }
        }

        // -- Resources --

        @JvmStatic
        fun startResource(key: String, method: String, url: String, context: Map<String, Any?>, timestampMs: Long) {
            try {
                val attributes = context.toMutableMap()
                if (timestampMs > 0) attributes[RumAttributes.INTERNAL_TIMESTAMP] = timestampMs
                GlobalRumMonitor.get().startResource(key, mapResourceMethod(method), url, attributes)
            } catch (e: Exception) {
                Log.e("DatadogWrapper", "DdRum.startResource failed", e)
            }
        }

        @JvmStatic
        fun stopResource(key: String, statusCode: Int, kind: String, size: Long, context: Map<String, Any?>, timestampMs: Long) {
            try {
                val attributes = context.toMutableMap()
                if (timestampMs > 0) attributes[RumAttributes.INTERNAL_TIMESTAMP] = timestampMs
                val resourceSize = if (size >= 0) size else null
                GlobalRumMonitor.get().stopResource(key, statusCode, resourceSize, mapResourceKind(kind), attributes)
            } catch (e: Exception) {
                Log.e("DatadogWrapper", "DdRum.stopResource failed", e)
            }
        }

        // -- Timing --

        @JvmStatic
        fun addTiming(name: String) {
            try {
                GlobalRumMonitor.get().addTiming(name)
            } catch (e: Exception) {
                Log.e("DatadogWrapper", "DdRum.addTiming failed", e)
            }
        }

        @JvmStatic
        fun addViewLoadingTime(overwrite: Boolean) {
            try {
                GlobalRumMonitor.get().addViewLoadingTime(overwrite)
            } catch (e: Exception) {
                Log.e("DatadogWrapper", "DdRum.addViewLoadingTime failed", e)
            }
        }

        // -- Session --

        @JvmStatic
        fun stopSession() {
            try {
                GlobalRumMonitor.get().stopSession()
            } catch (e: Exception) {
                Log.e("DatadogWrapper", "DdRum.stopSession failed", e)
            }
        }

        // -- View Attributes --

        @JvmStatic
        fun addViewAttribute(key: String, value: Any?) {
            try {
                GlobalRumMonitor.get().addViewAttributes(mapOf(key to value))
            } catch (e: Exception) {
                Log.e("DatadogWrapper", "DdRum.addViewAttribute failed", e)
            }
        }

        @JvmStatic
        fun removeViewAttribute(key: String) {
            try {
                GlobalRumMonitor.get().removeViewAttributes(listOf(key))
            } catch (e: Exception) {
                Log.e("DatadogWrapper", "DdRum.removeViewAttribute failed", e)
            }
        }

        @JvmStatic
        fun addViewAttributes(attributes: Map<String, Any?>) {
            try {
                GlobalRumMonitor.get().addViewAttributes(attributes)
            } catch (e: Exception) {
                Log.e("DatadogWrapper", "DdRum.addViewAttributes failed", e)
            }
        }

        @JvmStatic
        fun removeViewAttributes(keys: List<String>) {
            try {
                GlobalRumMonitor.get().removeViewAttributes(keys)
            } catch (e: Exception) {
                Log.e("DatadogWrapper", "DdRum.removeViewAttributes failed", e)
            }
        }

        // -- Operations --

        @JvmStatic
        @OptIn(ExperimentalRumApi::class)
        fun startOperation(name: String, operationKey: String?, context: Map<String, Any?>) {
            try {
                GlobalRumMonitor.get().startOperation(
                    name = name,
                    operationKey = operationKey,
                    attributes = context
                )
            } catch (e: Exception) {
                Log.e("DatadogWrapper", "DdRum.startOperation failed", e)
            }
        }

        @JvmStatic
        @OptIn(ExperimentalRumApi::class)
        fun succeedOperation(name: String, operationKey: String?, context: Map<String, Any?>) {
            try {
                GlobalRumMonitor.get().succeedOperation(
                    name = name,
                    operationKey = operationKey,
                    attributes = context
                )
            } catch (e: Exception) {
                Log.e("DatadogWrapper", "DdRum.succeedOperation failed", e)
            }
        }

        @JvmStatic
        @OptIn(ExperimentalRumApi::class)
        fun failOperation(name: String, operationKey: String?, reason: String, context: Map<String, Any?>) {
            try {
                GlobalRumMonitor.get().failOperation(
                    name = name,
                    operationKey = operationKey,
                    failureReason = mapFailureReason(reason),
                    attributes = context
                )
            } catch (e: Exception) {
                Log.e("DatadogWrapper", "DdRum.failOperation failed", e)
            }
        }
    }
}
