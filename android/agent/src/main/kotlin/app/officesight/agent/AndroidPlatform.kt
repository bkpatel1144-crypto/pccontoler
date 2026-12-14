package app.officesight.agent

import android.app.ActivityManager
import android.app.KeyguardManager
import android.app.admin.DevicePolicyManager
import android.app.usage.UsageEvents
import android.app.usage.UsageStatsManager
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.net.Uri
import android.os.BatteryManager
import android.os.Build
import android.os.Environment
import android.os.Handler
import android.os.Looper
import android.os.PowerManager
import android.os.StatFs
import android.os.SystemClock
import android.os.storage.StorageManager
import android.util.DisplayMetrics
import android.view.WindowManager
import app.officesight.core.Activity
import app.officesight.core.AgentPlatform
import app.officesight.core.Capture
import app.officesight.core.Const
import app.officesight.core.Folders
import app.officesight.core.LocalNet
import app.officesight.core.Msg
import app.officesight.core.NetInfo
import app.officesight.core.Policy
import app.officesight.core.RemoteException
import app.officesight.core.RemotePath
import java.io.File

/** The Android half of the employee app: what the shared agent code needs from the phone. */
class AndroidPlatform(private val ctx: Context) : AgentPlatform {
    private val main = Handler(Looper.getMainLooper())
    private var lastAsk = 0L
    @Volatile private var policy = Policy()

    override val platform = "android"
    override fun machineName() = Agent.deviceName
    override fun osText() = "Android ${Build.VERSION.RELEASE}"
    override fun primaryMac() = ""   // Android hides the hardware address (and phones aren't woken over the network)
    override fun machineId() = Agent.machineId
    override fun userName() = Agent.employee

    override fun screenSize(): Pair<Int, Int> {
        val wm = ctx.getSystemService(Context.WINDOW_SERVICE) as WindowManager
        if (Build.VERSION.SDK_INT >= 30) {
            val b = wm.maximumWindowMetrics.bounds
            return b.width() to b.height()
        }
        val m = DisplayMetrics()
        @Suppress("DEPRECATION")
        wm.defaultDisplay.getRealMetrics(m)
        return m.widthPixels to m.heightPixels
    }

    override fun network(): NetInfo = NetInfo.current()

    override fun activity(): Activity {
        val pm = ctx.getSystemService(Context.POWER_SERVICE) as PowerManager
        val km = ctx.getSystemService(Context.KEYGUARD_SERVICE) as KeyguardManager
        val interactive = pm.isInteractive
        val locked = km.isKeyguardLocked
        if (!interactive) return Activity(9999, "Screen off", "", false)
        if (locked) return Activity(9999, "Lock screen", "", false)
        val c = Agent.control
        val pkg = c?.foregroundPackage ?: usageForeground()
        val label = pkg?.let { appLabel(ctx, it) } ?: ""
        val idle = if (c != null) ((System.currentTimeMillis() - c.lastInteraction) / 1000).toInt().coerceAtLeast(0) else 0
        return Activity(idle, label, c?.currentSite ?: "", true)
    }

    private var usagePkg: String? = null
    private var usageReadTo = 0L

    /**
     * The app in front, from Android's usage history (when control and app rules are off).
     * Remembers the last app seen and reads only newer events, so an app that has been open for hours is still found.
     */
    @Synchronized private fun usageForeground(): String? {
        return try {
            val usm = ctx.getSystemService(Context.USAGE_STATS_SERVICE) as UsageStatsManager
            val end = System.currentTimeMillis()
            val start = if (usageReadTo in 1 until end) usageReadTo - 1000 else end - 24 * 60 * 60 * 1000L
            val ev = usm.queryEvents(start, end)
            val e = UsageEvents.Event()
            while (ev.hasNextEvent()) {
                ev.getNextEvent(e)
                @Suppress("DEPRECATION")
                if (e.eventType == UsageEvents.Event.MOVE_TO_FOREGROUND) usagePkg = e.packageName
            }
            if (usagePkg == null) {
                // Nothing came to the front in the last day: use the app used most recently.
                usagePkg = usm.queryUsageStats(UsageStatsManager.INTERVAL_BEST, end - 7 * 24 * 60 * 60 * 1000L, end)
                    ?.filter { it.lastTimeUsed > 0 }?.maxByOrNull { it.lastTimeUsed }?.packageName
            }
            usageReadTo = end
            usagePkg
        } catch (e: Exception) { null }
    }

    override fun capture(maxWidth: Int, quality: Int): Capture {
        val c = Agent.capturer
        if (c != null) return c.frame(maxWidth, quality)
        askToAllowViewing()
        return Capture(null, 0, 0, "screen-sharing-off")
    }

    /** The admin wants to see the screen but viewing isn't allowed since the last restart: ask the employee (at most once a minute). */
    private fun askToAllowViewing() {
        val now = SystemClock.elapsedRealtime()
        if (now - lastAsk < 60_000) return
        lastAsk = now
        main.post {
            Notices.askToAllowViewing(ctx)
            // With control turned on, Android lets the app show the "Start now" question directly.
            if (Agent.control != null) {
                try { ctx.startActivity(Intent(ctx, ProjectionActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)) } catch (_: Exception) {}
            }
        }
    }

    override fun info(): Msg {
        val am = ctx.getSystemService(Context.ACTIVITY_SERVICE) as ActivityManager
        val mem = ActivityManager.MemoryInfo().also { am.getMemoryInfo(it) }
        val stat = StatFs(Environment.getDataDirectory().path)
        val gb = 1024L * 1024 * 1024
        val bm = ctx.getSystemService(Context.BATTERY_SERVICE) as BatteryManager
        val battery = bm.getIntProperty(BatteryManager.BATTERY_PROPERTY_CAPACITY).takeIf { it in 0..100 } ?: -1
        val cpu = if (Build.VERSION.SDK_INT >= 31 && Build.SOC_MODEL != Build.UNKNOWN) "${Build.SOC_MANUFACTURER} ${Build.SOC_MODEL}" else Build.HARDWARE
        return Msg("info")
            .set("platform", platform)
            .set("os", "Android ${Build.VERSION.RELEASE} (API ${Build.VERSION.SDK_INT})")
            .set("osBuild", Build.DISPLAY)
            .set("model", "${Build.MANUFACTURER.replaceFirstChar { it.uppercase() }} ${Build.MODEL}")
            .set("cpu", cpu)
            .set("cores", Runtime.getRuntime().availableProcessors())
            .set("ramMB", (mem.totalMem / (1024 * 1024)).toInt())
            .set("diskGB", (stat.totalBytes / gb).toInt())
            .set("diskFreeGB", (stat.availableBytes / gb).toInt())
            .set("uptimeMin", (SystemClock.elapsedRealtime() / 60000).toInt())
            .set("ips", LocalNet.interfaces().joinToString(",") { it.ip })
            .set("macs", "")
            .set("battery", battery)
            .set("user", userName())
            .set("machine", machineName())
            .set("v", Const.VERSION)
    }

    override fun openUrl(url: String) {
        main.post {
            val i = Intent(Intent.ACTION_VIEW, Uri.parse(url)).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
            try { ctx.startActivity(i) } catch (_: Exception) {}
            Notices.message(ctx, "Your office opened a website", url)
        }
    }

    override fun showMessage(text: String) {
        main.post {
            Notices.message(ctx, "Message from your office", text)
            Agent.control?.overlays?.showMessage(text)
        }
    }

    override fun notify(text: String) { main.post { Notices.message(ctx, "OfficeSight", text) } }

    override fun setMode(mode: String) {
        Agent.update { it.copy(mode = mode) }
        main.post {
            Agent.control?.overlays?.setMode(mode)
            Agent.service?.refresh()
            if (mode == "none") Notices.clearAttention(ctx)
        }
    }

    override fun setLock(on: Boolean) {
        Agent.update { it.copy(locked = on) }
        main.post {
            val c = Agent.control
            if (c != null) c.overlays.setLocked(on)
            else if (on) lockWithDeviceAdmin()
            Agent.service?.refresh()
        }
    }

    private fun lockWithDeviceAdmin(): Boolean {
        val dpm = ctx.getSystemService(Context.DEVICE_POLICY_SERVICE) as DevicePolicyManager
        if (!dpm.isAdminActive(ComponentName(ctx, AdminReceiver::class.java))) return false
        return try { dpm.lockNow(); true } catch (e: Exception) { false }
    }

    override fun input(m: Msg) {
        Agent.control?.input?.handle(m)
    }

    override fun power(action: String) {
        when (action) {
            "cancel" -> return
            "logoff" -> {
                // The nearest thing on a phone: lock the screen.
                if (!lockWithDeviceAdmin()) throw RemoteException("To lock this phone from the admin app, turn on Lock protection in OfficeSight on the phone.")
            }
            "restart", "shutdown" -> throw RemoteException("Android phones can't be restarted or shut down from the admin app. You can lock the screen or send a message instead.")
            else -> throw RemoteException("Unknown power action")
        }
    }

    override fun folders(): Folders {
        @Suppress("DEPRECATION")
        val base = File(Environment.getExternalStoragePublicDirectory(Environment.DIRECTORY_DOWNLOADS), "OfficeSight")
        val from = File(base, Const.FROM_ADMIN)
        val out = File(base, Const.OUTBOX)
        from.mkdirs(); out.mkdirs()
        return Folders(base.path, from.path, out.path)
    }

    override fun roots(): List<String> {
        val list = ArrayList<String>()
        @Suppress("DEPRECATION")
        list.add(Environment.getExternalStorageDirectory().path)
        if (Build.VERSION.SDK_INT >= 30) {
            val sm = ctx.getSystemService(Context.STORAGE_SERVICE) as StorageManager
            for (v in sm.storageVolumes) v.directory?.path?.let { if (it !in list) list.add(it) }
        }
        return list
    }

    override fun filesDeniedHint() = "On the phone, open OfficeSight and turn on Files."

    override fun policyChanged(p: Policy) {
        val changed = policy.version != 0L && policy != p
        policy = p
        Agent.control?.policy = p
        if (changed) main.post { Notices.message(ctx, "Your office updated the rules", rulesText(p)) }
    }

    override fun fileArrived(path: String) {
        main.post { Notices.message(ctx, "A file from your office", "${RemotePath.fileName(path)} is in Download/OfficeSight/${Const.FROM_ADMIN}.") }
    }

    override fun fileCollected(name: String) {
        main.post { Notices.message(ctx, "Delivered to your office", "$name was collected. It is now in Download/OfficeSight/${Const.OUTBOX}/Sent.") }
    }

    companion object {
        fun appLabel(ctx: Context, pkg: String): String = try {
            val pm = ctx.packageManager
            pm.getApplicationLabel(pm.getApplicationInfo(pkg, PackageManager.GET_META_DATA)).toString()
        } catch (e: Exception) { pkg }

        fun rulesText(p: Policy): String {
            val parts = ArrayList<String>()
            if (p.blockedApps.isNotEmpty()) parts.add("Blocked apps: ${p.blockedApps.joinToString(", ")}")
            if (p.blockedSites.isNotEmpty()) parts.add("Blocked websites: ${p.blockedSites.joinToString(", ")}")
            if (p.hoursOn) parts.add("Only during ${p.hoursText}")
            if (p.shotMinutes > 0) parts.add("A screenshot every ${p.shotMinutes} minutes while the screen is on")
            return if (parts.isEmpty()) "No apps or websites are blocked." else parts.joinToString(". ") + "."
        }
    }
}
