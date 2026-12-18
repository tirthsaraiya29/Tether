package com.tether.phone

import android.util.Log

enum class TetherCapability(val scopeName: String, val isElevated: Boolean) {
    NOTIFICATIONS("NOTIFICATIONS", false),
    MEDIA("MEDIA", false),
    LOCK("LOCK", false),
    FILES("FILES", true),
    INPUT("INPUT", true),
    TERMINAL("TERMINAL", true),
    APP_LAUNCH("APP_LAUNCH", true),
    APP_MANAGEMENT("APP_MANAGEMENT", true),
    POWER_ELEVATED("POWER_ELEVATED", true),
    LINUX_ADMIN("LINUX_ADMIN", true),
    WINDOWS_ADMIN("WINDOWS_ADMIN", true);

    companion object {
        const val MODEL_VERSION = 2

        fun fromScopeName(name: String): TetherCapability? {
            val trimmed = name.trim()
            if (trimmed.isEmpty() || trimmed == "*") return null
            return entries.firstOrNull { it.scopeName.equals(trimmed, ignoreCase = true) }
        }
    }
}

class TetherCapabilityManager {

    companion object {
        private const val TAG = "TetherCapabilityManager"

        val DEFAULT_ANDROID_CAPABILITIES = setOf(
            TetherCapability.NOTIFICATIONS,
            TetherCapability.MEDIA,
            TetherCapability.LOCK,
            TetherCapability.FILES,
            TetherCapability.INPUT,
            TetherCapability.TERMINAL,
            TetherCapability.APP_LAUNCH,
            TetherCapability.APP_MANAGEMENT,
            TetherCapability.POWER_ELEVATED,
            TetherCapability.LINUX_ADMIN,
            TetherCapability.WINDOWS_ADMIN,
        )

        val DEFAULT_WINDOWS_LEGACY_CAPABILITIES = setOf(
            TetherCapability.NOTIFICATIONS,
            TetherCapability.MEDIA,
            TetherCapability.TERMINAL,
            TetherCapability.POWER_ELEVATED,
            TetherCapability.WINDOWS_ADMIN,
            TetherCapability.APP_MANAGEMENT,
        )
    }

    // Fail closed until capabilities are actively negotiated with the authenticated peer.
    @Volatile
    private var negotiatedCapabilities: Set<TetherCapability> = emptySet()

    @Volatile
    private var peerOs: String = ""

    fun negotiateCapabilities(peerCapsString: String, os: String = "windows"): Set<TetherCapability> {
        val normalizedOs = os.trim().lowercase(java.util.Locale.US).ifEmpty { "windows" }
        peerOs = normalizedOs

        if (peerCapsString.isBlank()) {
            if (normalizedOs == "linux") {
                Log.w(TAG, "Linux host advertised empty capability set; failing closed to no capabilities.")
                negotiatedCapabilities = emptySet()
                return negotiatedCapabilities
            }
            Log.i(TAG, "Peer advertised no explicit capability restrictions. Defaulting to legacy Windows capabilities.")
            negotiatedCapabilities = DEFAULT_WINDOWS_LEGACY_CAPABILITIES
            return negotiatedCapabilities
        }

        val peerCaps = peerCapsString.split(",")
            .asSequence()
            .mapNotNull { TetherCapability.fromScopeName(it) }
            .filter { cap ->
                when (normalizedOs) {
                    "linux" -> cap != TetherCapability.WINDOWS_ADMIN
                    else -> cap != TetherCapability.LINUX_ADMIN
                }
            }
            .toSet()

        negotiatedCapabilities = DEFAULT_ANDROID_CAPABILITIES.intersect(peerCaps)
        Log.i(TAG, "Negotiated capabilities (os=$normalizedOs): ${getNegotiatedCapabilitiesString()}")
        if (!isCapabilityGranted(TetherCapability.MEDIA)) {
            Log.w(TAG, "WARNING: MEDIA capability is missing from negotiated set! Volume and media commands will be blocked.")
        }
        if (!isCapabilityGranted(TetherCapability.POWER_ELEVATED)) {
            Log.w(TAG, "WARNING: POWER_ELEVATED capability is missing from negotiated set! Power commands (shutdown, reboot, unlock) will be blocked.")
        }
        return negotiatedCapabilities
    }

    fun clearCapabilities() {
        negotiatedCapabilities = emptySet()
        peerOs = ""
    }

    fun isCapabilityGranted(capability: TetherCapability): Boolean {
        return negotiatedCapabilities.contains(capability)
    }

    fun canExecuteCommand(command: String): Boolean {
        val cmdLower = command.trim().lowercase(java.util.Locale.US)
        if (cmdLower.isEmpty()) return false

        if (cmdLower in setOf("app_get_installed", "get_installed_apps")) {
            val granted = isCapabilityGranted(TetherCapability.APP_LAUNCH) ||
                isCapabilityGranted(TetherCapability.APP_MANAGEMENT)
            if (!granted) {
                Log.w(TAG, "Command execution denied for '$command': missing APP_LAUNCH or APP_MANAGEMENT")
            }
            return granted
        }

        val requiredCap = when {
            cmdLower in setOf("lock", "lock_now", "lock_workstation") -> TetherCapability.LOCK
            cmdLower in setOf("shutdown", "poweroff", "halt", "reboot", "restart", "sleep", "suspend", "hibernate", "unlock", "panic", "panic_lock") -> TetherCapability.POWER_ELEVATED
            cmdLower in setOf("cmd", "powershell", "powershell7", "wsl", "bash") || cmdLower.startsWith("terminal_") -> TetherCapability.TERMINAL
            cmdLower.startsWith("notification_") -> TetherCapability.NOTIFICATIONS
            cmdLower.startsWith("admin_") || cmdLower.startsWith("service_") || cmdLower.startsWith("power_plan") ||
                cmdLower in setOf(
                    "battery_health_get", "battery_report_generate", "hardware_specs_get",
                    "power_plans_get", "printers_get", "usb_devices_get", "services_get",
                    "updates_get", "updates_check", "control_service", "check_updates"
                ) -> if (peerOs == "linux") TetherCapability.LINUX_ADMIN else TetherCapability.WINDOWS_ADMIN
            cmdLower == "app_launch" || cmdLower.startsWith("launch_") -> TetherCapability.APP_LAUNCH
            cmdLower.startsWith("app_") || cmdLower.startsWith("window_") ||
                cmdLower in setOf("get_running_windows") -> TetherCapability.APP_MANAGEMENT
            cmdLower.startsWith("files_") || cmdLower.startsWith("file_transfer_") -> TetherCapability.FILES
            cmdLower.startsWith("input_") -> TetherCapability.INPUT
            (cmdLower in setOf("volume_up", "volume_down", "volume_mute", "volume_get", "vol_get", "get_volume", "set_volume", "brightness_up", "brightness_down", "bright_up", "bright_down", "brightness_get", "bright_get", "get_brightness", "set_brightness", "laptop_state_get", "get_laptop_state", "mute", "mute_on", "mute_off", "set_mute_on", "set_mute_off")) ||
                cmdLower.startsWith("volume_set:") || cmdLower.startsWith("set_volume:") || cmdLower.startsWith("vol_set:") ||
                cmdLower.startsWith("brightness_set:") || cmdLower.startsWith("set_brightness:") || cmdLower.startsWith("bright_set:") ||
                cmdLower.startsWith("audio_") || cmdLower.startsWith("mic_") || cmdLower.startsWith("media_") -> TetherCapability.MEDIA
            else -> return false
        }

        val isGranted = isCapabilityGranted(requiredCap)
        if (!isGranted) {
            Log.w(TAG, "Command execution denied for '$command': missing required capability ${requiredCap.scopeName} (isElevated=${requiredCap.isElevated})")
        }
        return isGranted
    }

    fun getNegotiatedCapabilitiesString(): String {
        return negotiatedCapabilities.joinToString(",") { it.scopeName }
    }
}
