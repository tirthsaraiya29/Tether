package com.tether.phone

import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.content.pm.PackageInstaller
import android.os.Build
import android.util.Log
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import java.io.File
import java.net.URL
import java.net.HttpURLConnection
import java.security.MessageDigest
import okhttp3.HttpUrl
import okhttp3.HttpUrl.Companion.toHttpUrlOrNull

/**
 * Downloads the update APK to app-private storage, verifies it is signed with the
 * same signing key as the installed app (nothing else can install over us anyway,
 * but this blocks installing a rogue downgrade/lookalike), then hands it to the
 * system package installer. The file is deleted after the install intent fires.
 */
object InAppUpdateInstaller {

    private const val TAG = "InAppUpdateInstaller"
    private const val FILE_NAME = "tether-update.apk"
    const val ACTION_PACKAGE_INSTALL_STATUS = "com.tether.phone.ACTION_PACKAGE_INSTALL_STATUS"

    data class DownloadResult(val file: File?, val error: String? = null)

    fun hasInstallPermission(context: Context): Boolean =
        Build.VERSION.SDK_INT < Build.VERSION_CODES.O || context.packageManager.canRequestPackageInstalls()

    private const val MAX_REDIRECTS = 5
    private const val MAX_APK_BYTES = 512L * 1024L * 1024L

    private fun isValidSha256Hex(value: String): Boolean =
        value.length == 64 && value.all { c ->
            (c in '0'..'9') || (c in 'a'..'f') || (c in 'A'..'F')
        }

    private fun isAllowedUpdateHost(url: HttpUrl): Boolean {
        if (!url.isHttps) return false
        val host = url.host.lowercase(java.util.Locale.US)
        return host == "github.com" || host == "objects.githubusercontent.com" ||
            host == "github-releases.githubusercontent.com" || host == "release-assets.githubusercontent.com"
    }

    suspend fun downloadAndInstall(context: Context, apkUrl: String, expectedSha256: String? = null): DownloadResult = withContext(Dispatchers.IO) {
        var conn: HttpURLConnection? = null
        var outFile: File? = null
        try {
            if (!hasInstallPermission(context)) {
                return@withContext DownloadResult(null, "install_permission_required")
            }
            val normalizedExpectedSha256 = expectedSha256?.trim()?.lowercase(java.util.Locale.US)
            if (normalizedExpectedSha256 == null || normalizedExpectedSha256.isEmpty()) {
                return@withContext DownloadResult(null, "hash_required")
            }
            if (!isValidSha256Hex(normalizedExpectedSha256)) {
                return@withContext DownloadResult(null, "invalid_expected_hash")
            }
            val parsed = apkUrl.toHttpUrlOrNull()
                ?: return@withContext DownloadResult(null, "invalid_download_url")
            if (!isAllowedUpdateHost(parsed)) {
                return@withContext DownloadResult(null, "disallowed_download_host")
            }

            val dir = File(context.cacheDir, "updates").apply { mkdirs() }
            val targetFile = File(dir, FILE_NAME)
            if (targetFile.exists()) targetFile.delete()
            outFile = targetFile

            var current = parsed
            var response: java.net.HttpURLConnection? = null
            var redirects = 0
            while (true) {
                val c = current.toUrl().openConnection() as? java.net.HttpURLConnection
                    ?: return@withContext DownloadResult(null, "download_failed")
                c.requestMethod = "GET"
                c.setRequestProperty("User-Agent", "Tether-Android-Updater")
                c.connectTimeout = 15_000
                c.readTimeout = 30_000
                c.instanceFollowRedirects = false
                conn = c
                val code = c.responseCode
                if (code in 300..399) {
                    val location = c.getHeaderField("Location")
                    c.disconnect()
                    if (location.isNullOrBlank() || ++redirects > MAX_REDIRECTS) {
                        return@withContext DownloadResult(null, "redirect_rejected")
                    }
                    val next = current.resolve(location) ?: return@withContext DownloadResult(null, "redirect_rejected")
                    if (!isAllowedUpdateHost(next)) {
                        return@withContext DownloadResult(null, "redirect_host_rejected")
                    }
                    current = next
                    continue
                }
                response = c
                break
            }
            val finalConn = response ?: return@withContext DownloadResult(null, "download_failed")
            if (finalConn.responseCode !in 200..299) {
                return@withContext DownloadResult(null, "download_failed_http_${finalConn.responseCode}")
            }
            val declared = finalConn.contentLengthLong
            if (declared > MAX_APK_BYTES) {
                return@withContext DownloadResult(null, "download_too_large")
            }
            finalConn.inputStream.use { input ->
                targetFile.outputStream().use { output ->
                    val buffer = ByteArray(DEFAULT_BUFFER_SIZE)
                    var total = 0L
                    while (true) {
                        val read = input.read(buffer)
                        if (read <= 0) break
                        total += read
                        if (total > MAX_APK_BYTES) {
                            return@withContext DownloadResult(null, "download_too_large")
                        }
                        output.write(buffer, 0, read)
                    }
                }
            }

            if (!isSameSignature(context, targetFile)) {
                targetFile.delete()
                return@withContext DownloadResult(null, "signature_mismatch")
            }

            val pkgInfo = context.packageManager.getPackageArchiveInfo(
                targetFile.absolutePath,
                android.content.pm.PackageManager.GET_SIGNING_CERTIFICATES,
            )
            val expectedPackage = context.packageName
            if (pkgInfo == null || pkgInfo.packageName != expectedPackage) {
                targetFile.delete()
                return@withContext DownloadResult(null, "package_mismatch")
            }
            val installedVersionCode = androidx.core.content.pm.PackageInfoCompat.getLongVersionCode(
                context.packageManager.getPackageInfo(context.packageName, 0)
            )
            val incomingVersionCode = androidx.core.content.pm.PackageInfoCompat.getLongVersionCode(pkgInfo)
            if (incomingVersionCode <= installedVersionCode) {
                targetFile.delete()
                return@withContext DownloadResult(null, "downgrade_rejected")
            }

            val digest = MessageDigest.getInstance("SHA-256")
            targetFile.inputStream().use { input ->
                val buffer = ByteArray(DEFAULT_BUFFER_SIZE)
                while (true) {
                    val read = input.read(buffer)
                    if (read <= 0) break
                    digest.update(buffer, 0, read)
                }
            }
            val actual = digest.digest().joinToString("") { "%02x".format(it) }
            if (!MessageDigest.isEqual(
                    actual.lowercase(java.util.Locale.US).toByteArray(),
                    normalizedExpectedSha256.toByteArray(),
                )) {
                targetFile.delete()
                return@withContext DownloadResult(null, "hash_mismatch")
            }

            installApk(context, targetFile)
            DownloadResult(targetFile)
        } catch (e: Exception) {
            Log.e(TAG, "Update download/install failed: ${e.message}", e)
            try { outFile?.delete() } catch (_: Exception) {}
            DownloadResult(null, e.message)
        } finally {
            try { conn?.disconnect() } catch (_: Exception) {}
        }
    }

    /**
     * A package can only be installed over this one if it is signed with the same key,
     * so the pre-check is a fail-fast guard, not the sole defense.
     */
    @Suppress("DEPRECATION")
    private fun isSameSignature(context: Context, apk: File): Boolean {
        return try {
            val pm = context.packageManager
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.P) {
                val installed = pm.getPackageInfo(context.packageName, android.content.pm.PackageManager.GET_SIGNING_CERTIFICATES)
                    .signingInfo!!.apkContentsSigners
                val incoming = pm.getPackageArchiveInfo(apk.absolutePath, android.content.pm.PackageManager.GET_SIGNING_CERTIFICATES)
                    ?.signingInfo?.apkContentsSigners
                if (incoming == null) {
                    Log.w(TAG, "Could not read signatures from downloaded APK")
                    return false
                }
                val installedKeys = installed.map { digestHex(it.toByteArray()) }.toSet()
                val incomingKeys = incoming.map { digestHex(it.toByteArray()) }.toSet()
                installedKeys.intersect(incomingKeys).isNotEmpty()
            } else {
                @Suppress("DEPRECATION")
                val installed = pm.getPackageInfo(context.packageName, android.content.pm.PackageManager.GET_SIGNATURES)
                @Suppress("DEPRECATION")
                val incoming = pm.getPackageArchiveInfo(apk.absolutePath, android.content.pm.PackageManager.GET_SIGNATURES)
                val installedHex = installed.signatures?.firstOrNull()?.toByteArray()?.let { sig -> digestHex(sig) }
                val incomingHex = incoming?.signatures?.firstOrNull()?.toByteArray()?.let { sig -> digestHex(sig) }
                installedHex != null && installedHex == incomingHex
            }
        } catch (e: Exception) {
            Log.w(TAG, "Signature pre-check failed: ${e.message}")
            false
        }
    }

    private fun digestHex(bytes: ByteArray): String =
        MessageDigest.getInstance("SHA-256").digest(bytes).joinToString("") { "%02x".format(it) }

    private fun installApk(context: Context, apk: File) {
        val packageInstaller = context.packageManager.packageInstaller
        val params = PackageInstaller.SessionParams(PackageInstaller.SessionParams.MODE_FULL_INSTALL).apply {
            setAppPackageName(context.packageName)
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) {
                setRequireUserAction(PackageInstaller.SessionParams.USER_ACTION_REQUIRED)
            }
        }
        val sessionId = packageInstaller.createSession(params)
        packageInstaller.openSession(sessionId).use { session ->
            session.openWrite("tether-update", 0, apk.length()).use { out ->
                apk.inputStream().use { input ->
                    input.copyTo(out)
                }
                session.fsync(out)
            }
            val intent = Intent(context, PackageInstallStatusReceiver::class.java).apply {
                action = ACTION_PACKAGE_INSTALL_STATUS
                setPackage(context.packageName)
            }
            val flags = PendingIntent.FLAG_UPDATE_CURRENT or (if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) PendingIntent.FLAG_MUTABLE else 0)
            val pendingIntent = PendingIntent.getBroadcast(
                context,
                sessionId,
                intent,
                flags
            )
            session.commit(pendingIntent.intentSender)
        }
        apk.delete()
    }
}
