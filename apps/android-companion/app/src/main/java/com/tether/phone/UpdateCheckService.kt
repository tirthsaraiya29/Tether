package com.tether.phone

import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.os.Build
import android.util.Log
import androidx.core.app.ActivityCompat
import androidx.core.app.NotificationCompat
import androidx.core.app.NotificationManagerCompat
import androidx.work.Constraints
import androidx.work.CoroutineWorker
import androidx.work.ExistingPeriodicWorkPolicy
import androidx.work.NetworkType
import androidx.work.OneTimeWorkRequestBuilder
import androidx.work.PeriodicWorkRequestBuilder
import androidx.work.WorkManager
import androidx.work.WorkerParameters
import java.util.concurrent.TimeUnit

/**
 * Background update check implemented as a WorkManager CoroutineWorker. WorkManager honors
 * Android 8-16+ background execution and Foreground Service restrictions without requiring a
 * long-lived foreground service for a short network check.
 */
class UpdateCheckWorker(
    appContext: Context,
    params: WorkerParameters,
) : CoroutineWorker(appContext, params) {

    override suspend fun doWork(): Result {
        if (UpdateChecker.isDebugMode(applicationContext)) {
            Log.d(TAG, "Debug build detected - update check skipped.")
            return Result.success()
        }
        return try {
            checkAndNotifyUpdate()
            Result.success()
        } catch (e: Exception) {
            Log.e(TAG, "Error checking for updates: ${e.message}", e)
            Result.retry()
        }
    }

    private suspend fun checkAndNotifyUpdate() {
        val latest = UpdateChecker.fetchLatestRelease(applicationContext) ?: return
        if (latest.apkDownloadUrl.isNullOrBlank()) {
            Log.w(TAG, "No APK asset matches the installed distribution; skipping the update notification.")
            return
        }
        val currentVersion = BuildConfig.VERSION_NAME

        if (UpdateChecker.isNewerVersion(local = currentVersion, remote = latest.latestVersion)) {
            if (UpdateChecker.isSnoozed(applicationContext, latest.latestVersion)) {
                Log.i(TAG, "Update ${latest.latestVersion} is currently snoozed.")
                return
            }

            Log.i(TAG, "New critical update found: ${latest.latestVersion}")
            UpdateChecker.cacheUpdateInfo(applicationContext, latest)
            UpdateCheckService.notifyUpdateAvailable(applicationContext, latest)
        }
    }

    companion object {
        private const val TAG = "UpdateCheckWorker"
    }
}

/** Schedules update checks through WorkManager. Kept as an object for call-site compatibility. */
object UpdateCheckService {
    private const val TAG = "UpdateCheckScheduler"
    private const val UNIQUE_PERIODIC_WORK = "tether_periodic_update_check"
    private const val UNIQUE_IMMEDIATE_WORK = "tether_immediate_update_check"

    const val NOTIFICATION_ID = 5001
    private const val NOTIFICATION_REQ_CODE = 5002
    private const val NOTIFICATION_SNOOZE_REQ_CODE = 5003
    const val EXTRA_FROM_UPDATE_NOTIFICATION = "extra_from_update_notification"

    fun startCheck(context: Context) {
        if (UpdateChecker.isDebugMode(context)) return
        try {
            val constraints = Constraints.Builder()
                .setRequiredNetworkType(NetworkType.CONNECTED)
                .build()
            val request = OneTimeWorkRequestBuilder<UpdateCheckWorker>()
                .setConstraints(constraints)
                .build()
            WorkManager.getInstance(context).enqueueUniqueWork(
                UNIQUE_IMMEDIATE_WORK,
                androidx.work.ExistingWorkPolicy.REPLACE,
                request,
            )
        } catch (e: Exception) {
            Log.e(TAG, "Failed to schedule immediate update check: ${e.message}")
        }
    }

    fun schedulePeriodic(context: Context) {
        if (UpdateChecker.isDebugMode(context)) return
        try {
            val constraints = Constraints.Builder()
                .setRequiredNetworkType(NetworkType.CONNECTED)
                .build()
            val request = PeriodicWorkRequestBuilder<UpdateCheckWorker>(6, TimeUnit.HOURS)
                .setConstraints(constraints)
                .build()
            WorkManager.getInstance(context).enqueueUniquePeriodicWork(
                UNIQUE_PERIODIC_WORK,
                ExistingPeriodicWorkPolicy.KEEP,
                request,
            )
        } catch (e: Exception) {
            Log.e(TAG, "Failed to schedule periodic update check: ${e.message}")
        }
    }

    fun notifyUpdateAvailable(context: Context, updateInfo: UpdateInfo) {
        val intent = Intent(context, MainActivity::class.java).apply {
            flags = Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_SINGLE_TOP
            putExtra(EXTRA_FROM_UPDATE_NOTIFICATION, true)
        }

        val pendingIntent = PendingIntent.getActivity(
            context,
            NOTIFICATION_REQ_CODE,
            intent,
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE,
        )

        val snoozeIntent = Intent(context, UpdateSnoozeReceiver::class.java).apply {
            action = UpdateSnoozeReceiver.ACTION_SNOOZE_NOW
            putExtra(UpdateSnoozeReceiver.EXTRA_VERSION, updateInfo.latestVersion)
            putExtra(UpdateSnoozeReceiver.EXTRA_HOURS, 4)
        }
        val snoozePendingIntent = PendingIntent.getBroadcast(
            context,
            NOTIFICATION_SNOOZE_REQ_CODE,
            snoozeIntent,
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE,
        )

        val notification = NotificationCompat.Builder(context, TetherNotificationChannels.CHANNEL_UPDATES)
            .setSmallIcon(R.drawable.ic_launcher_foreground)
            .setContentTitle("Critical Tether Update Available")
            .setContentText("Version v${updateInfo.latestVersion} is ready with essential security fixes.")
            .setPriority(NotificationCompat.PRIORITY_HIGH)
            .setCategory(NotificationCompat.CATEGORY_SYSTEM)
            .setAutoCancel(true)
            .setContentIntent(pendingIntent)
            .addAction(R.drawable.ic_launcher_foreground, "Update Now", pendingIntent)
            .addAction(R.drawable.ic_launcher_foreground, "Remind in 4h", snoozePendingIntent)
            .build()

        val hasPermission = Build.VERSION.SDK_INT < Build.VERSION_CODES.TIRAMISU ||
                ActivityCompat.checkSelfPermission(context, android.Manifest.permission.POST_NOTIFICATIONS) == PackageManager.PERMISSION_GRANTED

        if (hasPermission) {
            NotificationManagerCompat.from(context).notify(NOTIFICATION_ID, notification)
        } else {
            Log.w(TAG, "POST_NOTIFICATIONS permission not granted; background notification skipped")
        }
    }
}
