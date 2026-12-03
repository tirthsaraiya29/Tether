package com.tether.phone

import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test

class UpdateCheckerTest {

    @Test
    fun selectsNormalApkEvenWhenBypassAssetAppearsFirst() {
        val assets = JSONArray()
            .put(asset("Tether-r-v1.2.6-bypass.apk"))
            .put(asset("Tether-r-v1.2.6-normal.apk"))

        assertEquals(
            "https://github.com/tirthsaraiya29/Tether/releases/download/v1.2.6/Tether-r-v1.2.6-normal.apk",
            UpdateChecker.selectFlavorApkDownloadUrl(assets, "1.2.6", bypassBuild = false),
        )
    }

    @Test
    fun selectsBypassApkEvenWhenNormalAssetAppearsFirst() {
        val assets = JSONArray()
            .put(asset("Tether-r-v1.2.6-normal.apk"))
            .put(asset("Tether-r-v1.2.6-bypass.apk"))

        assertEquals(
            "https://github.com/tirthsaraiya29/Tether/releases/download/v1.2.6/Tether-r-v1.2.6-bypass.apk",
            UpdateChecker.selectFlavorApkDownloadUrl(assets, "v1.2.6", bypassBuild = true),
        )
    }

    @Test
    fun doesNotSelectAnApkWhenInstalledFlavorAssetIsMissing() {
        val assets = JSONArray()
            .put(asset("Tether-r-v1.2.6-normal.apk"))

        assertNull(UpdateChecker.selectFlavorApkDownloadUrl(assets, "1.2.6", bypassBuild = true))
    }

    @Test
    fun rejectsNonGithubOrNonHttpsAssetUrls() {
        val assets = JSONArray()
            .put(JSONObject().put("name", "Tether-r-v1.2.6-normal.apk")
                .put("browser_download_url", "http://example.invalid/Tether-r-v1.2.6-normal.apk"))

        assertNull(UpdateChecker.selectFlavorApkDownloadUrl(assets, "1.2.6", bypassBuild = false))
    }

    private fun asset(name: String) = JSONObject()
        .put("name", name)
        .put(
            "browser_download_url",
            "https://github.com/tirthsaraiya29/Tether/releases/download/v1.2.6/$name",
        )
}
