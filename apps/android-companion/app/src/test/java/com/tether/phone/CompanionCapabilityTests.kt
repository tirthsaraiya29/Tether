package com.tether.phone

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class CompanionCapabilityTests {

    @Test
    fun testFromScopeName() {
        assertEquals(TetherCapability.POWER_ELEVATED, TetherCapability.fromScopeName("power_elevated"))
        assertNull(TetherCapability.fromScopeName("Automation"))
        assertNull(TetherCapability.fromScopeName("NON_EXISTENT_CAP"))
    }

    @Test
    fun testFromScopeName_DoesNotAliasLinuxAndWindowsAdmin() {
        assertEquals(TetherCapability.LINUX_ADMIN, TetherCapability.fromScopeName("LINUX_ADMIN"))
        assertEquals(TetherCapability.WINDOWS_ADMIN, TetherCapability.fromScopeName("WINDOWS_ADMIN"))
        assertEquals(TetherCapability.FILES, TetherCapability.fromScopeName("FILES"))
        assertEquals(TetherCapability.INPUT, TetherCapability.fromScopeName("INPUT"))
        assertEquals(TetherCapability.LOCK, TetherCapability.fromScopeName("LOCK"))
        assertEquals(TetherCapability.APP_LAUNCH, TetherCapability.fromScopeName("APP_LAUNCH"))
        assertNull(TetherCapability.fromScopeName("admin"))
        assertNull(TetherCapability.fromScopeName("*"))
    }

    @Test
    fun testNegotiateCapabilities_LinuxHostKeepsLinuxAdminAndRejectsWindowsAdmin() {
        val manager = TetherCapabilityManager()
        manager.negotiateCapabilities("FILES,NOTIFICATIONS,MEDIA,LOCK,TERMINAL,POWER_ELEVATED,INPUT,APP_LAUNCH,APP_MANAGEMENT,LINUX_ADMIN,WINDOWS_ADMIN", os = "linux")
        assertTrue(manager.isCapabilityGranted(TetherCapability.LINUX_ADMIN))
        assertFalse(manager.isCapabilityGranted(TetherCapability.WINDOWS_ADMIN))
        assertTrue(manager.isCapabilityGranted(TetherCapability.FILES))
        assertTrue(manager.isCapabilityGranted(TetherCapability.INPUT))
        assertTrue(manager.isCapabilityGranted(TetherCapability.LOCK))
        assertTrue(manager.isCapabilityGranted(TetherCapability.APP_LAUNCH))
        assertTrue(manager.canExecuteCommand("services_get"))
        assertTrue(manager.canExecuteCommand("lock_now"))
        assertTrue(manager.canExecuteCommand("launch_firefox"))
    }

    @Test
    fun testNegotiateCapabilities_EmptyString_WindowsDefaultsAndLinuxFailsClosed() {
        val manager = TetherCapabilityManager()
        val winNegotiated = manager.negotiateCapabilities("", os = "windows")
        assertEquals(TetherCapabilityManager.DEFAULT_WINDOWS_LEGACY_CAPABILITIES, winNegotiated)
        assertTrue(manager.isCapabilityGranted(TetherCapability.MEDIA))
        assertTrue(manager.isCapabilityGranted(TetherCapability.POWER_ELEVATED))

        val linuxNegotiated = manager.negotiateCapabilities("", os = "linux")
        assertTrue(linuxNegotiated.isEmpty())
        assertFalse(manager.canExecuteCommand("volume_up"))
        assertFalse(manager.canExecuteCommand("services_get"))
    }

    @Test
    fun testNegotiateCapabilities_RestrictedPeer_IntersectsCorrectly() {
        val manager = TetherCapabilityManager()
        val negotiated = manager.negotiateCapabilities("MEDIA,LOCK", os = "linux")
        assertTrue(negotiated.contains(TetherCapability.MEDIA))
        assertTrue(negotiated.contains(TetherCapability.LOCK))
        assertFalse(negotiated.contains(TetherCapability.POWER_ELEVATED))
        assertFalse(manager.isCapabilityGranted(TetherCapability.POWER_ELEVATED))
    }

    @Test
    fun testCanExecuteCommand_SeparatesLockPowerLaunchAndAppManagement() {
        val manager = TetherCapabilityManager()
        manager.negotiateCapabilities("MEDIA,LOCK", os = "linux")
        assertTrue(manager.canExecuteCommand("lock_now"))
        assertFalse(manager.canExecuteCommand("unlock"))
        assertFalse(manager.canExecuteCommand("shutdown"))
        assertTrue(manager.canExecuteCommand("volume_up"))
        assertTrue(manager.canExecuteCommand("brightness_down"))

        manager.negotiateCapabilities("APP_MANAGEMENT", os = "linux")
        assertTrue(manager.canExecuteCommand("app_close_window"))
        assertTrue(manager.canExecuteCommand("app_get_installed"))
        assertFalse(manager.canExecuteCommand("app_launch"))
        assertFalse(manager.canExecuteCommand("launch_terminal"))

        manager.negotiateCapabilities("APP_LAUNCH", os = "linux")
        assertTrue(manager.canExecuteCommand("app_launch"))
        assertTrue(manager.canExecuteCommand("app_get_installed"))
        assertFalse(manager.canExecuteCommand("app_close_window"))
    }
}
