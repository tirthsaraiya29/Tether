package com.tether.phone

import android.content.Context
import android.os.Build
import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyInfo
import android.security.keystore.KeyProperties
import android.security.keystore.UserNotAuthenticatedException
import android.util.Base64
import android.util.Log
import java.io.File
import androidx.biometric.BiometricPrompt
import java.security.KeyStore
import java.security.KeyFactory
import java.security.MessageDigest
import java.security.PrivateKey
import java.security.KeyPairGenerator
import java.security.Signature
import java.security.cert.X509Certificate
import android.security.keystore.KeyPermanentlyInvalidatedException
import java.util.Locale
import javax.crypto.Cipher
import javax.crypto.KeyGenerator
import javax.crypto.SecretKeyFactory
import javax.crypto.SecretKey
import javax.crypto.spec.GCMParameterSpec
import org.bouncycastle.crypto.params.MLDSAParameters
import org.bouncycastle.crypto.params.MLDSAPrivateKeyParameters
import org.bouncycastle.crypto.params.MLDSAPublicKeyParameters
import org.bouncycastle.crypto.params.ParametersWithRandom
import org.bouncycastle.crypto.signers.MLDSASigner
import java.security.SecureRandom
import javax.security.auth.x500.X500Principal

sealed class PinnedKeyResult {
    object Unprovisioned : PinnedKeyResult()
    data class Present(val keyBytes: ByteArray) : PinnedKeyResult() {
        override fun equals(other: Any?): Boolean {
            if (this === other) return true
            if (other !is Present) return false
            return keyBytes.contentEquals(other.keyBytes)
        }
        override fun hashCode(): Int = keyBytes.contentHashCode()
    }
    data class Corrupted(val exception: Throwable? = null) : PinnedKeyResult()
}

class ProductionSecurityEngine {

    companion object {
        private const val TAG = "ProductionSecurityEngine"
        private const val EC_IDENTITY_ALIAS = "TetherIdentityKey_v3"
        private const val LEGACY_EC_IDENTITY_ALIAS = "TetherIdentityKey_v2"
        private const val UNLOCK_KEY_ALIAS = "TetherUnlockKey_v2"
        private const val STORAGE_KEY_ALIAS = "TetherStorageKey_v3"
        private const val ANDROID_KEYSTORE = "AndroidKeyStore"
        private const val PREFS_NAME = "tether_secure_prefs"
        private const val PINNED_WINDOWS_KEY_PREF = "pinned_windows_public_key_enc"
        private const val PINNED_HOST_PQC_KEY_PREF = "pinned_host_pqc_public_key_enc"
        private const val PQC_IDENTITY_SEED_PREF = "pqc_identity_seed_enc"
        private const val PQC_IDENTITY_PUBLIC_PREF = "pqc_identity_public"
        private const val SECURITY_MIGRATION_VERSION_KEY = "security_migration_version"
        private const val FRESH_PAIRING_REQUIRED_KEY = "fresh_pairing_required"
        private const val CURRENT_SECURITY_MIGRATION_VERSION = 3

        private const val GCM_IV_LENGTH_BYTES = 12
        private const val GCM_TAG_LENGTH_BITS = 128

        private val keyCacheLock = Any()

        @Volatile
        private var cachedPublicKeyBytes: ByteArray? = null
        @Volatile
        private var cachedPinnedKeyBytes: ByteArray? = null
        @Volatile
        private var cachedPinnedKeyResult: PinnedKeyResult? = null
        @Volatile
        private var pinnedKeyLoaded = false
    }

    private val keyStore: KeyStore by lazy {
        KeyStore.getInstance(ANDROID_KEYSTORE).apply { load(null) }
    }

    /**
     * Key aliases are not proof of hardware protection. Verify every private/secret key before
     * use so restored, tampered, or stale software-backed aliases cannot bypass StrongBox policy.
     * Android 12+ exposes the StrongBox security level explicitly. Older supported releases can
     * only prove hardware backing through KeyInfo.isInsideSecureHardware; key generation itself
     * still requests StrongBox with no fallback.
     */
    private fun verifyStrongBoxKey(key: java.security.Key, alias: String) {
        val info: KeyInfo = when (key) {
            is SecretKey -> SecretKeyFactory.getInstance(key.algorithm, ANDROID_KEYSTORE)
                .getKeySpec(key, KeyInfo::class.java) as KeyInfo
            is PrivateKey -> KeyFactory.getInstance(key.algorithm, ANDROID_KEYSTORE)
                .getKeySpec(key, KeyInfo::class.java) as KeyInfo
            else -> throw SecurityException("Unsupported AndroidKeyStore key type for $alias.")
        }
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) {
            val securityLevel = info.getSecurityLevel()
            if (securityLevel != KeyProperties.SECURITY_LEVEL_STRONGBOX) {
                throw SecurityException("$alias is not protected by StrongBox (security level $securityLevel).")
            }
        } else if (!info.isInsideSecureHardware()) {
            throw SecurityException("$alias is not hardware-backed; Tether refuses software key fallback.")
        }
    }

    /** StrongBox is mandatory. There is no TEE/software fallback for Tether-managed keys. */
    private fun <T> generateWithStrongBox(generate: (useStrongBox: Boolean) -> T): T {
        check(Build.VERSION.SDK_INT >= Build.VERSION_CODES.P) {
            "Tether requires Android 9 or later with StrongBox Keymaster support."
        }
        return generate(true)
    }

    /**
     * One-time v2.0.0 PQ identity migration. Retires the previous host pin and old identity
     * aliases, rotates the local PQ identity seed, and clears cached state tied to prior trust.
     * StrongBox storage and the active biometric unlock key remain mandatory.
     */
    fun applyFreshPairingMigration(context: Context): Boolean = synchronized(keyCacheLock) {
        val prefs = context.getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)
        if (prefs.getInt(SECURITY_MIGRATION_VERSION_KEY, 0) >= CURRENT_SECURITY_MIGRATION_VERSION) {
            return@synchronized false
        }

        keyStore.load(null)
        val hadLegacyIdentity = keyStore.containsAlias(LEGACY_EC_IDENTITY_ALIAS)
        val hadPreviousTrust = prefs.contains(PINNED_WINDOWS_KEY_PREF) || prefs.contains(PINNED_HOST_PQC_KEY_PREF) || hadLegacyIdentity
        if (hadLegacyIdentity) keyStore.deleteEntry(LEGACY_EC_IDENTITY_ALIAS)
        if (keyStore.containsAlias("TetherIdentityKey_v1")) keyStore.deleteEntry("TetherIdentityKey_v1")
        if (keyStore.containsAlias("TetherUnlockKey_v1")) keyStore.deleteEntry("TetherUnlockKey_v1")
        if (keyStore.containsAlias("TetherStorageKey_v2")) keyStore.deleteEntry("TetherStorageKey_v2")

        cachedPublicKeyBytes?.fill(0)
        cachedPinnedKeyBytes?.fill(0)
        (cachedPinnedKeyResult as? PinnedKeyResult.Present)?.keyBytes?.fill(0)
        cachedPublicKeyBytes = null
        cachedPinnedKeyBytes = null
        cachedPinnedKeyResult = PinnedKeyResult.Unprovisioned
        pinnedKeyLoaded = false

        FileTransferClient.clearCache()
        if (!LaptopStateCache.clearAll(context)) {
            throw IllegalStateException("Could not clear cached data belonging to the previous paired PC.")
        }
        for (name in listOf("laptop_wallpaper.jpg", "laptop_wallpaper.png", "laptop_wallpaper.jpg.tmp")) {
            val cachedFile = File(context.filesDir, name)
            if (cachedFile.exists() && !cachedFile.delete()) {
                throw IllegalStateException("Could not remove cached data belonging to the previous paired PC.")
            }
        }

        val committed = prefs.edit()
            .remove(PINNED_WINDOWS_KEY_PREF)
            .remove(PINNED_HOST_PQC_KEY_PREF)
            .remove(PQC_IDENTITY_SEED_PREF)
            .remove(PQC_IDENTITY_PUBLIC_PREF)
            .remove("saved_host_ip")
            .remove("laptop_power_state")
            .remove("last_power_command")
            .remove("last_power_command_at_ms")
            .remove("last_power_event_type")
            .remove("last_power_event_timestamp_ms")
            .remove("last_answered_power_event_type")
            .remove("last_answered_power_event_timestamp_ms")
            .remove("is_unlock_prompt_dismissed")
            .putInt(SECURITY_MIGRATION_VERSION_KEY, CURRENT_SECURITY_MIGRATION_VERSION)
            .putBoolean(FRESH_PAIRING_REQUIRED_KEY, hadPreviousTrust)
            .commit()
        if (!committed) {
            throw IllegalStateException("Could not persist the fresh-pairing security migration.")
        }

        Log.i(TAG, "Tether security storage migration completed; fresh pairing is required when prior trust existed.")
        hadPreviousTrust
    }

    private fun ensureIdentityKeyPairExists(): Unit = synchronized(keyCacheLock) {
        // Legacy v1 keys were generated with per-operation auth and cannot sign in
        // background flows; drop them so a usable v2 key is generated instead.
        try {
            if (keyStore.containsAlias(LEGACY_EC_IDENTITY_ALIAS)) {
                keyStore.deleteEntry(LEGACY_EC_IDENTITY_ALIAS)
                cachedPublicKeyBytes = null
            }
            if (keyStore.containsAlias("TetherIdentityKey_v1")) {
                keyStore.deleteEntry("TetherIdentityKey_v1")
                cachedPublicKeyBytes = null
            }
        } catch (_: Exception) {}

        if (keyStore.containsAlias(EC_IDENTITY_ALIAS)) {
            try {
                val privateKey = keyStore.getKey(EC_IDENTITY_ALIAS, null) as? PrivateKey
                if (privateKey != null) {
                    try {
                        // Conscrypt delegates TLS 1.3 ECDSA CertificateVerify signing to
                        // NONEwithECDSA: the TLS stack hashes the transcript first and the
                        // Keystore key must be authorized to sign the precomputed digest.
                        // A SHA256withECDSA-only self-test misses this TLS-specific requirement.
                        val certificate = keyStore.getCertificate(EC_IDENTITY_ALIAS) as? X509Certificate
                            ?: throw IllegalStateException("Identity certificate is unavailable")
                        val digest = ByteArray(32) { (it + 1).toByte() }
                        val tlsSigner = Signature.getInstance("NONEwithECDSA")
                        tlsSigner.initSign(privateKey)
                        tlsSigner.update(digest)
                        val tlsSignature = tlsSigner.sign()

                        val tlsVerifier = Signature.getInstance("NONEwithECDSA")
                        tlsVerifier.initVerify(certificate.publicKey)
                        tlsVerifier.update(digest)
                        if (!tlsVerifier.verify(tlsSignature)) {
                            throw IllegalStateException("TLS-compatible identity-key self-test did not verify")
                        }
                    } catch (_: UserNotAuthenticatedException) {
                        // Key is intact; only the auth gate blocked the self-test.
                    }
                } else {
                    keyStore.deleteEntry(EC_IDENTITY_ALIAS)
                    cachedPublicKeyBytes = null
                }
            } catch (e: UserNotAuthenticatedException) {
                // Same as above — do not destroy the key over an auth gate.
            } catch (e: Exception) {
                // Android Keystore authorizations are immutable. If an older identity key
                // cannot perform raw ECDSA digest signing, it cannot authenticate TLS 1.3.
                // Rotate only this unusable identity key; do not weaken TLS or export key
                // material. The resulting identity fingerprint changes and peers must re-pair.
                Log.w(TAG, "Existing identity key is not compatible with TLS 1.3 raw ECDSA signing; rotating the unusable key. Existing paired peers will need to re-pair.", e)
                try {
                    keyStore.deleteEntry(EC_IDENTITY_ALIAS)
                    cachedPublicKeyBytes = null
                } catch (deleteError: Exception) {
                    throw IllegalStateException("Unable to replace TLS-incompatible Android identity key", deleteError)
                }
            }
        }

        if (!keyStore.containsAlias(EC_IDENTITY_ALIAS)) {
            Log.i(TAG, "Generating new StrongBox-backed EC transport identity key pair...")
            val kpg = KeyPairGenerator.getInstance(
                KeyProperties.KEY_ALGORITHM_EC,
                ANDROID_KEYSTORE,
            )

            fun createSpec(useStrongBox: Boolean): KeyGenParameterSpec {
                val builder = KeyGenParameterSpec.Builder(
                    EC_IDENTITY_ALIAS,
                    KeyProperties.PURPOSE_SIGN or KeyProperties.PURPOSE_VERIFY,
                )
                    .setCertificateSubject(X500Principal("CN=TetherAndroidDevice, O=Tether, OU=Mobile"))
                    .setDigests(KeyProperties.DIGEST_NONE, KeyProperties.DIGEST_SHA256)
                    .setKeySize(256)

                // This is a device identity key used for transport and pairing proofs, not a
                // local-auth gate. Time-boxed biometric validity is insecure (the key remains
                // usable after the window) and per-use auth would break background reconnect.
                // The key is hardware-bound in AndroidKeyStore; biometric authorization for
                // sensitive actions (such as unlock) remains enforced in-app.
                if (useStrongBox && Build.VERSION.SDK_INT >= Build.VERSION_CODES.P) {
                    builder.setIsStrongBoxBacked(true)
                }
                return builder.build()
            }

            generateWithStrongBox { useStrongBox ->
                kpg.initialize(createSpec(useStrongBox = useStrongBox))
                kpg.generateKeyPair()
            }
            Log.i(TAG, "EC transport identity key pair created in StrongBox-backed AndroidKeyStore.")
            cachedPublicKeyBytes = null
        }
    }

    private fun ensureStorageKeyExists(): Unit = synchronized(keyCacheLock) {
        if (!keyStore.containsAlias(STORAGE_KEY_ALIAS)) {
            Log.i(TAG, "Generating StrongBox-backed AES-256 storage key...")
            val keyGenerator = KeyGenerator.getInstance(
                KeyProperties.KEY_ALGORITHM_AES,
                ANDROID_KEYSTORE,
            )

            fun createStorageSpec(useStrongBox: Boolean): KeyGenParameterSpec {
                val builder = KeyGenParameterSpec.Builder(
                    STORAGE_KEY_ALIAS,
                    KeyProperties.PURPOSE_ENCRYPT or KeyProperties.PURPOSE_DECRYPT,
                )
                    .setBlockModes(KeyProperties.BLOCK_MODE_GCM)
                    .setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE)
                    .setRandomizedEncryptionRequired(true)
                    .setKeySize(256)

                if (useStrongBox && Build.VERSION.SDK_INT >= Build.VERSION_CODES.P) {
                    builder.setIsStrongBoxBacked(true)
                }
                return builder.build()
            }

            generateWithStrongBox { useStrongBox ->
                keyGenerator.init(createStorageSpec(useStrongBox = useStrongBox))
                keyGenerator.generateKey()
            }
            Log.i(TAG, "AES-256 storage key created in StrongBox-backed AndroidKeyStore.")
        }
    }

    private fun newGcmCipher(): Cipher = Cipher.getInstance("AES/GCM/NoPadding")

    private fun loadStorageKey(): SecretKey {
        ensureStorageKeyExists()
        val key = keyStore.getKey(STORAGE_KEY_ALIAS, null) as? SecretKey
            ?: throw SecurityException("StrongBox storage key is unavailable.")
        verifyStrongBoxKey(key, STORAGE_KEY_ALIAS)
        return key
    }

    fun getIdentityPrivateKey(): PrivateKey {
        ensureIdentityKeyPairExists()
        val key = keyStore.getKey(EC_IDENTITY_ALIAS, null) as? PrivateKey
            ?: throw SecurityException("StrongBox transport identity private key is unavailable.")
        verifyStrongBoxKey(key, EC_IDENTITY_ALIAS)
        return key
    }

    /**
     * Dedicated unlock key: every private-key operation requires a fresh strong-biometric
     * authentication and the key is destroyed when biometric enrollment changes. It is never
     * returned to callers as a PrivateKey and cannot be reached through the identity-key path.
     */
    private fun ensureUnlockKeyPairExists(): Unit = synchronized(keyCacheLock) {
        if (keyStore.containsAlias(UNLOCK_KEY_ALIAS)) {
            // If the key was invalidated (biometric enrollment changed), remove it so the next
            // enrollment is explicit rather than silently using an unusable key.
            try {
                keyStore.getKey(UNLOCK_KEY_ALIAS, null)
            } catch (_: KeyPermanentlyInvalidatedException) {
                deleteUnlockKey()
            } catch (_: Exception) {
                // Keep the key; signing will surface a concrete error and delete it then.
            }
        }

        if (keyStore.containsAlias(UNLOCK_KEY_ALIAS)) return

        Log.i(TAG, "Generating biometric-gated unlock key pair in AndroidKeyStore...")
        val kpg = KeyPairGenerator.getInstance(KeyProperties.KEY_ALGORITHM_EC, ANDROID_KEYSTORE)

        fun createSpec(useStrongBox: Boolean): KeyGenParameterSpec {
            val builder = KeyGenParameterSpec.Builder(
                UNLOCK_KEY_ALIAS,
                KeyProperties.PURPOSE_SIGN or KeyProperties.PURPOSE_VERIFY,
            )
                .setCertificateSubject(X500Principal("CN=TetherAndroidUnlock, O=Tether, OU=Mobile"))
                .setDigests(KeyProperties.DIGEST_SHA256)
                .setKeySize(256)
                .setUserAuthenticationRequired(true)
                .setInvalidatedByBiometricEnrollment(true)

            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
                // timeout == 0 and BIOMETRIC_STRONG means per-operation authentication.
                builder.setUserAuthenticationParameters(
                    0,
                    KeyProperties.AUTH_BIOMETRIC_STRONG,
                )
            }

            if (useStrongBox && Build.VERSION.SDK_INT >= Build.VERSION_CODES.P) {
                builder.setIsStrongBoxBacked(true)
            }
            return builder.build()
        }

        generateWithStrongBox { useStrongBox ->
            kpg.initialize(createSpec(useStrongBox = useStrongBox))
            kpg.generateKeyPair()
        }
    }

    fun getUnlockPublicKeyBytes(): ByteArray {
        ensureUnlockKeyPairExists()
        val privateKey = keyStore.getKey(UNLOCK_KEY_ALIAS, null) as? PrivateKey
            ?: throw SecurityException("StrongBox biometric unlock private key is unavailable.")
        verifyStrongBoxKey(privateKey, UNLOCK_KEY_ALIAS)
        val cert = keyStore.getCertificate(UNLOCK_KEY_ALIAS) as? X509Certificate
            ?: throw IllegalStateException("Unlock key certificate is unavailable")
        return cert.publicKey.encoded
    }

    fun hasUnlockKey(): Boolean = try {
        keyStore.containsAlias(UNLOCK_KEY_ALIAS)
    } catch (_: Exception) {
        false
    }

    /**
     * Builds the actual signing operation that will be authorized by BiometricPrompt. The
     * transcript is bound before the prompt; the only signature ever sent to the server is the
     * one produced by the authenticated CryptoObject.
     */
    fun createUnlockSignatureCryptoObject(transcript: ByteArray): BiometricPrompt.CryptoObject? {
        return try {
            ensureUnlockKeyPairExists()
            val privateKey = keyStore.getKey(UNLOCK_KEY_ALIAS, null) as? PrivateKey
                ?: return null
            verifyStrongBoxKey(privateKey, UNLOCK_KEY_ALIAS)

            val signature = Signature.getInstance("SHA256withECDSA")
            signature.initSign(privateKey)
            signature.update(transcript)
            BiometricPrompt.CryptoObject(signature)
        } catch (e: KeyPermanentlyInvalidatedException) {
            Log.e(TAG, "Unlock key was invalidated by a biometric enrollment change: ${e.message}")
            deleteUnlockKey()
            null
        } catch (e: Exception) {
            Log.e(TAG, "Failed to prepare biometric unlock signature: ${e.message}")
            null
        }
    }

    /** Completes the biometric-authorized operation. No other code path signs with this key. */
    fun completeUnlockSignature(signature: Signature): ByteArray? {
        return try {
            signature.sign()
        } catch (e: KeyPermanentlyInvalidatedException) {
            Log.e(TAG, "Unlock key invalidated while signing: ${e.message}")
            deleteUnlockKey()
            null
        } catch (e: Exception) {
            Log.e(TAG, "Biometric unlock signing failed: ${e.message}")
            null
        }
    }

    fun deleteUnlockKey() = synchronized(keyCacheLock) {
        try {
            if (keyStore.containsAlias(UNLOCK_KEY_ALIAS)) {
                keyStore.deleteEntry(UNLOCK_KEY_ALIAS)
                Log.i(TAG, "Deleted unlock key alias.")
            }
        } catch (e: Exception) {
            Log.e(TAG, "Failed to delete unlock key: ${e.message}")
        }
    }

    fun createCryptoObjectForAuthentication(): BiometricPrompt.CryptoObject? {
        return try {
            val secretKey = loadStorageKey()
            val cipher = newGcmCipher()
            cipher.init(Cipher.ENCRYPT_MODE, secretKey)
            BiometricPrompt.CryptoObject(cipher)
        } catch (e: Exception) {
            Log.e(TAG, "Failed to create CryptoObject for biometric auth: ${e.message}")
            null
        }
    }

    fun createSignatureCryptoObject(): BiometricPrompt.CryptoObject? {
        return try {
            ensureIdentityKeyPairExists()
            val privateKey = getIdentityPrivateKey()
            val signature = Signature.getInstance("SHA256withECDSA")
            signature.initSign(privateKey)
            BiometricPrompt.CryptoObject(signature)
        } catch (e: Exception) {
            Log.e(TAG, "Failed to create Signature CryptoObject: ${e.message}")
            null
        }
    }

    fun signWithIdentityKey(data: ByteArray): ByteArray {
        val privateKey = getIdentityPrivateKey()
        val signature = Signature.getInstance("SHA256withECDSA")
        signature.initSign(privateKey)
        signature.update(data)
        return signature.sign()
    }

    /**
     * The ML-DSA private seed is never stored in plaintext. It is encrypted by the
     * StrongBox-backed AES storage key and only decrypted for the duration of a signature.
     * A missing or mismatched half of the key record is corruption, not permission to rotate
     * identity silently (which could otherwise hide trust-store tampering).
     */
    private fun loadOrCreatePqcIdentity(context: Context): Pair<ByteArray, ByteArray> = synchronized(keyCacheLock) {
        val prefs = context.getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)
        val encodedSeed = prefs.getString(PQC_IDENTITY_SEED_PREF, null)
        val encodedPublic = prefs.getString(PQC_IDENTITY_PUBLIC_PREF, null)
        if (encodedSeed.isNullOrBlank() && encodedPublic.isNullOrBlank()) {
            val seed = ByteArray(32).also { SecureRandom().nextBytes(it) }
            try {
                val publicKey = MlDsa87Identity.publicKey(seed)
                val encryptedSeed = encryptBytes(seed)
                val publicB64 = Base64.encodeToString(publicKey, Base64.NO_WRAP)
                if (!prefs.edit()
                        .putString(PQC_IDENTITY_SEED_PREF, encryptedSeed)
                        .putString(PQC_IDENTITY_PUBLIC_PREF, publicB64)
                        .commit()) {
                    publicKey.fill(0)
                    throw IllegalStateException("Could not persist the StrongBox-protected ML-DSA-87 identity.")
                }
                val readBackSeed = decryptString(prefs.getString(PQC_IDENTITY_SEED_PREF, null))
                    ?: throw SecurityException("ML-DSA-87 identity seed failed secure-storage read-back.")
                try {
                    val readBackPublic = MlDsa87Identity.publicKey(readBackSeed)
                    try {
                        if (!MessageDigest.isEqual(readBackPublic, publicKey))
                            throw SecurityException("ML-DSA-87 identity read-back did not match its public key.")
                    } finally { readBackPublic.fill(0) }
                } finally { readBackSeed.fill(0) }
                return@synchronized Pair(seed, publicKey)
            } catch (e: Exception) {
                seed.fill(0)
                throw e
            }
        }

        if (encodedSeed.isNullOrBlank() || encodedPublic.isNullOrBlank())
            throw SecurityException("Stored ML-DSA-87 identity is incomplete; explicit recovery and re-pairing are required.")

        val seed = decryptString(encodedSeed)
            ?: throw SecurityException("StrongBox could not unwrap the stored ML-DSA-87 identity seed.")
        if (seed.size != 32) {
            seed.fill(0)
            throw SecurityException("Stored ML-DSA-87 identity seed has an invalid length.")
        }
        val storedPublic = try { Base64.decode(encodedPublic, Base64.NO_WRAP) }
            catch (e: IllegalArgumentException) {
                seed.fill(0)
                throw SecurityException("Stored ML-DSA-87 public key is malformed.", e)
            }
        val derivedPublic = try { MlDsa87Identity.publicKey(seed) }
            catch (e: Exception) {
                seed.fill(0)
                storedPublic.fill(0)
                throw e
            }
        if (!MessageDigest.isEqual(derivedPublic, storedPublic)) {
            seed.fill(0)
            derivedPublic.fill(0)
            storedPublic.fill(0)
            throw SecurityException("Stored ML-DSA-87 public key does not match the hardware-protected private seed.")
        }
        derivedPublic.fill(0)
        Pair(seed, storedPublic)
    }

    fun getPqcIdentityPublicKeyBytes(context: Context): ByteArray {
        val (seed, publicKey) = loadOrCreatePqcIdentity(context)
        seed.fill(0)
        return publicKey
    }

    fun signWithPqcIdentityKey(context: Context, data: ByteArray): ByteArray {
        val (seed, publicKey) = loadOrCreatePqcIdentity(context)
        publicKey.fill(0)
        try { return MlDsa87Identity.sign(seed, data) }
        finally { seed.fill(0) }
    }

    fun getPinnedPqcKey(context: Context): ByteArray? = synchronized(keyCacheLock) {
        val prefs = context.getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)
        val encoded = prefs.getString(PINNED_HOST_PQC_KEY_PREF, null) ?: return@synchronized null
        val key = decryptString(encoded)
            ?: throw SecurityException("Pinned host ML-DSA-87 key cannot be decrypted.")
        if (key.size != MlDsa87Identity.PUBLIC_KEY_SIZE) {
            key.fill(0)
            throw SecurityException("Pinned host ML-DSA-87 key has an invalid length.")
        }
        key
    }

    fun storePinnedPqcKeySecurely(context: Context, publicKey: ByteArray): Boolean = synchronized(keyCacheLock) {
        if (publicKey.size != MlDsa87Identity.PUBLIC_KEY_SIZE) return@synchronized false
        try {
            val encoded = encryptBytes(publicKey)
            val prefs = context.getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)
            if (!prefs.edit().putString(PINNED_HOST_PQC_KEY_PREF, encoded).commit())
                return@synchronized false
            val readBack = getPinnedPqcKey(context) ?: return@synchronized false
            try {
                if (!MessageDigest.isEqual(readBack, publicKey)) return@synchronized false
            } finally { readBack.fill(0) }
            true
        } catch (e: Exception) {
            Log.e(TAG, "Failed to persist pinned host ML-DSA-87 key.", e)
            false
        }
    }

    fun getIdentityCertificate(): X509Certificate {
        ensureIdentityKeyPairExists()
        val cert = keyStore.getCertificate(EC_IDENTITY_ALIAS)
        return (cert as? X509Certificate)
            ?: throw IllegalStateException("Failed to load X509Certificate for alias $EC_IDENTITY_ALIAS")
    }

    fun getIdentityPublicKeyBytes(): ByteArray {
        cachedPublicKeyBytes?.let { return it }
        val bytes = getIdentityCertificate().publicKey.encoded
        cachedPublicKeyBytes = bytes
        return bytes
    }

    private fun encryptBytes(data: ByteArray): String {
        val secretKey = loadStorageKey()
        val cipher = newGcmCipher()
        cipher.init(Cipher.ENCRYPT_MODE, secretKey)
        val iv = cipher.iv ?: throw IllegalStateException("Cipher failed to generate IV")
        val encryptedBytes = cipher.doFinal(data)

        val combined = ByteArray(iv.size + encryptedBytes.size)
        System.arraycopy(iv, 0, combined, 0, iv.size)
        System.arraycopy(encryptedBytes, 0, combined, iv.size, encryptedBytes.size)

        return Base64.encodeToString(combined, Base64.NO_WRAP)
    }

    private fun decryptString(encodedStr: String?): ByteArray? {
        if (encodedStr.isNullOrBlank()) return null
        return try {
            val combined = Base64.decode(encodedStr, Base64.NO_WRAP)
            if (combined.size <= GCM_IV_LENGTH_BYTES) return null
            val iv = combined.copyOfRange(0, GCM_IV_LENGTH_BYTES)
            val ciphertext = combined.copyOfRange(GCM_IV_LENGTH_BYTES, combined.size)

            val secretKey = loadStorageKey()
            val cipher = newGcmCipher()
            val spec = GCMParameterSpec(GCM_TAG_LENGTH_BITS, iv)
            cipher.init(Cipher.DECRYPT_MODE, secretKey, spec)
            cipher.doFinal(ciphertext)
        } catch (e: Exception) {
            Log.e(TAG, "Failed to decrypt string: ${e.message}")
            null
        }
    }

    fun getPinnedKeyResult(context: Context): PinnedKeyResult = synchronized(keyCacheLock) {
        cachedPinnedKeyResult?.let { cached ->
            return@synchronized when (cached) {
                is PinnedKeyResult.Present -> PinnedKeyResult.Present(cached.keyBytes.copyOf())
                else -> cached
            }
        }

        val prefs = context.getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)
        if (!prefs.contains(PINNED_WINDOWS_KEY_PREF)) {
            val result = PinnedKeyResult.Unprovisioned
            cachedPinnedKeyResult = result
            return@synchronized result
        }

        val encodedStr = prefs.getString(PINNED_WINDOWS_KEY_PREF, null)
        if (encodedStr.isNullOrBlank()) {
            val result = PinnedKeyResult.Unprovisioned
            cachedPinnedKeyResult = result
            return@synchronized result
        }

        return@synchronized try {
            val decrypted = decryptString(encodedStr)
            if (decrypted != null && decrypted.isNotEmpty()) {
                val result = PinnedKeyResult.Present(decrypted)
                cachedPinnedKeyResult = result
                result
            } else {
                Log.e(TAG, "Decrypted pinned key is null or empty, treating stored pin as corrupted.")
                val result = PinnedKeyResult.Corrupted(IllegalStateException("Decryption returned empty pin data"))
                cachedPinnedKeyResult = result
                result
            }
        } catch (e: Exception) {
            Log.e(TAG, "Failed to decrypt pinned key from storage: ${e.message}", e)
            val result = PinnedKeyResult.Corrupted(e)
            cachedPinnedKeyResult = result
            result
        }
    }

    fun storePinnedKeySecurely(context: Context, publicKeyBytes: ByteArray): Boolean = synchronized(keyCacheLock) {
        try {
            cachedPinnedKeyResult = null
            val encodedStr = encryptBytes(publicKeyBytes)
            val prefs = context.getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)
            val committed = prefs.edit().putString(PINNED_WINDOWS_KEY_PREF, encodedStr).commit()
            if (!committed) {
                Log.e(TAG, "Failed committing pinned Windows key to storage")
                return@synchronized false
            }

            val readBackResult = getPinnedKeyResult(context)
            if (readBackResult !is PinnedKeyResult.Present || !MessageDigest.isEqual(readBackResult.keyBytes, publicKeyBytes)) {
                Log.e(TAG, "Read-back verification of pinned Windows key failed")
                return@synchronized false
            }

            Log.i(TAG, "Pinned Windows public identity key encrypted, saved, and verified in secure storage.")
            cachedPinnedKeyResult = PinnedKeyResult.Present(publicKeyBytes.copyOf())
            cachedPinnedKeyBytes = publicKeyBytes.copyOf()
            pinnedKeyLoaded = true
            true
        } catch (e: Exception) {
            Log.e(TAG, "Failed to store pinned key securely: ${e.message}", e)
            false
        }
    }

    fun getPinnedKeyDecrypted(context: Context): ByteArray? = synchronized(keyCacheLock) {
        when (val result = getPinnedKeyResult(context)) {
            is PinnedKeyResult.Present -> result.keyBytes.copyOf()
            is PinnedKeyResult.Unprovisioned -> null
            is PinnedKeyResult.Corrupted -> throw SecurityException(
                "Stored pinned key is corrupted or cannot be decrypted",
                result.exception
            )
        }
    }

    fun clearPinnedKey(context: Context) = synchronized(keyCacheLock) {
        try {
            val prefs = context.getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)
            prefs.edit().remove(PINNED_WINDOWS_KEY_PREF).remove(PINNED_HOST_PQC_KEY_PREF).apply()
            cachedPinnedKeyBytes = null
            cachedPinnedKeyResult = PinnedKeyResult.Unprovisioned
            pinnedKeyLoaded = false
            FileTransferClient.clearCache()
            Log.i(TAG, "Cleared pinned Windows public keys from storage.")
        } catch (e: Exception) {
            Log.e(TAG, "Failed to clear pinned keys: ${e.message}", e)
        }
    }

    fun computePublicKeyFingerprint(publicKeyBytes: ByteArray?): String {
        if ((publicKeyBytes == null) || publicKeyBytes.isEmpty()) return "NONE"
        return try {
            val digest = MessageDigest.getInstance("SHA-256")
            val hash = digest.digest(publicKeyBytes)
            hash.joinToString(":") { String.format(Locale.US, "%02X", it) }
        } catch (_: Exception) {
            "INVALID"
        }
    }

    fun getPublicKeyBytes(): ByteArray {
        return getIdentityPublicKeyBytes()
    }
}