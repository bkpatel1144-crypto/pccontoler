package app.officesight.agent

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.Context
import android.content.Intent
import android.content.pm.ServiceInfo
import android.media.projection.MediaProjectionManager
import android.net.wifi.WifiManager
import android.os.Build
import android.os.IBinder
import android.os.PowerManager
import androidx.core.app.NotificationCompat
import androidx.core.app.ServiceCompat
import app.officesight.core.AgentOptions
import app.officesight.core.AgentServer

/**
 * Keeps OfficeSight running: answers the admin apps on the office network, and always shows the
 * "OfficeSight is on" notification so the employee can see it is there.
 */
class AgentService : Service() {
    private var wake: PowerManager.WakeLock? = null
    private var wifi: WifiManager.WifiLock? = null
    private var multicast: WifiManager.MulticastLock? = null
    private var projectionType = false

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onCreate() {
        super.onCreate()
        Notices.channels(this)
        goForeground()
        Agent.service = this
        val key = Agent.key
        if (key == null) { stopSelf(); return }
        val pm = getSystemService(Context.POWER_SERVICE) as PowerManager
        wake = pm.newWakeLock(PowerManager.PARTIAL_WAKE_LOCK, "OfficeSight:network").apply { setReferenceCounted(false); acquire() }
        val wm = applicationContext.getSystemService(Context.WIFI_SERVICE) as WifiManager
        @Suppress("DEPRECATION")
        wifi = wm.createWifiLock(if (Build.VERSION.SDK_INT >= 29) WifiManager.WIFI_MODE_FULL_HIGH_PERF else WifiManager.WIFI_MODE_FULL, "OfficeSight")
            .apply { setReferenceCounted(false); acquire() }
        multicast = wm.createMulticastLock("OfficeSight discovery").apply { setReferenceCounted(false); acquire() }

        if (Agent.server == null) {
            val server = AgentServer(AndroidPlatform(applicationContext), Agent.dataDir, key, AgentOptions(test = Agent.testMode))
            server.onAdminsChanged = { n -> Agent.update { it.copy(admins = n) }; refresh() }
            Agent.server = server
            server.start()
        }
        Agent.update { it.copy(running = true, locked = Agent.server?.isLocked == true) }
    }

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        when (intent?.action) {
            ACTION_PROJECTION -> {
                val code = intent.getIntExtra("code", 0)
                @Suppress("DEPRECATION")
                val data: Intent? = if (Build.VERSION.SDK_INT >= 33) intent.getParcelableExtra("data", Intent::class.java) else intent.getParcelableExtra("data")
                if (data != null) startProjection(code, data)
            }
            ACTION_REFRESH -> refresh()
        }
        return START_STICKY
    }

    private fun startProjection(code: Int, data: Intent) {
        try {
            // Android needs the screen-sharing service type before it hands out the projection.
            projectionType = true
            goForeground()
            val mpm = getSystemService(Context.MEDIA_PROJECTION_SERVICE) as MediaProjectionManager
            val projection = mpm.getMediaProjection(code, data) ?: return
            Agent.capturer?.stop()
            Agent.capturer = ScreenCapturer(applicationContext, projection) {
                Agent.capturer = null
                projectionType = false
                Agent.update { it.copy(projecting = false) }
                goForeground()
            }
            Agent.update { it.copy(projecting = true) }
            Agent.server?.store?.audit("Screen viewing allowed on this phone")
        } catch (e: Exception) {
            projectionType = false
            Agent.server?.store?.audit("Screen viewing could not start: ${e.message}")
            goForeground()
        }
    }

    /** Updates the always-on notification (mode, admins, whether screen viewing is allowed). */
    fun refresh() {
        try {
            (getSystemService(Context.NOTIFICATION_SERVICE) as NotificationManager).notify(Notices.STATUS_ID, Notices.status(this))
        } catch (_: Exception) {}
    }

    private fun goForeground() {
        var type = 0
        if (Build.VERSION.SDK_INT >= 34) type = type or ServiceInfo.FOREGROUND_SERVICE_TYPE_SPECIAL_USE
        if (projectionType && Build.VERSION.SDK_INT >= 29) type = type or ServiceInfo.FOREGROUND_SERVICE_TYPE_MEDIA_PROJECTION
        try {
            ServiceCompat.startForeground(this, Notices.STATUS_ID, Notices.status(this), type)
        } catch (e: Exception) {
            if (projectionType) { projectionType = false; goForeground() }
        }
    }

    override fun onDestroy() {
        Agent.service = null
        Agent.capturer?.stop()
        Agent.capturer = null
        Agent.server?.stop()
        Agent.server = null
        try { wake?.release() } catch (_: Exception) {}
        try { wifi?.release() } catch (_: Exception) {}
        try { multicast?.release() } catch (_: Exception) {}
        Agent.update { AgentStatus() }
        super.onDestroy()
    }

    companion object {
        const val ACTION_PROJECTION = "app.officesight.agent.PROJECTION"
        const val ACTION_REFRESH = "app.officesight.agent.REFRESH"
    }
}

/** Notifications the employee sees. */
object Notices {
    const val STATUS_ID = 1
    private const val MESSAGE_ID = 100
    const val ATTENTION_ID = 2
    private var nextId = MESSAGE_ID

    fun channels(ctx: Context) {
        val nm = ctx.getSystemService(Context.NOTIFICATION_SERVICE) as NotificationManager
        nm.createNotificationChannel(NotificationChannel("status", "OfficeSight is on", NotificationManager.IMPORTANCE_LOW).apply {
            description = "Always shown while OfficeSight runs. Says when your office is viewing or controlling this phone."
            setShowBadge(false)
        })
        nm.createNotificationChannel(NotificationChannel("messages", "Messages from your office", NotificationManager.IMPORTANCE_HIGH).apply {
            description = "Messages, files and rule changes from your office."
        })
        nm.createNotificationChannel(NotificationChannel("attention", "Screen viewing requests", NotificationManager.IMPORTANCE_HIGH).apply {
            description = "Your office wants to see this screen and needs you to allow it."
        })
    }

    private fun open(ctx: Context): PendingIntent = PendingIntent.getActivity(
        ctx, 0, Intent(ctx, MainActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK), PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT,
    )

    fun allowViewing(ctx: Context): PendingIntent = PendingIntent.getActivity(
        ctx, 1, Intent(ctx, ProjectionActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK), PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT,
    )

    fun status(ctx: Context): Notification {
        val s = Agent.status.value
        val text = when (s.mode) {
            "control" -> "Your office is controlling this phone."
            "view" -> "Your office is viewing this screen."
            else -> if (s.locked) "This phone is locked by your office." else "Your office can view this screen and help you when needed."
        }
        val b = NotificationCompat.Builder(ctx, "status")
            .setSmallIcon(R.drawable.ic_stat_lens)
            .setContentTitle(if (s.mode == "none") "OfficeSight is on" else if (s.mode == "control") "OfficeSight: controlled by your office" else "OfficeSight: your office is viewing")
            .setContentText(text)
            .setStyle(NotificationCompat.BigTextStyle().bigText(text + if (!s.projecting) " Screen viewing is waiting for you to allow it." else ""))
            .setOngoing(true)
            .setOnlyAlertOnce(true)
            .setShowWhen(false)
            .setCategory(NotificationCompat.CATEGORY_SERVICE)
            .setForegroundServiceBehavior(NotificationCompat.FOREGROUND_SERVICE_IMMEDIATE)
            .setColor(if (s.mode == "control") 0xFFC42B1C.toInt() else 0xFF18181B.toInt())
            .setContentIntent(open(ctx))
        if (!s.projecting) b.addAction(0, "Allow screen viewing", allowViewing(ctx))
        return b.build()
    }

    fun message(ctx: Context, title: String, text: String) {
        val n = NotificationCompat.Builder(ctx, "messages")
            .setSmallIcon(R.drawable.ic_stat_lens)
            .setContentTitle(title)
            .setContentText(text)
            .setStyle(NotificationCompat.BigTextStyle().bigText(text))
            .setPriority(NotificationCompat.PRIORITY_HIGH)
            .setAutoCancel(true)
            .setContentIntent(open(ctx))
            .build()
        try { (ctx.getSystemService(Context.NOTIFICATION_SERVICE) as NotificationManager).notify(nextId++, n) } catch (_: SecurityException) {}
    }

    fun askToAllowViewing(ctx: Context) {
        val n = NotificationCompat.Builder(ctx, "attention")
            .setSmallIcon(R.drawable.ic_stat_lens)
            .setContentTitle("Your office wants to see this screen")
            .setContentText("Tap to allow screen viewing. You'll always see a notice while they watch.")
            .setPriority(NotificationCompat.PRIORITY_HIGH)
            .setAutoCancel(true)
            .setContentIntent(allowViewing(ctx))
            .build()
        try { (ctx.getSystemService(Context.NOTIFICATION_SERVICE) as NotificationManager).notify(ATTENTION_ID, n) } catch (_: SecurityException) {}
    }

    fun clearAttention(ctx: Context) {
        (ctx.getSystemService(Context.NOTIFICATION_SERVICE) as NotificationManager).cancel(ATTENTION_ID)
    }
}
