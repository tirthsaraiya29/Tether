package com.tether.phone

import android.app.KeyguardManager
import android.content.Context
import android.os.Build
import android.provider.Settings
import android.util.Log
import androidx.core.content.pm.PackageInfoCompat
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.async
import kotlinx.coroutines.awaitAll
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.withContext
import java.io.File
import java.security.MessageDigest
import java.security.cert.CertificateFactory
import java.security.cert.X509Certificate
import java.util.Locale

/**
 * Evaluates the mandatory device-integrity requirements for Tether's sideloaded
 * GitHub Releases distribution. Every signal is binary: one failed or unavailable
 * check rejects normal-release access. No weighted score or Play Store verdict
 * is used.
 */
class DeviceIntegrityRegistry(private val context: Context) {

    companion object {
        private const val TAG = "DeviceIntegrity"
        private const val PREFS = "tether_integrity_prefs"
        private const val KEY_DEVELOPER_BYPASS_NOTICE_ACKNOWLEDGED =
            "developer_bypass_notice_acknowledged_v1"
    }

    private val keyDeveloperBypassEnabled = "developer_bypass_enabled"
    private val keyDeveloperBypassReason = "developer_bypass_reason"
    private val keyDeveloperBypassAt = "developer_bypass_at"

    fun isDeveloperBypassEnabled(): Boolean =
        context.getSharedPreferences(PREFS, Context.MODE_PRIVATE)
            .getBoolean(keyDeveloperBypassEnabled, false)

    fun getDeveloperBypassReason(): String =
        context.getSharedPreferences(PREFS, Context.MODE_PRIVATE)
            .getString(keyDeveloperBypassReason, "") ?: ""

    /**
     * The acknowledgement is installation-scoped and survives in-place APK updates.
     * Existing installations that already completed developer-bypass authorization
     * are treated as acknowledged for compatibility with the previous implementation.
     */
    fun hasAcknowledgedDeveloperBypassNotice(): Boolean {
        val preferences = context.getSharedPreferences(PREFS, Context.MODE_PRIVATE)
        return preferences.getBoolean(KEY_DEVELOPER_BYPASS_NOTICE_ACKNOWLEDGED, false) ||
            preferences.getBoolean(keyDeveloperBypassEnabled, false)
    }

    /**
     * Persist synchronously before starting device authentication so an Activity
     * recreation or process death cannot make an already accepted notice reappear.
     */
    fun acknowledgeDeveloperBypassNotice(): Boolean =
        context.getSharedPreferences(PREFS, Context.MODE_PRIVATE)
            .edit()
            .putBoolean(KEY_DEVELOPER_BYPASS_NOTICE_ACKNOWLEDGED, true)
            .commit()

    fun recordDeveloperBypass(report: IntegrityReport) {
        val failedChecks = buildList {
            if (!report.isBootloaderLocked) add("bootloader lock")
            if (!report.isNotRooted) add("root status")
            if (!report.isDevOptionsDisabled) add("developer options")
            if (!report.isUsbDebuggingDisabled) add("USB debugging")
            if (!report.isAppIntegrityValid) add("APK signing identity")
            if (!report.isSecureLockscreenEnabled) add("secure device lock screen")
        }
        val reason = if (failedChecks.isEmpty()) {
            "Developer override explicitly authorized after the warning and device authentication. All mandatory integrity checks passed at activation."
        } else {
            "Developer override explicitly authorized after the warning and device authentication. Failed mandatory checks: ${failedChecks.joinToString(", ")}."
        }

        context.getSharedPreferences(PREFS, Context.MODE_PRIVATE).edit()
            .putBoolean(keyDeveloperBypassEnabled, true)
            .putString(keyDeveloperBypassReason, reason)
            .putLong(keyDeveloperBypassAt, System.currentTimeMillis())
            .commit()
    }

    /**
     * Performs every mandatory check on an IO dispatcher. No cached assessment
     * is accepted: environment and device settings can change between launches.
     */
    suspend fun runAttestationPipelineAsync(): IntegrityReport = withContext(Dispatchers.IO) {
        val startedAt = System.currentTimeMillis()

        val bootloaderLocked = checkBootloaderStatus()
        val notRooted = !checkRootStatusParallel()
        val devOptionsDisabled = isGlobalSettingDisabled(Settings.Global.DEVELOPMENT_SETTINGS_ENABLED)
        val usbDebuggingDisabled = isGlobalSettingDisabled(Settings.Global.ADB_ENABLED)

        // GitHub Releases are sideloaded and are not enrolled in Google Play
        // Integrity. Verify the APK's signing identity against the release-key
        // pin embedded at build time instead of requiring a Play Store verdict.
        val appIntegrityValid = verifyAppSignatureIntegrity()

        val keyguardManager = context.getSystemService(KeyguardManager::class.java)
        val secureLockscreenEnabled = keyguardManager?.isDeviceSecure == true

        val report = IntegrityReport(
            isBootloaderLocked = bootloaderLocked,
            isNotRooted = notRooted,
            isDevOptionsDisabled = devOptionsDisabled,
            isUsbDebuggingDisabled = usbDebuggingDisabled,
            isAppIntegrityValid = appIntegrityValid,
            isSecureLockscreenEnabled = secureLockscreenEnabled,
        )

        Log.i(
            TAG,
            "Mandatory integrity assessment completed in ${System.currentTimeMillis() - startedAt}ms; allChecksPassed=${report.allChecksPassed}",
        )
        report
    }

    private fun isGlobalSettingDisabled(settingName: String): Boolean =
        runCatching {
            // Do not treat a missing or unreadable setting as a passing result.
            Settings.Global.getInt(context.contentResolver, settingName) == 0
        }.onFailure { error ->
            Log.w(TAG, "Global setting check failed for $settingName (${error.javaClass.simpleName}): ${error.message}")
        }.getOrDefault(false)

    private fun checkBootloaderStatus(): Boolean {
        val bootloader = Build.BOOTLOADER
        val passed = bootloader.isNotBlank() &&
            !bootloader.contains("unknown", ignoreCase = true) &&
            !bootloader.contains("unlocked", ignoreCase = true)
        if (!passed) {
            Log.w(TAG, "Bootloader integrity check failed (Build.BOOTLOADER='$bootloader')")
        }
        return passed
    }

    private suspend fun checkRootStatusParallel(): Boolean = coroutineScope {
        val tags = Build.TAGS
        if ((tags != null && tags.contains("test-keys")) ||
            Build.TYPE.contains("userdebug", ignoreCase = true) ||
            Build.TYPE.contains("eng", ignoreCase = true)
        ) {
            return@coroutineScope true
        }

        val rootIndicators = listOf(
            "/system/app/Superuser.apk",
            "/sbin/su",
            "/system/bin/su",
            "/system/xbin/su",
            "/data/local/xbin/su",
            "/data/local/bin/su",
            "/system/sd/xbin/su",
            "/system/bin/failsafe/su",
            "/data/local/su",
            "/system/bin/.ext/.su",
            "/system/usr/we-need-root/su-backup",
            "/system/xbin/mu",
            "/system/bin/magisk",
            "/sbin/.magisk",
            "/data/adb/magisk",
            "/data/adb/ksud",
            "/data/adb/apd",
            "/data/adb/modules",
            "/system/bin/ksud",
            "/system/bin/apd",
            "/debug_ramdisk/su",
        )

        rootIndicators.map { path ->
            async(Dispatchers.IO) {
                runCatching { File(path).exists() }.getOrDefault(false)
            }
        }.awaitAll().any { it }
    }

    private fun verifyAppSignatureIntegrity(): Boolean {
        return try {
            val signatures = PackageInfoCompat.getSignatures(
                context.packageManager,
                context.packageName,
            )
            if (signatures.isEmpty()) return false

            val expectedSigningPin = BuildConfig.EXPECTED_SIGNING_PUBLIC_KEY_SHA256
            if (expectedSigningPin.isBlank()) {
                Log.e(TAG, "No expected APK signing public-key pin is configured.")
                return false
            }

            // Verify every signer certificate; a single matching entry among multiple
            // signers must not be sufficient if any signature is unexpected.
            val matches = signatures.all { signature ->
                val certificate = CertificateFactory.getInstance("X.509")
                    .generateCertificate(signature.toByteArray().inputStream()) as X509Certificate
                val publicKeyBytes = certificate.publicKey.encoded
                val computedHash = MessageDigest.getInstance("SHA-256")
                    .digest(publicKeyBytes)
                    .joinToString(":") { byte ->
                        String.format(Locale.ROOT, "%02X", byte.toInt() and 0xFF)
                    }
                AppSignaturePin.matches(expectedSigningPin, computedHash)
            }
            if (!matches) {
                Log.e(TAG, "Installed APK signer does not match the configured GitHub Release signing identity.")
            }
            matches
        } catch (error: Exception) {
            Log.e(TAG, "Unable to verify the installed APK signing identity.", error)
            false
        }
    }
}
