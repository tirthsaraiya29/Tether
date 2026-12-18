package com.tether.phone

import android.app.AlarmManager
import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.content.pm.ApplicationInfo
import android.util.Log
import androidx.core.content.edit
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import org.json.JSONObject
import java.net.URL
import javax.net.ssl.HttpsURLConnection
import okhttp3.HttpUrl.Companion.toHttpUrlOrNull

data class UpdateInfo(
    val latestVersion: String,
    val releaseUrl: String,
    val releaseNotes: String,
    val apkDownloadUrl: String?,
    val expectedSha256: String? = null,
)

object UpdateChecker {

    private const val TAG = "UpdateChecker"
    private const val MAX_RESPONSE_BYTES = 1024 * 1024
    private const val MAX_MANIFEST_BYTES = 512 * 1024
    private const val MAX_REDIRECTS = 5
    private const val UPDATE_MANIFEST_ASSET_NAME = "update-manifest.json"
    private const val OWNER = "tirthsaraiya29"
    private const val REPO = "Tether"
    private const val LATEST_RELEASE_API = "https://api.github.com/repos/$OWNER/$REPO/releases/latest"

    private const val PREFS_NAME = "tether_update_prefs"
    private const val KEY_CACHED_VERSION = "cached_latest_version"
    private const val KEY_CACHED_RELEASE_URL = "cached_release_url"
    private const val KEY_CACHED_RELEASE_NOTES = "cached_release_notes"
    private const val KEY_CACHED_APK_URL = "cached_apk_url"
    private const val KEY_CACHED_APK_SHA256 = "cached_apk_sha256"
    private const val KEY_CACHED_APK_FLAVOR = "cached_apk_flavor"
    private const val KEY_CACHED_ETAG = "cached_github_etag"
    private const val KEY_SNOOZE_UNTIL_MS = "update_snooze_until_ms"
    private const val KEY_SNOOZED_VERSION = "update_snoozed_version"

    /**
     * Checks if the app is running in a Debug configuration or development environment.
     * In debug environments, all update checks are completely bypassed.
     */
    fun isDebugMode(context: Context): Boolean {
        if (BuildConfig.DEBUG) return true
        val isDebuggable = (context.applicationInfo.flags and ApplicationInfo.FLAG_DEBUGGABLE) != 0
        return isDebuggable
    }

    suspend fun fetchLatestRelease(context: Context, force: Boolean = false): UpdateInfo? = withContext(Dispatchers.IO) {
        if (!force && isDebugMode(context)) {
            Log.d(TAG, "Debug build detected - background update checks bypassed.")
            return@withContext null
        }

        val prefs = context.getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)
        val cachedEtag = prefs.getString(KEY_CACHED_ETAG, null)
        var conn: HttpsURLConnection? = null
        try {
            // nosemgrep: kotlin.lang.security.android.missing-certificate-pinning, java.android.security.certificate-pinning
            conn = (URL(LATEST_RELEASE_API).openConnection() as HttpsURLConnection).apply {
                requestMethod = "GET"
                setRequestProperty("Accept", "application/vnd.github+json")
                setRequestProperty("User-Agent", "Tether-Android-UpdateChecker")
                if (!force && !cachedEtag.isNullOrBlank()) {
                    setRequestProperty("If-None-Match", cachedEtag)
                }
                connectTimeout = 8_000
                readTimeout = 8_000
            }

            if (conn.responseCode == HttpsURLConnection.HTTP_NOT_MODIFIED) {
                Log.d(TAG, "GitHub API returned 304 Not Modified - using cached release info.")
                return@withContext getCachedUpdateInfo(context)
            }

            if (conn.responseCode != HttpsURLConnection.HTTP_OK) {
                Log.w(TAG, "GitHub API returned ${conn.responseCode}")
                return@withContext null
            }

            val newEtag = conn.getHeaderField("ETag")
            val body = conn.inputStream.bufferedReader().use { it.readText() }
            val json = JSONObject(body)
            // Persist the ETag only after the response body parsed successfully.
            if (!newEtag.isNullOrBlank()) {
                prefs.edit { putString(KEY_CACHED_ETAG, newEtag) }
            }

            val tagName = json.optString("tag_name", "").trimStart('v', 'V')
            val htmlUrl = json.optString("html_url", "")
            val bodyText = json.optString("body", "")

            // Only offer the APK whose package ID matches this installed flavor.
            val assets = json.optJSONArray("assets")
            val apkUrl = selectFlavorApkDownloadUrl(
                assets = assets,
                tagName = tagName,
                bypassBuild = BuildConfig.BYPASS_BUILD,
            )?.takeIf { url ->
                val parsed = url.toHttpUrlOrNull()
                parsed != null && parsed.isHttps && parsed.host.equals("github.com", ignoreCase = true)
            }

            // Require the release's update-manifest.json SHA-256 before offering an in-app install.
            val expectedAssetName = expectedApkAssetName(tagName, BuildConfig.BYPASS_BUILD)
            val manifestUrl = selectReleaseAssetUrl(assets, UPDATE_MANIFEST_ASSET_NAME, "github.com")
            val expectedSha256 = if (apkUrl != null && manifestUrl != null) {
                fetchManifestApkSha256(manifestUrl, expectedAssetName, tagName)
            } else {
                null
            }
            val verifiedApkUrl = apkUrl?.takeIf { !expectedSha256.isNullOrBlank() }

            val info = UpdateInfo(
                latestVersion = tagName,
                releaseUrl = htmlUrl,
                releaseNotes = bodyText,
                apkDownloadUrl = verifiedApkUrl,
                expectedSha256 = expectedSha256,
            )

            cacheUpdateInfo(context, info)
            info
        } catch (e: Exception) {
            Log.e(TAG, "Failed to fetch latest release: ${e.message}", e)
            null
        } finally {
            try { conn?.disconnect() } catch (_: Exception) {}
        }
    }

    /**
     * Selects only the release asset intended for this installed application ID.
     * The exact filename prevents a normal APK from being offered to bypass users.
     */
    internal fun expectedApkAssetName(tagName: String, bypassBuild: Boolean): String {
        val version = tagName.trim().removePrefix("v").removePrefix("V")
        val flavor = if (bypassBuild) "bypass" else "normal"
        return "Tether-r-v$version-$flavor.apk"
    }

    internal fun selectFlavorApkDownloadUrl(
        assets: org.json.JSONArray?,
        tagName: String,
        bypassBuild: Boolean,
    ): String? {
        val expectedName = expectedApkAssetName(tagName, bypassBuild)
        return selectReleaseAssetUrl(assets, expectedName, expectedHost = "github.com")
    }

    internal fun selectManifestDownloadUrl(assets: org.json.JSONArray?): String? =
        selectReleaseAssetUrl(assets, UPDATE_MANIFEST_ASSET_NAME, expectedHost = "github.com")

    internal fun selectReleaseAssetUrl(
        assets: org.json.JSONArray?,
        assetName: String,
        expectedHost: String = "github.com",
    ): String? {
        if (assets == null) return null

        for (index in 0 until assets.length()) {
            val asset = assets.optJSONObject(index) ?: continue
            if (!asset.optString("name").equals(assetName, ignoreCase = true)) continue

            val downloadUrl = asset.optString("browser_download_url").takeIf { it.isNotBlank() }
                ?: return null
            // Release assets must be served over HTTPS from the exact known release host.
            val parsed = downloadUrl.toHttpUrlOrNull() ?: return null
            return downloadUrl.takeIf {
                parsed.isHttps && parsed.host.equals(expectedHost, ignoreCase = true)
            }
        }
        return null
    }

    private fun isAllowedReleaseRedirectHost(url: okhttp3.HttpUrl): Boolean {
        if (!url.isHttps) return false
        val host = url.host.lowercase(java.util.Locale.US)
        return host == "github.com" ||
            host == "objects.githubusercontent.com" ||
            host == "github-releases.githubusercontent.com" ||
            host == "release-assets.githubusercontent.com"
    }

    private fun readBoundedUtf8(connection: HttpsURLConnection, maxBytes: Int): String? {
        val buffer = ByteArray(8192)
        val output = java.io.ByteArrayOutputStream()
        connection.inputStream.use { input ->
            while (true) {
                val read = input.read(buffer)
                if (read < 0) break
                if (output.size() + read > maxBytes) return null
                output.write(buffer, 0, read)
            }
        }
        return output.toString(Charsets.UTF_8.name())
    }

    private fun fetchManifestApkSha256(
        manifestUrl: String,
        apkAssetName: String,
        tagName: String,
    ): String? {
        var conn: HttpsURLConnection? = null
        try {
            var current = manifestUrl.toHttpUrlOrNull() ?: return null
            if (!isAllowedReleaseRedirectHost(current)) return null
            var redirects = 0
            while (true) {
                val connection = (current.toUrl().openConnection() as? HttpsURLConnection) ?: return null
                conn = connection
                connection.requestMethod = "GET"
                connection.setRequestProperty("Accept", "application/json")
                connection.setRequestProperty("User-Agent", "Tether-Android-UpdateChecker")
                connection.connectTimeout = 8_000
                connection.readTimeout = 8_000
                connection.instanceFollowRedirects = false

                val code = connection.responseCode
                if (code in 300..399) {
                    val location = connection.getHeaderField("Location")
                    connection.disconnect()
                    if (location.isNullOrBlank() || ++redirects > MAX_REDIRECTS) return null
                    val next = current.resolve(location) ?: return null
                    if (!isAllowedReleaseRedirectHost(next)) return null
                    current = next
                    continue
                }
                if (code != HttpsURLConnection.HTTP_OK) return null
                val manifestJson = readBoundedUtf8(connection, MAX_MANIFEST_BYTES) ?: return null
                return selectApkSha256FromManifest(manifestJson, apkAssetName, tagName)
            }
        } catch (e: Exception) {
            Log.w(TAG, "Failed to fetch update manifest: ${e.message}")
            return null
        } finally {
            try { conn?.disconnect() } catch (_: Exception) {}
        }
    }

    internal fun selectApkSha256FromManifest(
        manifestJson: String,
        apkAssetName: String,
        expectedVersion: String? = null,
    ): String? {
        return try {
            val root = JSONObject(manifestJson)
            val manifestVersion = root.optString("version", "").trim().trimStart('v', 'V')
            val normalizedExpected = expectedVersion?.trim()?.trimStart('v', 'V') ?: ""
            if (manifestVersion.isNotEmpty() && normalizedExpected.isNotEmpty() &&
                !manifestVersion.equals(normalizedExpected, ignoreCase = true)) {
                return null
            }
            val files = root.optJSONArray("files") ?: return null
            val expectedName = apkAssetName.replace('\\', '/').substringAfterLast('/').lowercase(java.util.Locale.US)
            for (index in 0 until files.length()) {
                val entry = files.optJSONObject(index) ?: continue
                val rawPath = entry.optString("path", "").ifBlank { entry.optString("name", "") }
                val baseName = rawPath.replace('\\', '/').substringAfterLast('/').lowercase(java.util.Locale.US)
                if (baseName != expectedName) continue
                val sha = entry.optString("sha256", "").trim().lowercase(java.util.Locale.US)
                if (isValidSha256Hex(sha)) return sha
            }
            null
        } catch (_: Exception) {
            null
        }
    }

    internal fun isValidSha256Hex(value: String): Boolean =
        value.length == 64 && value.all { c ->
            (c in '0'..'9') || (c in 'a'..'f') || (c in 'A'..'F')
        }

    /**
     * Compares dotted version strings (e.g. "1.1.5" vs "1.1.6").
     * Returns true when [remote] is strictly newer than [local].
     */
    fun isNewerVersion(local: String, remote: String): Boolean {
        val localClean = local.trimStart('v', 'V').substringBefore('-')
        val remoteClean = remote.trimStart('v', 'V').substringBefore('-')
        val localParts = localClean.split(".").mapNotNull { it.toIntOrNull() }
        val remoteParts = remoteClean.split(".").mapNotNull { it.toIntOrNull() }
        val maxLen = maxOf(localParts.size, remoteParts.size)
        for (i in 0 until maxLen) {
            val l = localParts.getOrElse(i) { 0 }
            val r = remoteParts.getOrElse(i) { 0 }
            if (r > l) return true
            if (r < l) return false
        }
        return false
    }

    fun isSnoozed(context: Context, remoteVersion: String): Boolean {
        val prefs = context.getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)
        val snoozeUntilMs = prefs.getLong(KEY_SNOOZE_UNTIL_MS, 0L)
        val snoozedVersion = prefs.getString(KEY_SNOOZED_VERSION, null) ?: return false

        // If a newer critical version dropped than the one snoozed, bypass snooze!
        if (isNewerVersion(snoozedVersion, remoteVersion)) {
            return false
        }

        return System.currentTimeMillis() < snoozeUntilMs
    }

    fun snooze(context: Context, version: String, hours: Int) {
        val snoozeUntil = System.currentTimeMillis() + (hours * 3600L * 1000L)
        val prefs = context.getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)
        prefs.edit {
            putLong(KEY_SNOOZE_UNTIL_MS, snoozeUntil)
            putString(KEY_SNOOZED_VERSION, version)
        }

        // Schedule an alarm to notify user when snooze expires
        try {
            val alarmManager = context.getSystemService(Context.ALARM_SERVICE) as? AlarmManager
            val intent = Intent(context, UpdateSnoozeReceiver::class.java).apply {
                action = UpdateSnoozeReceiver.ACTION_SNOOZE_EXPIRED
                putExtra(UpdateSnoozeReceiver.EXTRA_VERSION, version)
            }
            val pendingIntent = PendingIntent.getBroadcast(
                context,
                1001,
                intent,
                PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE,
            )

            alarmManager?.setAndAllowWhileIdle(
                AlarmManager.RTC_WAKEUP,
                snoozeUntil,
                pendingIntent,
            )
            Log.i(TAG, "Update snoozed for $hours hours until $snoozeUntil")
        } catch (e: Exception) {
            Log.w(TAG, "Failed to schedule snooze alarm: ${e.message}")
        }
    }

    fun cacheUpdateInfo(context: Context, info: UpdateInfo) {
        val prefs = context.getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)
        prefs.edit {
            putString(KEY_CACHED_VERSION, info.latestVersion)
            putString(KEY_CACHED_RELEASE_URL, info.releaseUrl)
            putString(KEY_CACHED_RELEASE_NOTES, info.releaseNotes)
            putString(KEY_CACHED_APK_URL, info.apkDownloadUrl)
            putString(KEY_CACHED_APK_SHA256, info.expectedSha256)
            putString(KEY_CACHED_APK_FLAVOR, if (BuildConfig.BYPASS_BUILD) "bypass" else "normal")
        }
    }

    fun getCachedUpdateInfo(context: Context): UpdateInfo? {
        val prefs = context.getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)
        val version = prefs.getString(KEY_CACHED_VERSION, null) ?: return null
        val releaseUrl = prefs.getString(KEY_CACHED_RELEASE_URL, "") ?: ""
        val releaseNotes = prefs.getString(KEY_CACHED_RELEASE_NOTES, "") ?: ""
        val cachedFlavor = prefs.getString(KEY_CACHED_APK_FLAVOR, null)
        val expectedFlavor = if (BuildConfig.BYPASS_BUILD) "bypass" else "normal"
        val expectedAsset = expectedApkAssetName(version, BuildConfig.BYPASS_BUILD)
        val cachedUrl = prefs.getString(KEY_CACHED_APK_URL, null)
        val cachedSha = prefs.getString(KEY_CACHED_APK_SHA256, null)
            ?.trim()
            ?.lowercase(java.util.Locale.US)
            ?.takeIf { isValidSha256Hex(it) }
        val apkUrl = cachedUrl?.takeIf {
            cachedFlavor == expectedFlavor &&
                cachedSha != null &&
                it.substringBefore('?').substringAfterLast('/') == expectedAsset
        }
        return UpdateInfo(
            latestVersion = version,
            releaseUrl = releaseUrl,
            releaseNotes = releaseNotes,
            apkDownloadUrl = apkUrl,
            expectedSha256 = if (apkUrl != null) cachedSha else null,
        )
    }
}
