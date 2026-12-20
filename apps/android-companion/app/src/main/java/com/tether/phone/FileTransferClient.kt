package com.tether.phone

import android.annotation.SuppressLint
import android.content.Context
import android.net.Uri
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import okhttp3.*
import okhttp3.ConnectionSpec
import okhttp3.TlsVersion
import okhttp3.MediaType.Companion.toMediaTypeOrNull
import okio.BufferedSink
import okio.Buffer
import org.json.JSONArray
import org.json.JSONObject
import okhttp3.RequestBody.Companion.toRequestBody
import java.io.IOException
import java.io.FileInputStream
import java.io.FileOutputStream
import java.util.UUID
import java.net.Socket
import java.security.MessageDigest
import java.nio.ByteBuffer
import java.io.ByteArrayOutputStream
import java.security.Principal
import java.security.PrivateKey
import java.security.SecureRandom
import java.security.cert.CertificateException
import java.security.cert.X509Certificate
import java.util.Locale
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.TimeUnit
import javax.net.ssl.HostnameVerifier
import javax.net.ssl.KeyManager
import javax.net.ssl.SSLContext
import javax.net.ssl.SSLEngine
import javax.net.ssl.TrustManager
import javax.net.ssl.X509ExtendedKeyManager
import javax.net.ssl.X509ExtendedTrustManager

data class FileNode(
    val name: String,
    val isDirectory: Boolean,
    val size: Long,
    val modifiedMs: Long,
    val path: String
)

@SuppressLint("CustomX509TrustManager")
class TetherPinnedTrustManager(
    private val context: Context?,
    private val overridePinnedKey: ByteArray? = null
) : X509ExtendedTrustManager() {

    @Volatile
    private var lastVerifiedCert: X509Certificate? = null

    init {
        try {
            val service = TetherLanService.instance
            val peerCert = service?.getActivePeerCertificate()
            if (peerCert != null) {
                lastVerifiedCert = peerCert
            }
        } catch (_: Exception) { }
    }

    override fun checkClientTrusted(chain: Array<out X509Certificate>?, authType: String?) {
        throw CertificateException("Client certificates are not supported by this trust manager")
    }

    override fun checkServerTrusted(chain: Array<out X509Certificate>?, authType: String?) {
        verifyPinning(chain)
    }

    override fun checkClientTrusted(chain: Array<out X509Certificate>?, authType: String?, socket: Socket?) {
        throw CertificateException("Client certificates are not supported by this trust manager")
    }

    override fun checkServerTrusted(chain: Array<out X509Certificate>?, authType: String?, socket: Socket?) {
        verifyPinning(chain)
    }

    override fun checkClientTrusted(chain: Array<out X509Certificate>?, authType: String?, engine: SSLEngine?) {
        throw CertificateException("Client certificates are not supported by this trust manager")
    }

    override fun checkServerTrusted(chain: Array<out X509Certificate>?, authType: String?, engine: SSLEngine?) {
        verifyPinning(chain)
    }

    override fun getAcceptedIssuers(): Array<X509Certificate> {
        val cert = lastVerifiedCert
        return if (cert != null) arrayOf(cert) else arrayOf()
    }

    /**
     * Platform-extension method invoked via reflection by Android's [android.net.http.X509TrustManagerExtensions]
     * during OkHttp CertificateChainCleaner execution.
     */
    fun checkServerTrusted(chain: Array<X509Certificate>, authType: String?, host: String?): List<X509Certificate> {
        verifyPinning(chain)
        return chain.toList()
    }

    fun verifyPinning(chain: Array<out X509Certificate>?) {
        if (chain.isNullOrEmpty()) {
            throw CertificateException("Server certificate chain is null or empty")
        }
        for (cert in chain) {
            try {
                cert.checkValidity()
            } catch (e: Exception) {
                throw CertificateException("Certificate in chain is invalid or expired: ${e.message}", e)
            }
        }

        val leaf = chain[0]
        val basicConstraints = leaf.basicConstraints
        val keyUsage = leaf.keyUsage
        val isCa = (basicConstraints != -1) || (keyUsage != null && keyUsage.size > 5 && keyUsage[5])
        if (isCa) {
            throw CertificateException("Leaf certificate cannot be a CA certificate; end-entity identity certificate expected")
        }

        val pubKey = leaf.publicKey
            ?: throw CertificateException("Leaf certificate public key is null")
        val algorithm = pubKey.algorithm
        if (algorithm == null || (!algorithm.equals("EC", ignoreCase = true) && !algorithm.equals("ECDSA", ignoreCase = true))) {
            throw CertificateException("Leaf certificate public key algorithm is '$algorithm'; expected EC or ECDSA")
        }
        val presentedKeyBytes = pubKey.encoded
        if (presentedKeyBytes == null || presentedKeyBytes.isEmpty()) {
            throw CertificateException("Leaf certificate public key encoded bytes are null or empty")
        }

        val pinnedBytes = FileTransferClient.resolvePinnedKey(context, overridePinnedKey)

        if (pinnedBytes == null || pinnedBytes.isEmpty()) {
            throw CertificateException("No pinned host public key found. Refusing untrusted peer connection.")
        }

        if (!MessageDigest.isEqual(pinnedBytes, presentedKeyBytes)) {
            throw CertificateException("Certificate pinning failed: presented server public key does not match pinned identity.")
        }

        lastVerifiedCert = leaf
    }
}

object FileTransferClient {

    private val clientCache = ConcurrentHashMap<String, OkHttpClient>()

    fun clearCache() {
        val clients = clientCache.values.toList()
        clientCache.clear()
        for (client in clients) {
            try { client.connectionPool.evictAll() } catch (_: Exception) {}
            try { client.dispatcher.executorService.shutdown() } catch (_: Exception) {}
        }
    }

    fun resolveContext(providedContext: Context?): Context? {
        return providedContext
            ?: TetherLanService.instance
            ?: try { TetherApplication.instance } catch (_: Exception) { null }
    }

    fun resolvePinnedKey(providedContext: Context?, customPinnedKey: ByteArray?): ByteArray? {
        if (customPinnedKey != null && customPinnedKey.isNotEmpty()) {
            return customPinnedKey
        }

        val targetContext = resolveContext(providedContext)
        if (targetContext != null) {
            val engine = ProductionSecurityEngine()
            when (val pinResult = engine.getPinnedKeyResult(targetContext)) {
                is PinnedKeyResult.Present -> return pinResult.keyBytes
                is PinnedKeyResult.Corrupted -> {
                    throw IllegalStateException("Cannot resolve pinned key: stored pin is corrupted or inaccessible")
                }
                is PinnedKeyResult.Unprovisioned -> { /* Fall through to active peer key if connected */ }
            }
        }

        val service = TetherLanService.instance
        if (service != null &&
            (service.currentState == TransportState.READY || service.currentState == TransportState.AUTHENTICATED)) {
            return try {
                service.getActivePeerPublicKeyBytes()
            } catch (_: Exception) {
                null
            }
        }

        return null
    }

    private fun addAuthAndProofHeaders(
        builder: Request.Builder,
        token: String,
        context: Context?,
        customPinnedKey: ByteArray?
    ) {
        val timestampMs = System.currentTimeMillis().toString()
        val resolvedContext = resolveContext(context)
            ?: throw IllegalStateException("Android context is required for the PQ identity key.")
        val pinnedKey = resolvePinnedKey(resolvedContext, customPinnedKey)
            ?: throw IllegalStateException("Cannot execute file transfer request: Host public key is not pinned or resolved.")

        val unsignedRequest = builder.build()
        val requestTarget = unsignedRequest.url.encodedPath +
            (unsignedRequest.url.encodedQuery?.let { "?$it" } ?: "")
        val fileDigest = unsignedRequest.header("X-Tether-File-SHA512")
        val contentSha512 = if (!fileDigest.isNullOrBlank()) {
            fileDigest.lowercase(Locale.US)
        } else {
            val body = unsignedRequest.body
            if (body == null) {
                sha512Hex(ByteArray(0))
            } else {
                val declaredLength = body.contentLength()
                if (declaredLength > 64L * 1024L) {
                    throw IllegalStateException("Signed control request body exceeds the 64 KiB limit.")
                }
                val buffer = Buffer()
                body.writeTo(buffer)
                if (buffer.size > 64L * 1024L) {
                    throw IllegalStateException("Signed control request body exceeds the 64 KiB limit.")
                }
                val bytes = buffer.readByteArray()
                try { sha512Hex(bytes) } finally { bytes.fill(0) }
            }
        }
        if (contentSha512.length != 128 || contentSha512.any { it !in '0'..'9' && it !in 'a'..'f' }) {
            throw IllegalStateException("Cannot sign request with an invalid SHA-512 content digest.")
        }

        val winSpkiBase64 = android.util.Base64.encodeToString(pinnedKey, android.util.Base64.NO_WRAP)
        val proofData = buildRequestProofTranscript(
            token, timestampMs, winSpkiBase64, unsignedRequest.method, requestTarget, contentSha512
        )
        val signatureBytes = try {
            ProductionSecurityEngine().signWithPqcIdentityKey(resolvedContext, proofData)
        } catch (e: Exception) {
            throw IllegalStateException("Failed to sign request client proof with device identity key: ${e.message}", e)
        } finally {
            proofData.fill(0)
        }
        val proofBase64 = android.util.Base64.encodeToString(signatureBytes, android.util.Base64.NO_WRAP)

        builder
            .header("Authorization", "Bearer $token")
            .header("X-Tether-Client-Proof", proofBase64)
            .header("X-Tether-Client-Timestamp", timestampMs)
            .header("X-Tether-Client-WinSpki", winSpkiBase64)
            .header("X-Tether-Content-SHA512", contentSha512)
    }


    private fun sha512Hex(bytes: ByteArray): String =
        MessageDigest.getInstance("SHA-512").digest(bytes)
            .joinToString("") { "%02x".format(it) }

    private fun buildRequestProofTranscript(
        token: String,
        timestampMs: String,
        serverSpki: String,
        method: String,
        requestTarget: String,
        contentSha512: String
    ): ByteArray {
        val fields = listOf(
            "TETHER-HTTP-REQUEST-PROOF-v2-MLDSA87",
            token,
            timestampMs,
            serverSpki,
            method.uppercase(Locale.US),
            requestTarget,
            contentSha512.lowercase(Locale.US)
        )
        val output = ByteArrayOutputStream()
        fields.forEach { field ->
            val encoded = field.toByteArray(Charsets.UTF_8)
            output.write(ByteBuffer.allocate(4).putInt(encoded.size).array())
            output.write(encoded)
        }
        return output.toByteArray()
    }

    private fun matchesKeyType(keyType: String?): Boolean {
        if (keyType.isNullOrBlank()) return true
        val typeUpper = keyType.uppercase(Locale.US)
        return typeUpper.contains("EC") || typeUpper.contains("ECDSA")
    }

    fun getPinnedClient(context: Context?, customPinnedKey: ByteArray? = null, host: String? = null): OkHttpClient {
        val pinnedKey = resolvePinnedKey(context, customPinnedKey)
        val hostPart = host?.trim() ?: ""
        // A 32-bit hash is not an identity: distinct host pins can collide and reuse a
        // client configured with another host's trust manager. Use the complete pin encoding.
        val pinCacheKey = pinnedKey?.let {
            android.util.Base64.encodeToString(
                it,
                android.util.Base64.URL_SAFE or android.util.Base64.NO_WRAP or android.util.Base64.NO_PADDING,
            )
        } ?: "UNPINNED"
        val cacheKey = "$pinCacheKey@$hostPart"

        return clientCache.getOrPut(cacheKey) {
            val trustManager = TetherPinnedTrustManager(context, customPinnedKey)

            val customKeyManager = object : X509ExtendedKeyManager() {
                override fun getClientAliases(keyType: String?, issuers: Array<out Principal>?): Array<String> {
                    return if (matchesKeyType(keyType)) arrayOf("TetherIdentity") else emptyArray()
                }

                override fun chooseClientAlias(keyType: Array<out String>?, issuers: Array<out Principal>?, socket: Socket?): String? {
                    val supportsEc = keyType == null || keyType.isEmpty() || keyType.any { matchesKeyType(it) }
                    return if (supportsEc) "TetherIdentity" else null
                }

                override fun chooseEngineClientAlias(keyType: Array<out String>?, issuers: Array<out Principal>?, engine: SSLEngine?): String? {
                    val supportsEc = keyType == null || keyType.isEmpty() || keyType.any { matchesKeyType(it) }
                    return if (supportsEc) "TetherIdentity" else null
                }

                override fun getServerAliases(keyType: String?, issuers: Array<out Principal>?): Array<String> = emptyArray()
                override fun chooseServerAlias(keyType: String?, issuers: Array<out Principal>?, socket: Socket?): String? = null
                override fun chooseEngineServerAlias(keyType: String?, issuers: Array<out Principal>?, engine: SSLEngine?): String? = null

                override fun getCertificateChain(alias: String?): Array<X509Certificate>? {
                    return try {
                        val engine = ProductionSecurityEngine()
                        arrayOf(engine.getIdentityCertificate())
                    } catch (_: Exception) {
                        null
                    }
                }

                override fun getPrivateKey(alias: String?): PrivateKey? {
                    return try {
                        ProductionSecurityEngine().getIdentityPrivateKey()
                    } catch (_: Exception) {
                        null
                    }
                }
            }

            val sslContext = SSLContext.getInstance("TLSv1.3").apply {
                init(arrayOf<KeyManager>(customKeyManager), arrayOf<TrustManager>(trustManager), SecureRandom())
            }

            val hostnameVerifier = HostnameVerifier { _, session ->
                try {
                    val certs = session.peerCertificates
                    if (certs.isEmpty() || certs[0] !is X509Certificate) return@HostnameVerifier false
                    val leaf = certs[0] as X509Certificate
                    val resolvedKey = resolvePinnedKey(context, customPinnedKey)
                    if (resolvedKey == null || resolvedKey.isEmpty()) return@HostnameVerifier false
                    MessageDigest.isEqual(resolvedKey, leaf.publicKey.encoded)
                } catch (_: Exception) {
                    false
                }
            }

            val pinnerBuilder = CertificatePinner.Builder()
            if (pinnedKey != null && pinnedKey.isNotEmpty()) {
                val sha256 = MessageDigest.getInstance("SHA-256").digest(pinnedKey)
                val pinBase64 = android.util.Base64.encodeToString(sha256, android.util.Base64.NO_WRAP)
                val pin = "sha256/$pinBase64"
                if (hostPart.isNotEmpty()) {
                    pinnerBuilder.add(hostPart, pin)
                }
                pinnerBuilder.add("localhost", pin)
                pinnerBuilder.add("127.0.0.1", pin)
                pinnerBuilder.add("*.local", pin)
            }

            OkHttpClient.Builder()
                .sslSocketFactory(sslContext.socketFactory, trustManager)
                .connectionSpecs(listOf(
                    ConnectionSpec.Builder(ConnectionSpec.MODERN_TLS)
                        .tlsVersions(TlsVersion.TLS_1_3)
                        .build()
                ))
                .hostnameVerifier(hostnameVerifier)
                .certificatePinner(pinnerBuilder.build())
                .connectTimeout(30, TimeUnit.SECONDS)
                .readTimeout(60, TimeUnit.SECONDS)
                .writeTimeout(60, TimeUnit.SECONDS)
                .build()
        }
    }

    fun getStreamingClient(
        context: Context?,
        customPinnedKey: ByteArray? = null,
        host: String? = null
    ): OkHttpClient {
        val base = getPinnedClient(context, customPinnedKey, host)
        val pinnedKey = resolvePinnedKey(context, customPinnedKey)
            ?: throw IllegalStateException("Host public key must be pinned before initiating desktop streaming.")
        val sha256 = MessageDigest.getInstance("SHA-256").digest(pinnedKey)
        val pinBase64 = android.util.Base64.encodeToString(sha256, android.util.Base64.NO_WRAP)
        val pin = "sha256/$pinBase64"
        val hostPart = host?.trim() ?: ""

        val pinnerBuilder = CertificatePinner.Builder()
        if (hostPart.isNotEmpty()) {
            pinnerBuilder.add(hostPart, pin)
        }
        pinnerBuilder.add("localhost", pin)
        pinnerBuilder.add("127.0.0.1", pin)
        pinnerBuilder.add("*.local", pin)

        return base.newBuilder()
            .certificatePinner(pinnerBuilder.build())
            .readTimeout(0, TimeUnit.MILLISECONDS)
            .build()
    }

    fun openDesktopStream(
        hostIp: String,
        token: String,
        targetFps: Int,
        targetQuality: Int,
        windowId: Long?,
        context: Context?,
        customPinnedKey: ByteArray? = null,
        onCallCreated: ((Call) -> Unit)? = null
    ): Response {
        val client = getStreamingClient(context, customPinnedKey, hostIp)
        val urlBuilder = HttpUrl.Builder()
            .scheme("https")
            .host(hostIp)
            .port(TetherNetworkConstants.FILE_TRANSFER_PORT)
            .addPathSegment("api")
            .addPathSegment("desktop")
            .addPathSegment("stream")
            .addQueryParameter("fps", targetFps.toString())
            .addQueryParameter("quality", targetQuality.toString())

        if (windowId != null && windowId != 0L) {
            urlBuilder.addQueryParameter("windowId", windowId.toString())
        }

        val requestBuilder = Request.Builder().url(urlBuilder.build())
        addAuthAndProofHeaders(requestBuilder, token, context, customPinnedKey)
        val call = client.newCall(requestBuilder.build())
        // Expose the call before execute() blocks so the screen can cancel the
        // underlying socket when the viewer pauses or leaves composition.
        onCallCreated?.invoke(call)
        return call.execute()
    }

    fun openDesktopVideo(
        hostIp: String,
        token: String,
        targetFps: Int,
        bitrateKbps: Int,
        windowId: Long?,
        context: Context?,
        customPinnedKey: ByteArray? = null,
        onCallCreated: ((Call) -> Unit)? = null
    ): Response {
        val supportedRates = setOf(30, 60, 90, 120, 144, 165, 240)
        require(targetFps in supportedRates) { "Unsupported video FPS operating point" }
        val client = getStreamingClient(context, customPinnedKey, hostIp)
        val urlBuilder = HttpUrl.Builder()
            .scheme("https")
            .host(hostIp)
            .port(TetherNetworkConstants.FILE_TRANSFER_PORT)
            .addPathSegment("api")
            .addPathSegment("desktop")
            .addPathSegment("video")
            .addQueryParameter("fps", targetFps.toString())
            .addQueryParameter("bitrateKbps", bitrateKbps.coerceIn(500, 100000).toString())
        if (windowId != null && windowId != 0L) {
            urlBuilder.addQueryParameter("windowId", windowId.toString())
        }
        val requestBuilder = Request.Builder().url(urlBuilder.build())
        addAuthAndProofHeaders(requestBuilder, token, context, customPinnedKey)
        val call = client.newCall(requestBuilder.build())
        onCallCreated?.invoke(call)
        return call.execute()
    }

    private class AuthTokenExpiredException : RuntimeException()

    private suspend fun <T> executeWithAuthRetry(
        client: OkHttpClient,
        token: String,
        refreshToken: (suspend () -> String)?,
        context: Context?,
        customPinnedKey: ByteArray?,
        buildRequest: (String) -> Request.Builder,
        block: (Response) -> T
    ): T {
        var currentToken = token
        var retried = false
        while (true) {
            val requestBuilder = buildRequest(currentToken)
            addAuthAndProofHeaders(requestBuilder, currentToken, context, customPinnedKey)
            try {
                return client.newCall(requestBuilder.build()).executeWithDiagnostics { response ->
                    if (response.code == 401 && !retried && refreshToken != null) {
                        throw AuthTokenExpiredException()
                    }
                    block(response)
                }
            } catch (_: AuthTokenExpiredException) {
                retried = true
                currentToken = refreshToken!!()
            }
        }
    }

    private inline fun <T> Call.executeWithDiagnostics(block: (Response) -> T): T {
        try {
            return execute().use(block)
        } catch (e: javax.net.ssl.SSLException) {
            val msg = e.message ?: ""
            if (msg.contains("I/O error during system call") || msg.contains("ssl=")) {
                throw Exception("File transfer TLS connection was reset by host server. Verify server identity trust and service status.", e)
            }
            throw Exception("File transfer TLS handshake failed: ${e.message}", e)
        } catch (e: java.net.SocketException) {
            throw Exception("File transfer socket error: ${e.message}", e)
        } catch (e: IOException) {
            throw Exception("File transfer network I/O error: ${e.message}", e)
        }
    }

    suspend fun listDirectory(
        hostIp: String,
        path: String?,
        token: String,
        context: Context? = null,
        customPinnedKey: ByteArray? = null,
        refreshToken: (suspend () -> String)? = null
    ): List<FileNode> = withContext(Dispatchers.IO) {
        val client = getPinnedClient(context, customPinnedKey, hostIp)

        fun buildUrl(): HttpUrl {
            val urlBuilder = HttpUrl.Builder()
                .scheme("https")
                .host(hostIp)
                .port(TetherNetworkConstants.FILE_TRANSFER_PORT)
                .addPathSegment("api")
                .addPathSegment("fs")
                .addPathSegment("list")

            if (!path.isNullOrEmpty()) {
                urlBuilder.addQueryParameter("path", path)
            }
            return urlBuilder.build()
        }

        executeWithAuthRetry(
            client, token, refreshToken, context, customPinnedKey,
            buildRequest = { Request.Builder().url(buildUrl()) }
        ) { response ->
            if (!response.isSuccessful) {
                throw Exception("Failed to list directory: ${response.code} ${response.message}")
            }
            val responseBody = response.body?.string() ?: throw Exception("Empty response body")
            val jsonArray = JSONArray(responseBody)
            val result = mutableListOf<FileNode>()
            for (i in 0 until jsonArray.length()) {
                val obj = jsonArray.getJSONObject(i)
                result.add(
                    FileNode(
                        name = obj.getString("name"),
                        isDirectory = obj.getBoolean("isDirectory"),
                        size = obj.optLong("size", 0L),
                        modifiedMs = parseLastModified(obj),
                        path = obj.getString("path")
                    )
                )
            }
            result.sortedWith(compareBy({ !it.isDirectory }, { it.name.lowercase() }))
        }
    }

    private fun parseLastModified(obj: JSONObject): Long {
        if (obj.isNull("lastModified")) return 0L
        val raw = obj.opt("lastModified") ?: return 0L
        if (raw is Number) return raw.toLong()
        val text = raw.toString().trim()
        if (text.isEmpty()) return 0L
        text.toLongOrNull()?.let { return it }
        return try {
            java.time.OffsetDateTime.parse(text).toInstant().toEpochMilli()
        } catch (_: Exception) {
            try {
                java.time.Instant.parse(text).toEpochMilli()
            } catch (_: Exception) { 0L }
        }
    }

    fun queryDisplayName(context: Context, uri: Uri): String {
        if (uri.scheme == "content") {
            try {
                context.contentResolver.query(uri, arrayOf(android.provider.OpenableColumns.DISPLAY_NAME), null, null, null)?.use { cursor ->
                    if (cursor.moveToFirst()) {
                        val idx = cursor.getColumnIndex(android.provider.OpenableColumns.DISPLAY_NAME)
                        if (idx >= 0) {
                            val name = cursor.getString(idx)
                            if (!name.isNullOrBlank()) return name
                        }
                    }
                }
            } catch (_: Exception) {}
        }
        return uri.lastPathSegment?.substringAfterLast('/')?.ifBlank { null } ?: "file_${System.currentTimeMillis()}"
    }

    suspend fun downloadFile(
        hostIp: String,
        path: String,
        destUri: Uri,
        context: Context,
        token: String,
        customPinnedKey: ByteArray? = null,
        onProgress: ((bytesTransferred: Long, totalBytes: Long, speedBps: Long, etaSec: Long) -> Unit)? = null,
        refreshToken: (suspend () -> String)? = null
    ) = withContext(Dispatchers.IO) {
        val client = getPinnedClient(context, customPinnedKey, hostIp)
        val resolvedFileName = path.substringAfterLast('\\').substringAfterLast('/').ifBlank { "downloaded_file" }
        val transferId = UUID.randomUUID().hashCode() and Int.MAX_VALUE
        var stagingFile: java.io.File? = null

        val url = HttpUrl.Builder()
            .scheme("https")
            .host(hostIp)
            .port(TetherNetworkConstants.FILE_TRANSFER_PORT)
            .addPathSegment("api")
            .addPathSegment("fs")
            .addPathSegment("download")
            .addQueryParameter("path", path)
            .build()

        try {
            executeWithAuthRetry(
                client, token, refreshToken, context, customPinnedKey,
                buildRequest = { Request.Builder().url(url) }
            ) { response ->
                if (!response.isSuccessful) {
                    val detail = response.body?.string()?.take(512)?.takeIf { it.isNotBlank() }?.let { ": $it" } ?: ""
                    throw IOException("Failed to download file: HTTP ${response.code} ${response.message}$detail")
                }
                val body = response.body ?: throw IOException("Empty response body")
                val totalBytes = body.contentLength()

                val expectedHashHex = response.header("X-Tether-File-SHA512")
                    ?.trim()
                    ?.lowercase(Locale.US)
                    ?: throw IOException("Host omitted the required SHA-512 integrity header")
                if (expectedHashHex.length != 128 || expectedHashHex.any { it !in '0'..'9' && it !in 'a'..'f' }) {
                    throw IOException("Host supplied a malformed SHA-512 integrity header")
                }

                val digest = MessageDigest.getInstance("SHA-512")
                val startTime = System.currentTimeMillis()
                var lastProgressTime = 0L
                var totalBytesRead = 0L
                val freeCacheBytes = context.cacheDir.usableSpace
                if (totalBytes > 0 && freeCacheBytes < totalBytes + 16L * 1024L * 1024L) {
                    throw IOException("Insufficient free storage to stage the download safely")
                }
                stagingFile = java.io.File.createTempFile("tether-download-", ".part", context.cacheDir)

                // Never expose unverified network bytes at the user-selected destination.
                // Stage privately, validate the exact length and digest, then commit.
                FileOutputStream(stagingFile!!).use { outputStream ->
                    body.byteStream().use { inputStream ->
                        val buffer = ByteArray(128 * 1024)
                        var bytesRead: Int
                        while (inputStream.read(buffer).also { bytesRead = it } != -1) {
                            totalBytesRead += bytesRead
                            if (totalBytes >= 0L && totalBytesRead > totalBytes) {
                                throw IOException("Downloaded content exceeded the advertised file length")
                            }
                            outputStream.write(buffer, 0, bytesRead)
                            digest.update(buffer, 0, bytesRead)

                            val now = System.currentTimeMillis()
                            if (now - lastProgressTime >= 250 || (totalBytes > 0L && totalBytesRead >= totalBytes)) {
                                lastProgressTime = now
                                val elapsedSec = (now - startTime).coerceAtLeast(1) / 1000.0
                                val speedBps = (totalBytesRead / elapsedSec).toLong()
                                val effectiveTotal = if (totalBytes > 0L) totalBytes else totalBytesRead
                                val etaSec = if (speedBps > 0 && effectiveTotal > totalBytesRead) (effectiveTotal - totalBytesRead) / speedBps else 0L
                                onProgress?.invoke(totalBytesRead, effectiveTotal, speedBps, etaSec)
                                FileTransferNotificationManager.showProgress(
                                    context, transferId, resolvedFileName, false, totalBytesRead, effectiveTotal, speedBps, etaSec
                                )
                            }
                        }
                    }
                    outputStream.fd.sync()
                }

                if (totalBytes >= 0L && totalBytesRead != totalBytes) {
                    throw IOException("Downloaded file length mismatch: expected $totalBytes bytes, received $totalBytesRead")
                }

                val actualHashHex = digest.digest().joinToString("") { "%02x".format(it) }
                if (!MessageDigest.isEqual(
                        expectedHashHex.toByteArray(Charsets.US_ASCII),
                        actualHashHex.toByteArray(Charsets.US_ASCII)
                    )) {
                    throw IOException("SHA-512 integrity verification failed; destination was not modified")
                }

                // Only touch the selected destination after the staged file passes all checks.
                context.contentResolver.openOutputStream(destUri, "wt")?.use { outputStream ->
                    FileInputStream(stagingFile!!).use { inputStream ->
                        val buffer = ByteArray(128 * 1024)
                        var bytesRead: Int
                        while (inputStream.read(buffer).also { bytesRead = it } != -1) {
                            outputStream.write(buffer, 0, bytesRead)
                        }
                    }
                    outputStream.flush()
                } ?: throw IOException("Could not open destination URI for writing")

                val savedDisplayPath = destUri.path?.substringAfterLast(':') ?: destUri.lastPathSegment ?: resolvedFileName
                FileTransferNotificationManager.showComplete(
                    context, transferId, resolvedFileName, false, destUri, savedDisplayPath
                )
            }
        } catch (e: Exception) {
            FileTransferNotificationManager.showError(
                context, transferId, resolvedFileName, false, e.message ?: "Download failed"
            )
            throw e
        } finally {
            try { stagingFile?.delete() } catch (_: Exception) { }
        }
    }

    suspend fun uploadFile(
        hostIp: String,
        sourceUri: Uri,
        destPath: String,
        context: Context,
        token: String,
        customPinnedKey: ByteArray? = null,
        onProgress: ((bytesTransferred: Long, totalBytes: Long, speedBps: Long, etaSec: Long) -> Unit)? = null,
        refreshToken: (suspend () -> String)? = null
    ) = withContext(Dispatchers.IO) {
        // Snapshot the provider URI exactly once. Some document/cloud providers do not
        // guarantee that two independently opened streams return identical bytes.
        // Hashing one stream and uploading a second can otherwise produce HTTP 400.
        val client = getPinnedClient(context, customPinnedKey, hostIp)
            .newBuilder()
            .retryOnConnectionFailure(false)
            .followRedirects(false)
            .followSslRedirects(false)
            .build()
        val resolvedFileName = queryDisplayName(context, sourceUri)
        val transferId = UUID.randomUUID().hashCode() and Int.MAX_VALUE
        // An empty destination means "use the host's default Downloads folder".
        // Preserve the host path separator: POSIX hosts use '/', Windows hosts use '\'.
        val separator = if (destPath.endsWith("/")) "/" else "\\"
        val effectiveDestPath = when {
            destPath.isBlank() -> ""
            destPath.endsWith("\\") || destPath.endsWith("/") ->
                destPath.trimEnd('\\', '/') + separator + resolvedFileName
            else -> destPath
        }

        val url = HttpUrl.Builder()
            .scheme("https")
            .host(hostIp)
            .port(TetherNetworkConstants.FILE_TRANSFER_PORT)
            .addPathSegment("api")
            .addPathSegment("fs")
            .addPathSegment("upload")
            .addQueryParameter("path", effectiveDestPath)
            .build()

        val contentResolver = context.contentResolver
        val mimeType = contentResolver.getType(sourceUri) ?: "application/octet-stream"
        val expectedSourceSize = try {
            contentResolver.openFileDescriptor(sourceUri, "r")?.use { it.statSize } ?: -1L
        } catch (_: Exception) { -1L }

        val stagedFile = java.io.File.createTempFile("tether-upload-", ".part", context.cacheDir)
        try {
            if (expectedSourceSize > 0 && context.cacheDir.usableSpace < expectedSourceSize + 16L * 1024L * 1024L) {
                throw IOException("Insufficient free storage to stage the upload safely")
            }
            val digest = MessageDigest.getInstance("SHA-512")
            var stagedBytes = 0L
            contentResolver.openInputStream(sourceUri)?.use { input ->
                FileOutputStream(stagedFile).use { output ->
                    val buffer = ByteArray(128 * 1024)
                    var read: Int
                    while (input.read(buffer).also { read = it } != -1) {
                        stagedBytes += read
                        if (stagedBytes > 4L * 1024L * 1024L * 1024L) {
                            throw IOException("File exceeds the 4 GiB transfer limit")
                        }
                        digest.update(buffer, 0, read)
                        output.write(buffer, 0, read)
                    }
                    output.fd.sync()
                }
            } ?: throw IOException("Could not open shared file URI for reading")

            if (expectedSourceSize >= 0L && stagedBytes != expectedSourceSize) {
                throw IOException("Shared file changed or could not be read completely (expected $expectedSourceSize bytes, read $stagedBytes)")
            }
            val fileHashHex = digest.digest().joinToString("") { "%02x".format(it) }
            val startTime = System.currentTimeMillis()
            var lastProgressTime = 0L
            var totalBytesSent = 0L

            val requestBody = object : RequestBody() {
                override fun contentType(): MediaType? = mimeType.toMediaTypeOrNull()
                override fun contentLength(): Long = stagedFile.length()

                override fun writeTo(sink: BufferedSink) {
                    FileInputStream(stagedFile).use { input ->
                        val buffer = ByteArray(128 * 1024)
                        var read: Int
                        while (input.read(buffer).also { read = it } != -1) {
                            sink.write(buffer, 0, read)
                            totalBytesSent += read

                            val now = System.currentTimeMillis()
                            if (now - lastProgressTime >= 250 || totalBytesSent >= stagedBytes) {
                                lastProgressTime = now
                                val elapsedSec = (now - startTime).coerceAtLeast(1) / 1000.0
                                val speedBps = (totalBytesSent / elapsedSec).toLong()
                                val etaSec = if (speedBps > 0 && stagedBytes > totalBytesSent) (stagedBytes - totalBytesSent) / speedBps else 0L
                                onProgress?.invoke(totalBytesSent, stagedBytes, speedBps, etaSec)
                                FileTransferNotificationManager.showProgress(
                                    context, transferId, resolvedFileName, true, totalBytesSent, stagedBytes, speedBps, etaSec
                                )
                            }
                        }
                    }
                }
            }

            val headerFileName = resolvedFileName
                .map { c -> if (c.code in 0x20..0x7E && c != '/' && c != '\\' && c != '"' && c != ';') c else '_' }
                .joinToString("")
                .trim()
                .trim('.')
                .ifBlank { "upload.bin" }
                .take(200)
            val encodedHeaderFileName = try {
                java.net.URLEncoder.encode(resolvedFileName, "UTF-8").replace("+", "%20")
            } catch (_: Exception) {
                headerFileName
            }

            try {
                executeWithAuthRetry(
                    client, token, refreshToken, context, customPinnedKey,
                    buildRequest = { currentToken ->
                        Request.Builder()
                            .url(url)
                            .post(requestBody)
                            .header("X-Tether-File-SHA512", fileHashHex)
                            .header("X-Tether-File-Name", headerFileName)
                            .header("X-Tether-File-Name-UTF8", encodedHeaderFileName)
                    }
                ) { response ->
                    if (!response.isSuccessful) {
                        val detail = response.body?.string()?.take(512)?.takeIf { it.isNotBlank() }?.let { ": $it" } ?: ""
                        throw IOException("File upload rejected (HTTP ${response.code} ${response.message})$detail")
                    }
                    FileTransferNotificationManager.showComplete(
                        context, transferId, resolvedFileName, true, null, effectiveDestPath
                    )
                }
            } catch (e: Exception) {
                FileTransferNotificationManager.showError(
                    context, transferId, resolvedFileName, true, e.message ?: "Upload failed"
                )
                throw e
            }
        } finally {
            try { stagedFile.delete() } catch (_: Exception) { }
        }
    }

    suspend fun searchFiles(
        hostIp: String,
        path: String?,
        query: String,
        recursive: Boolean = true,
        token: String,
        context: Context? = null,
        customPinnedKey: ByteArray? = null,
        refreshToken: (suspend () -> String)? = null
    ): List<FileNode> = withContext(Dispatchers.IO) {
        val client = getPinnedClient(context, customPinnedKey, hostIp)
        fun buildUrl(): HttpUrl {
            val urlBuilder = HttpUrl.Builder()
                .scheme("https")
                .host(hostIp)
                .port(TetherNetworkConstants.FILE_TRANSFER_PORT)
                .addPathSegment("api")
                .addPathSegment("fs")
                .addPathSegment("search")
                .addQueryParameter("query", query)
                .addQueryParameter("recursive", recursive.toString())

            if (!path.isNullOrEmpty()) {
                urlBuilder.addQueryParameter("path", path)
            }
            return urlBuilder.build()
        }

        executeWithAuthRetry(
            client, token, refreshToken, context, customPinnedKey,
            buildRequest = { Request.Builder().url(buildUrl()) }
        ) { response ->
            if (!response.isSuccessful) {
                throw Exception("Failed to search files: ${response.code} ${response.message}")
            }
            val responseBody = response.body?.string() ?: throw Exception("Empty response body")
            val jsonArray = JSONArray(responseBody)
            val result = mutableListOf<FileNode>()
            for (i in 0 until jsonArray.length()) {
                val obj = jsonArray.getJSONObject(i)
                result.add(
                    FileNode(
                        name = obj.getString("name"),
                        isDirectory = obj.getBoolean("isDirectory"),
                        size = obj.optLong("size", 0L),
                        modifiedMs = parseLastModified(obj),
                        path = obj.getString("path")
                    )
                )
            }
            result
        }
    }

    suspend fun renameFile(
        hostIp: String,
        path: String,
        newName: String,
        token: String,
        context: Context? = null,
        customPinnedKey: ByteArray? = null,
        refreshToken: (suspend () -> String)? = null
    ): Boolean = withContext(Dispatchers.IO) {
        val client = getPinnedClient(context, customPinnedKey, hostIp)
        val url = HttpUrl.Builder()
            .scheme("https")
            .host(hostIp)
            .port(TetherNetworkConstants.FILE_TRANSFER_PORT)
            .addPathSegment("api")
            .addPathSegment("fs")
            .addPathSegment("rename")
            .build()

        val json = JSONObject().apply {
            put("path", path)
            put("newName", newName)
        }.toString()

        val body = json.toRequestBody("application/json; charset=utf-8".toMediaTypeOrNull())
        executeWithAuthRetry(
            client, token, refreshToken, context, customPinnedKey,
            buildRequest = { Request.Builder().url(url).post(body) }
        ) { response -> response.isSuccessful }
    }

    suspend fun moveFile(
        hostIp: String,
        sourcePath: String,
        destinationPath: String,
        token: String,
        context: Context? = null,
        customPinnedKey: ByteArray? = null,
        refreshToken: (suspend () -> String)? = null
    ): Boolean = withContext(Dispatchers.IO) {
        val client = getPinnedClient(context, customPinnedKey, hostIp)
        val url = HttpUrl.Builder()
            .scheme("https")
            .host(hostIp)
            .port(TetherNetworkConstants.FILE_TRANSFER_PORT)
            .addPathSegment("api")
            .addPathSegment("fs")
            .addPathSegment("move")
            .build()

        val json = JSONObject().apply {
            put("sourcePath", sourcePath)
            put("destinationPath", destinationPath)
        }.toString()

        val body = json.toRequestBody("application/json; charset=utf-8".toMediaTypeOrNull())
        executeWithAuthRetry(
            client, token, refreshToken, context, customPinnedKey,
            buildRequest = { Request.Builder().url(url).post(body) }
        ) { response -> response.isSuccessful }
    }

    suspend fun deleteFile(
        hostIp: String,
        path: String,
        permanent: Boolean,
        token: String,
        context: Context? = null,
        customPinnedKey: ByteArray? = null,
        refreshToken: (suspend () -> String)? = null
    ): Boolean = withContext(Dispatchers.IO) {
        val client = getPinnedClient(context, customPinnedKey, hostIp)
        val url = HttpUrl.Builder()
            .scheme("https")
            .host(hostIp)
            .port(TetherNetworkConstants.FILE_TRANSFER_PORT)
            .addPathSegment("api")
            .addPathSegment("fs")
            .addPathSegment("delete")
            .build()

        val json = JSONObject().apply {
            put("path", path)
            put("permanent", permanent)
        }.toString()

        val body = json.toRequestBody("application/json; charset=utf-8".toMediaTypeOrNull())
        executeWithAuthRetry(
            client, token, refreshToken, context, customPinnedKey,
            buildRequest = { Request.Builder().url(url).post(body) }
        ) { response -> response.isSuccessful }
    }

    suspend fun createDirectory(
        hostIp: String,
        path: String,
        name: String,
        token: String,
        context: Context? = null,
        customPinnedKey: ByteArray? = null,
        refreshToken: (suspend () -> String)? = null
    ): Boolean = withContext(Dispatchers.IO) {
        val client = getPinnedClient(context, customPinnedKey, hostIp)
        val url = HttpUrl.Builder()
            .scheme("https")
            .host(hostIp)
            .port(TetherNetworkConstants.FILE_TRANSFER_PORT)
            .addPathSegment("api")
            .addPathSegment("fs")
            .addPathSegment("mkdir")
            .build()

        val json = JSONObject().apply {
            put("path", path)
            put("name", name)
        }.toString()

        val body = json.toRequestBody("application/json; charset=utf-8".toMediaTypeOrNull())
        executeWithAuthRetry(
            client, token, refreshToken, context, customPinnedKey,
            buildRequest = { Request.Builder().url(url).post(body) }
        ) { response -> response.isSuccessful }
    }

    suspend fun emptyRecycleBin(
        hostIp: String,
        token: String,
        context: Context? = null,
        customPinnedKey: ByteArray? = null,
        refreshToken: (suspend () -> String)? = null
    ): Boolean = withContext(Dispatchers.IO) {
        val client = getPinnedClient(context, customPinnedKey, hostIp)
        val url = HttpUrl.Builder()
            .scheme("https")
            .host(hostIp)
            .port(TetherNetworkConstants.FILE_TRANSFER_PORT)
            .addPathSegment("api")
            .addPathSegment("fs")
            .addPathSegment("recycle-bin")
            .addPathSegment("empty")
            .build()

        val body = ByteArray(0).toRequestBody(null)
        executeWithAuthRetry(
            client, token, refreshToken, context, customPinnedKey,
            buildRequest = { Request.Builder().url(url).post(body) }
        ) { response -> response.isSuccessful }
    }

    suspend fun fetchDesktopWindows(
        hostIp: String,
        token: String,
        context: Context? = null,
        customPinnedKey: ByteArray? = null,
        refreshToken: (suspend () -> String)? = null
    ): List<DesktopWindow> = withContext(Dispatchers.IO) {
        val client = getPinnedClient(context, customPinnedKey, hostIp)
        val url = HttpUrl.Builder()
            .scheme("https")
            .host(hostIp)
            .port(TetherNetworkConstants.FILE_TRANSFER_PORT)
            .addPathSegment("api")
            .addPathSegment("desktop")
            .addPathSegment("windows")
            .build()

        executeWithAuthRetry(
            client, token, refreshToken, context, customPinnedKey,
            buildRequest = { Request.Builder().url(url) }
        ) { response ->
            if (!response.isSuccessful) {
                return@executeWithAuthRetry emptyList<DesktopWindow>()
            }
            val responseBody = response.body?.string() ?: return@executeWithAuthRetry emptyList<DesktopWindow>()
            val jsonArray = JSONArray(responseBody)
            val result = mutableListOf<DesktopWindow>()
            for (i in 0 until jsonArray.length()) {
                val obj = jsonArray.getJSONObject(i)
                val hwnd = obj.optLong("hwnd", obj.optLong("id", obj.optLong("Id", 0L)))
                val title = obj.optString("title", obj.optString("Title", ""))
                val processName = obj.optString("processName", obj.optString("ProcessName", obj.optString("appName", "")))
                val processId = obj.optInt("pid", obj.optInt("Pid", obj.optInt("processId", obj.optInt("ProcessId", 0))))
                val width = obj.optInt("width", obj.optInt("Width", 0))
                val height = obj.optInt("height", obj.optInt("Height", 0))
                val isMinimized = obj.optBoolean("isMinimized", obj.optBoolean("IsMinimized", false))
                val isMaximized = obj.optBoolean("isMaximized", obj.optBoolean("IsMaximized", false))
                val iconB64 = obj.optString("iconB64", obj.optString("IconB64", "")).ifEmpty { null }
                if (hwnd > 0L) {
                    result.add(
                        DesktopWindow(
                            hwnd = hwnd,
                            title = title,
                            processName = processName,
                            processId = processId,
                            width = width,
                            height = height,
                            iconB64 = iconB64,
                            isMinimized = isMinimized,
                            isMaximized = isMaximized
                        )
                    )
                }
            }
            result
        }
    }

    suspend fun fetchInstalledApps(
        hostIp: String,
        token: String,
        context: Context? = null,
        customPinnedKey: ByteArray? = null,
        refreshToken: (suspend () -> String)? = null
    ): List<InstalledAppItem> = withContext(Dispatchers.IO) {
        val client = getPinnedClient(context, customPinnedKey, hostIp)
        val url = HttpUrl.Builder()
            .scheme("https")
            .host(hostIp)
            .port(TetherNetworkConstants.FILE_TRANSFER_PORT)
            .addPathSegment("api")
            .addPathSegment("apps")
            .addPathSegment("catalog")
            .build()

        executeWithAuthRetry(
            client, token, refreshToken, context, customPinnedKey,
            buildRequest = { Request.Builder().url(url) }
        ) { response ->
            if (!response.isSuccessful) {
                return@executeWithAuthRetry emptyList<InstalledAppItem>()
            }
            val responseBody = response.body?.string() ?: return@executeWithAuthRetry emptyList<InstalledAppItem>()
            val jsonArray = JSONArray(responseBody)
            val result = mutableListOf<InstalledAppItem>()
            for (i in 0 until jsonArray.length()) {
                val obj = jsonArray.getJSONObject(i)
                val appPath = obj.optString("path", "").ifEmpty {
                    obj.optString("shortcutPath", obj.optString("ShortcutPath", ""))
                }
                val appName = obj.optString("name", obj.optString("Name", ""))
                val iconB64 = obj.optString("iconB64", obj.optString("IconB64", "")).ifEmpty { null }
                result.add(
                    InstalledAppItem(
                        name = appName,
                        path = appPath,
                        iconB64 = iconB64
                    )
                )
            }
            result
        }
    }

    suspend fun fetchScreenshotBytes(
        hostIp: String,
        windowId: Long = 0L,
        quality: Int = 75,
        token: String,
        context: Context? = null,
        customPinnedKey: ByteArray? = null
    ): ByteArray? = withContext(Dispatchers.IO) {
        val client = getPinnedClient(context, customPinnedKey, hostIp)
        val url = HttpUrl.Builder()
            .scheme("https")
            .host(hostIp)
            .port(TetherNetworkConstants.FILE_TRANSFER_PORT)
            .addPathSegment("api")
            .addPathSegment("desktop")
            .addPathSegment("screenshot")
            .addQueryParameter("windowId", windowId.toString())
            .addQueryParameter("quality", quality.toString())
            .build()

        val requestBuilder = Request.Builder().url(url)
        addAuthAndProofHeaders(requestBuilder, token, context, customPinnedKey)

        client.newCall(requestBuilder.build()).executeWithDiagnostics { response ->
            if (!response.isSuccessful) null else response.body?.bytes()
        }
    }
}
