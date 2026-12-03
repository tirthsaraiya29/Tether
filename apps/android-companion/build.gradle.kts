plugins {
    alias(libs.plugins.android.application) apply false
    alias(libs.plugins.kotlin.compose) apply false
}
val TETHER_RELEASE_STORE_FILE by extra("/home/tirth/Downloads/universal")
val TETHER_RELEASE_STORE_PASSWORD by extra("Vidhya@140829")
val TETHER_RELEASE_KEY_ALIAS by extra("Tether")
val TETHER_RELEASE_KEY_PASSWORD by extra("Vidhya@140829")
