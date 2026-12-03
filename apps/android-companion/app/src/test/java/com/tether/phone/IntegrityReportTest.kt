package com.tether.phone

import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class IntegrityReportTest {

    private fun report(
        bootloaderLocked: Boolean = true,
        notRooted: Boolean = true,
        devOptionsDisabled: Boolean = true,
        usbDebuggingDisabled: Boolean = true,
        appIntegrityValid: Boolean = true,
        secureLockscreenEnabled: Boolean = true,
    ) = IntegrityReport(
        isBootloaderLocked = bootloaderLocked,
        isNotRooted = notRooted,
        isDevOptionsDisabled = devOptionsDisabled,
        isUsbDebuggingDisabled = usbDebuggingDisabled,
        isAppIntegrityValid = appIntegrityValid,
        isSecureLockscreenEnabled = secureLockscreenEnabled,
    )

    @Test
    fun failedChecksListsEveryFailedRequirementAndOnlyFailedRequirements() {
        val result = report(
            bootloaderLocked = false,
            devOptionsDisabled = false,
            appIntegrityValid = false,
        )

        assertFalse(result.allChecksPassed)
        assertTrue(
            result.failedChecks == listOf(
                "Bootloader lock status",
                "Developer options",
                "APK signing identity",
            )
        )
    }

    @Test
    fun passedReportHasNoFailureDiagnostics() {
        val result = report()

        assertTrue(result.allChecksPassed)
        assertTrue(result.failedChecks.isEmpty())
    }

    @Test
    fun allMandatoryChecksMustPass() {
        assertTrue(report().allChecksPassed)
    }

    @Test
    fun unlockedBootloaderRejectsAccess() {
        assertFalse(report(bootloaderLocked = false).allChecksPassed)
    }

    @Test
    fun rootedDeviceRejectsAccess() {
        assertFalse(report(notRooted = false).allChecksPassed)
    }

    @Test
    fun enabledDeveloperOptionsRejectAccess() {
        assertFalse(report(devOptionsDisabled = false).allChecksPassed)
    }

    @Test
    fun enabledUsbDebuggingRejectsAccess() {
        assertFalse(report(usbDebuggingDisabled = false).allChecksPassed)
    }

    @Test
    fun unexpectedApkSigningIdentityRejectsAccess() {
        assertFalse(report(appIntegrityValid = false).allChecksPassed)
    }

    @Test
    fun missingSecureLockscreenRejectsAccess() {
        assertFalse(report(secureLockscreenEnabled = false).allChecksPassed)
    }
}
