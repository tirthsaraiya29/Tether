<<<<<<< HEAD
package com.tether.phone

import android.util.Log

enum class TetherCapability(val scopeName: String, val isElevated: Boolean) {
    CLIPBOARD("CLIPBOARD", false),
    NOTIFICATIONS("NOTIFICATIONS", false),
    MEDIA("MEDIA", false),
    TERMINAL("TERMINAL", true),
    POWER_ELEVATED("POWER_ELEVATED", true),
    WINDOWS_ADMIN("WINDOWS_ADMIN", true),
    APP_MANAGEMENT("APP_MANAGEMENT", false),
    AUTOMATION("AUTOMATION", false);

    companion object {
        fun fromScopeName(name: String): TetherCapability? {
            return entries.firstOrNull { it.scopeName.equals(name, ignoreCase = true) }
        }
    }
}

class TetherCapabilityManager {

    companion object {
        private const val TAG = "TetherCapabilityManager"

        val DEFAULT_ANDROID_CAPABILITIES = setOf(
            TetherCapability.CLIPBOARD,
            TetherCapability.NOTIFICATIONS,
            TetherCapability.MEDIA,
            TetherCapability.TERMINAL,
            TetherCapability.POWER_ELEVATED,
            TetherCapability.WINDOWS_ADMIN,
            TetherCapability.APP_MANAGEMENT,
            TetherCapability.AUTOMATION,
        )
    }

    private var negotiatedCapabilities: Set<TetherCapability> = DEFAULT_ANDROID_CAPABILITIES

    fun negotiateCapabilities(peerCapsString: String): Set<TetherCapability> {
        if (peerCapsString.isBlank()) {
            Log.i(TAG, "Peer advertised no explicit capability restrictions. Defaulting to standard capabilities.")
            negotiatedCapabilities = DEFAULT_ANDROID_CAPABILITIES
            return negotiatedCapabilities
        }
        val peerCaps = peerCapsString.split(",")
            .asSequence()
            .mapNotNull { TetherCapability.fromScopeName(it.trim()) }
            .toSet()

        negotiatedCapabilities = DEFAULT_ANDROID_CAPABILITIES.intersect(peerCaps)
        Log.i(TAG, "Negotiated capabilities: ${getNegotiatedCapabilitiesString()}")
        if (!isCapabilityGranted(TetherCapability.MEDIA)) {
            Log.w(TAG, "WARNING: MEDIA capability is missing from negotiated set! Volume and media commands will be blocked.")
        }
        if (!isCapabilityGranted(TetherCapability.POWER_ELEVATED)) {
            Log.w(TAG, "WARNING: POWER_ELEVATED capability is missing from negotiated set! Power commands (shutdown, reboot, lock) will be blocked.")
        }
        return negotiatedCapabilities
    }

    fun isCapabilityGranted(capability: TetherCapability): Boolean {
        return negotiatedCapabilities.contains(capability)
    }

    fun canExecuteCommand(command: String): Boolean {
        val cmdLower = command.lowercase()
        val requiredCap = when {
            cmdLower in setOf("shutdown", "reboot", "sleep", "halt", "lock_now", "unlock", "lock") -> TetherCapability.POWER_ELEVATED
            cmdLower in setOf("cmd", "powershell", "powershell7", "wsl", "bash") || cmdLower.startsWith("terminal_") -> TetherCapability.TERMINAL
            cmdLower in setOf("copy", "paste", "clipboard") || cmdLower.startsWith("clipboard_") -> TetherCapability.CLIPBOARD
            cmdLower.startsWith("notification_") -> TetherCapability.NOTIFICATIONS
            cmdLower.startsWith("admin_") || cmdLower.startsWith("service_") || cmdLower.startsWith("power_plan") ||
                cmdLower in setOf("battery_health_get", "printers_get", "usb_devices_get", "services_get", "updates_check") -> TetherCapability.WINDOWS_ADMIN
            cmdLower.startsWith("app_") || cmdLower.startsWith("launch_") -> TetherCapability.APP_MANAGEMENT
            cmdLower.startsWith("workflow_") -> TetherCapability.AUTOMATION
            (cmdLower in setOf("volume_up", "volume_down", "volume_mute", "volume_get", "vol_get", "get_volume", "set_volume", "brightness_up", "brightness_down", "bright_up", "bright_down", "brightness_get", "bright_get", "get_brightness", "set_brightness")) ||
                cmdLower.startsWith("volume_set:") || cmdLower.startsWith("set_volume:") || cmdLower.startsWith("vol_set:") ||
                cmdLower.startsWith("brightness_set:") || cmdLower.startsWith("set_brightness:") || cmdLower.startsWith("bright_set:") ||
                cmdLower.startsWith("audio_") || cmdLower.startsWith("mic_") || cmdLower.startsWith("media_") -> TetherCapability.MEDIA
            else -> TetherCapability.MEDIA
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
=======
package com.tether.phone

import android.util.Log

enum class TetherCapability(val scopeName: String, val isElevated: Boolean) {
    NOTIFICATIONS("NOTIFICATIONS", false),
    MEDIA("MEDIA", false),
    TERMINAL("TERMINAL", true),
    POWER_ELEVATED("POWER_ELEVATED", true),
    WINDOWS_ADMIN("WINDOWS_ADMIN", true),
    APP_MANAGEMENT("APP_MANAGEMENT", false);

    companion object {
        fun fromScopeName(name: String): TetherCapability? {
            // LINUX_ADMIN / ADMIN are the Linux host's names for the same admin scope.
            if (name.equals("LINUX_ADMIN", ignoreCase = true) || name.equals("ADMIN", ignoreCase = true)) {
                return WINDOWS_ADMIN
            }
            return entries.firstOrNull { it.scopeName.equals(name, ignoreCase = true) }
        }
    }
}

class TetherCapabilityManager {

    companion object {
        private const val TAG = "TetherCapabilityManager"

        val DEFAULT_ANDROID_CAPABILITIES = setOf(
            TetherCapability.NOTIFICATIONS,
            TetherCapability.MEDIA,
            TetherCapability.TERMINAL,
            TetherCapability.POWER_ELEVATED,
            TetherCapability.WINDOWS_ADMIN,
            TetherCapability.APP_MANAGEMENT,
        )
    }

    private var negotiatedCapabilities: Set<TetherCapability> = DEFAULT_ANDROID_CAPABILITIES

    fun negotiateCapabilities(peerCapsString: String): Set<TetherCapability> {
        if (peerCapsString.isBlank()) {
            Log.i(TAG, "Peer advertised no explicit capability restrictions. Defaulting to standard capabilities.")
            negotiatedCapabilities = DEFAULT_ANDROID_CAPABILITIES
            return negotiatedCapabilities
        }
        val peerCaps = peerCapsString.split(",")
            .asSequence()
            .mapNotNull { TetherCapability.fromScopeName(it.trim()) }
            .toSet()

        negotiatedCapabilities = DEFAULT_ANDROID_CAPABILITIES.intersect(peerCaps)
        Log.i(TAG, "Negotiated capabilities: ${getNegotiatedCapabilitiesString()}")
        if (!isCapabilityGranted(TetherCapability.MEDIA)) {
            Log.w(TAG, "WARNING: MEDIA capability is missing from negotiated set! Volume and media commands will be blocked.")
        }
        if (!isCapabilityGranted(TetherCapability.POWER_ELEVATED)) {
            Log.w(TAG, "WARNING: POWER_ELEVATED capability is missing from negotiated set! Power commands (shutdown, reboot, lock) will be blocked.")
        }
        return negotiatedCapabilities
    }

    fun isCapabilityGranted(capability: TetherCapability): Boolean {
        return negotiatedCapabilities.contains(capability)
    }

    fun canExecuteCommand(command: String): Boolean {
        val cmdLower = command.lowercase()
        val requiredCap = when {
            cmdLower in setOf("shutdown", "reboot", "sleep", "halt", "lock_now", "unlock", "lock") -> TetherCapability.POWER_ELEVATED
            cmdLower in setOf("cmd", "powershell", "powershell7", "wsl", "bash") || cmdLower.startsWith("terminal_") -> TetherCapability.TERMINAL
            cmdLower.startsWith("notification_") -> TetherCapability.NOTIFICATIONS
            cmdLower.startsWith("admin_") || cmdLower.startsWith("service_") || cmdLower.startsWith("power_plan") ||
                cmdLower in setOf("battery_health_get", "printers_get", "usb_devices_get", "services_get", "updates_check") -> TetherCapability.WINDOWS_ADMIN
            cmdLower.startsWith("app_") || cmdLower.startsWith("launch_") -> TetherCapability.APP_MANAGEMENT
            (cmdLower in setOf("volume_up", "volume_down", "volume_mute", "volume_get", "vol_get", "get_volume", "set_volume", "brightness_up", "brightness_down", "bright_up", "bright_down", "brightness_get", "bright_get", "get_brightness", "set_brightness")) ||
                cmdLower.startsWith("volume_set:") || cmdLower.startsWith("set_volume:") || cmdLower.startsWith("vol_set:") ||
                cmdLower.startsWith("brightness_set:") || cmdLower.startsWith("set_brightness:") || cmdLower.startsWith("bright_set:") ||
                cmdLower.startsWith("audio_") || cmdLower.startsWith("mic_") || cmdLower.startsWith("media_") -> TetherCapability.MEDIA
            else -> TetherCapability.MEDIA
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
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
