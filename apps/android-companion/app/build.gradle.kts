import java.io.FileInputStream
import java.security.KeyStore
import java.security.MessageDigest
import java.security.PrivateKey
import java.util.Locale
import java.util.Properties

plugins {
    alias(libs.plugins.android.application)
    alias(libs.plugins.kotlin.compose)
}

val localSigningProperties = Properties().apply {
    val candidates = listOf(
        rootProject.file("local.properties"),
        file("local.properties"),
    )
    for (candidate in candidates) {
        if (candidate.isFile) {
            candidate.inputStream().use { load(it) }
            break
        }
    }
}

fun resolveSigningValue(name: String): String? =
    System.getenv(name)?.takeIf { it.isNotBlank() }
        ?: providers.gradleProperty(name).orNull?.takeIf { it.isNotBlank() }
        ?: localSigningProperties.getProperty(name)?.takeIf { it.isNotBlank() }

android {
    namespace = "com.tether.phone"
    compileSdk {
        version = release(37) {
            minorApiLevel = 1
        }
    }

    flavorDimensions += "distribution"
    productFlavors {
        create("normal") {
            dimension = "distribution"
            buildConfigField("boolean", "BYPASS_BUILD", "false")
        }
        create("bypass") {
            dimension = "distribution"
            applicationIdSuffix = ".bypass"
            buildConfigField("boolean", "BYPASS_BUILD", "true")
        }
    }

    defaultConfig {
        applicationId = "com.tether.phone"
        minSdk = 28
        targetSdk = 37
        val tetherVersion = providers.gradleProperty("tetherVersion")
            .orElse("1.2.5")
            .get()
            .removePrefix("v")
        val versionParts = tetherVersion.split(".").mapNotNull { it.toIntOrNull() }
        require(versionParts.size == 3 && versionParts.all { it in 0..999 }) {
            "tetherVersion must be a semantic version with major, minor, and patch components in 0..999"
        }
        versionCode = versionParts[0] * 1_000_000 + versionParts[1] * 1_000 + versionParts[2] + 1
        versionName = tetherVersion

        testInstrumentationRunner = "androidx.test.runner.AndroidJUnitRunner"
        // Debug variants do not enforce release signing identity. The release
        // build type replaces this with the pin derived from its signing keystore.
        buildConfigField("String", "EXPECTED_SIGNING_PUBLIC_KEY_SHA256", "\"\"")
        buildConfigField("String", "EXPECTED_SIGNING_CERT_SHA256", "\"\"")
    }

    signingConfigs {
        create("release")
    }

    buildTypes {
        getByName("debug") {
            applicationIdSuffix = ".dev"
            manifestPlaceholders["appLabel"] = "Tether Dev"
        }
        release {
            isMinifyEnabled = false
            manifestPlaceholders["appLabel"] = "Tether"

            // Only resolve and validate release credentials when a release-producing
            // task is requested. Android Studio sync, debug builds, and CodeQL's
            // debug-only source compilation must not require release credentials.
            val releaseBuildRequested = gradle.startParameter.taskNames.any { requestedTask ->
                val taskName = requestedTask.substringAfterLast(':').lowercase(Locale.ROOT)
                taskName.contains("release") || taskName in setOf("assemble", "build", "bundle")
            }

            if (releaseBuildRequested) {
                // Read the same material that Gradle uses to sign the release APK.
                // Never embed a guessed/default key: a release without explicit signing
                // material must fail during configuration instead of shipping a build
                // that will reject its own installed APK.
                val keystorePath = resolveSigningValue("TETHER_RELEASE_STORE_FILE")
                val storePasswordValue = resolveSigningValue("TETHER_RELEASE_STORE_PASSWORD")
                val keyAliasValue = resolveSigningValue("TETHER_RELEASE_KEY_ALIAS")
                val keyPasswordValue = resolveSigningValue("TETHER_RELEASE_KEY_PASSWORD")

                val missingSettings = buildList {
                    if (keystorePath == null) add("TETHER_RELEASE_STORE_FILE")
                    if (storePasswordValue == null) add("TETHER_RELEASE_STORE_PASSWORD")
                    if (keyAliasValue == null) add("TETHER_RELEASE_KEY_ALIAS")
                    if (keyPasswordValue == null) add("TETHER_RELEASE_KEY_PASSWORD")
                }
                if (missingSettings.isNotEmpty()) {
                    throw GradleException(
                        "Release signing is not configured. Provide these environment variables, " +
                                "Gradle properties, or local.properties entries: ${missingSettings.joinToString(", ")}. " +
                                "No fallback signing identity is permitted."
                    )
                }

                val releaseKeystoreFile = file(keystorePath!!)
                if (!releaseKeystoreFile.isFile) {
                    throw GradleException("Configured Android release keystore does not exist: $keystorePath")
                }

                val storePasswordChars = storePasswordValue!!.toCharArray()
                val keyStore = sequenceOf("JKS", "PKCS12").mapNotNull { type ->
                    runCatching {
                        KeyStore.getInstance(type).apply {
                            FileInputStream(releaseKeystoreFile).use { load(it, storePasswordChars) }
                        }.takeIf { it.containsAlias(keyAliasValue!!) }
                    }.getOrNull()
                }.firstOrNull() ?: throw GradleException(
                    "Unable to open the configured Android release keystore or find alias '$keyAliasValue'."
                )

                val certificate = keyStore.getCertificate(keyAliasValue!!)
                    ?: throw GradleException("The configured release alias has no signing certificate.")
                val privateKey = runCatching {
                    keyStore.getKey(keyAliasValue, keyPasswordValue!!.toCharArray())
                }.getOrNull()
                if (privateKey !is PrivateKey) {
                    throw GradleException("The configured release alias does not expose a private signing key. Check the key password and alias.")
                }

                val signingPublicKeySha256 = MessageDigest.getInstance("SHA-256")
                    .digest(certificate.publicKey.encoded)
                    .joinToString(":") { byte ->
                        "%02X".format(Locale.ROOT, byte.toInt() and 0xFF)
                    }

                // Android Key Attestation's AttestationApplicationId signatureDigests
                // are SHA-256 digests of the APK signing certificate DER, not its SPKI.
                val signingCertificateSha256 = MessageDigest.getInstance("SHA-256")
                    .digest(certificate.encoded)
                    .joinToString("") { byte ->
                        "%02X".format(Locale.ROOT, byte.toInt() and 0xFF)
                    }

                val releaseSigning = signingConfigs.getByName("release")
                releaseSigning.storeFile = releaseKeystoreFile
                releaseSigning.storePassword = storePasswordValue
                releaseSigning.keyAlias = keyAliasValue
                releaseSigning.keyPassword = keyPasswordValue
                signingConfig = releaseSigning

                buildConfigField(
                    "String",
                    "EXPECTED_SIGNING_PUBLIC_KEY_SHA256",
                    "\"$signingPublicKeySha256\"",
                )

                buildConfigField(
                    "String",
                    "EXPECTED_SIGNING_CERT_SHA256",
                    "\"$signingCertificateSha256\"",
                )

                proguardFiles(
                    getDefaultProguardFile("proguard-android-optimize.txt"),
                    "proguard-rules.pro",
                )
            }
        }
    }

    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_11
        targetCompatibility = JavaVersion.VERSION_11
    }
    buildFeatures {
        compose = true
        buildConfig = true
    }
    testOptions {
        unitTests.isReturnDefaultValues = true
    }
}

dependencies {
    implementation(platform(libs.androidx.compose.bom))
    implementation("com.google.zxing:core:3.5.4")
    implementation("com.journeyapps:zxing-android-embedded:4.3.0")
    implementation(libs.androidx.activity.compose)
    implementation(libs.androidx.compose.material3)
    implementation(libs.androidx.compose.material.icons.core)
    implementation(libs.androidx.compose.material.icons.extended)
    implementation(libs.androidx.compose.ui)
    implementation(libs.androidx.compose.ui.graphics)
    implementation(libs.androidx.compose.ui.tooling.preview)
    implementation(libs.androidx.core.ktx)
    implementation(libs.androidx.lifecycle.runtime.ktx)
    implementation(libs.androidx.lifecycle.runtime.compose)
    implementation(libs.androidx.lifecycle.process)
    implementation("androidx.work:work-runtime-ktx:2.12.0")
    implementation("androidx.room:room-runtime:2.8.5")
    implementation("androidx.room:room-ktx:2.8.5")
    implementation(libs.androidx.biometric)
    implementation(libs.androidx.appcompat)
    implementation(libs.google.material)
    implementation(libs.bouncycastle.bcprov)
    implementation("com.squareup.okhttp3:okhttp:5.5.1")
    testImplementation(libs.junit)
    testImplementation("org.json:json:20260814")
    androidTestImplementation(platform(libs.androidx.compose.bom))
    androidTestImplementation(libs.androidx.compose.ui.test.junit4)
    androidTestImplementation(libs.androidx.espresso.core)
    androidTestImplementation(libs.androidx.junit)
    debugImplementation(libs.androidx.compose.ui.test.manifest)
    debugImplementation(libs.androidx.compose.ui.tooling)
}