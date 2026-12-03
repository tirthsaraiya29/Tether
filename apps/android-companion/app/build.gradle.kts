import java.io.FileInputStream
import java.security.KeyStore
import java.security.MessageDigest
import java.util.Locale

plugins {
    alias(libs.plugins.android.application)
    alias(libs.plugins.kotlin.compose)
}

val expectedSigningPublicKeySha256 = run {
    val keystorePath = System.getenv("TETHER_RELEASE_STORE_FILE")
        ?: providers.gradleProperty("TETHER_RELEASE_STORE_FILE").orNull
    if (keystorePath.isNullOrBlank()) {
        "8C:D7:6D:6B:66:43:53:1F:11:37:90:FD:CD:34:73:95:AD:88:DE:A6:6E:B7:0C:4E:C8:33:F0:02:2E:3D:33:1B"
    } else {
        val keystoreFile = file(keystorePath)
        val storePassword = System.getenv("TETHER_RELEASE_STORE_PASSWORD")
            ?: providers.gradleProperty("TETHER_RELEASE_STORE_PASSWORD").orNull
            ?: throw GradleException("TETHER_RELEASE_STORE_PASSWORD is required to derive the Android signing identity.")
        val keyAlias = System.getenv("TETHER_RELEASE_KEY_ALIAS")
            ?: providers.gradleProperty("TETHER_RELEASE_KEY_ALIAS").orNull
            ?: throw GradleException("TETHER_RELEASE_KEY_ALIAS is required to derive the Android signing identity.")
        if (!keystoreFile.isFile) throw GradleException("Configured Android release keystore does not exist: $keystorePath")

        val password = storePassword.toCharArray()
        val keyStore = sequenceOf("JKS", "PKCS12").mapNotNull { type ->
            runCatching {
                KeyStore.getInstance(type).apply {
                    FileInputStream(keystoreFile).use { load(it, password) }
                }.takeIf { it.containsAlias(keyAlias) }
            }.getOrNull()
        }.firstOrNull() ?: throw GradleException("Unable to read the configured Android release keystore or find its configured alias.")
        val certificate = keyStore.getCertificate(keyAlias)
            ?: throw GradleException("The configured Android release key alias has no signing certificate.")
        MessageDigest.getInstance("SHA-256").digest(certificate.publicKey.encoded)
            .joinToString(":") { byte -> "%02X".format(Locale.ROOT, byte.toInt() and 0xFF) }
    }
}

android {
    namespace = "com.tether.phone"
    compileSdk = 37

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
        minSdk = 27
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
        buildConfigField("String", "EXPECTED_SIGNING_PUBLIC_KEY_SHA256", "\"$expectedSigningPublicKeySha256\"")
    }

    signingConfigs {
        create("release") {
            val keystorePath = System.getenv("TETHER_RELEASE_STORE_FILE")
                ?: project.findProperty("TETHER_RELEASE_STORE_FILE") as? String
            if (!keystorePath.isNullOrBlank() && file(keystorePath).exists()) {
                storeFile = file(keystorePath)
                storePassword = System.getenv("TETHER_RELEASE_STORE_PASSWORD")
                    ?: project.findProperty("TETHER_RELEASE_STORE_PASSWORD") as? String
                keyAlias = System.getenv("TETHER_RELEASE_KEY_ALIAS")
                    ?: project.findProperty("TETHER_RELEASE_KEY_ALIAS") as? String
                keyPassword = System.getenv("TETHER_RELEASE_KEY_PASSWORD")
                    ?: project.findProperty("TETHER_RELEASE_KEY_PASSWORD") as? String
            }
        }
    }

    buildTypes {
        release {
            isMinifyEnabled = false
            val relConfig = signingConfigs.getByName("release")
            signingConfig = if (relConfig.storeFile != null && relConfig.storeFile!!.exists()) relConfig else null
            proguardFiles(
                getDefaultProguardFile("proguard-android-optimize.txt"),
                "proguard-rules.pro",
            )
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
    implementation("com.google.zxing:core:3.5.3")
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
    implementation(libs.androidx.biometric)
    implementation(libs.androidx.appcompat)
    implementation(libs.google.material)
    implementation(libs.bouncycastle.bcprov)
    implementation("com.squareup.okhttp3:okhttp:4.12.0")
    testImplementation(libs.junit)
    testImplementation("org.json:json:20260814")
    androidTestImplementation(platform(libs.androidx.compose.bom))
    androidTestImplementation(libs.androidx.compose.ui.test.junit4)
    androidTestImplementation(libs.androidx.espresso.core)
    androidTestImplementation(libs.androidx.junit)
    debugImplementation(libs.androidx.compose.ui.test.manifest)
    debugImplementation(libs.androidx.compose.ui.tooling)
}