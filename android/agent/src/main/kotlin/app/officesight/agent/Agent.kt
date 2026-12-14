package app.officesight.agent

import android.app.ActivityManager
import android.app.Application
import android.app.job.JobInfo
import android.app.job.JobScheduler
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.os.Build
import android.provider.Settings
import app.officesight.core.AgentServer
import app.officesight.core.Callback
import app.officesight.core.Crypto
import app.officesight.core.fromHex
import app.officesight.core.hex
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import java.io.File
import java.security.MessageDigest

class AgentApp : Application() {
    override fun onCreate() {
        super.onCreate()
        Agent.init(this)
    }
}

/** What the app screen shows: kept current by the service. */
data class AgentStatus(
    val running: Boolean = false,
    val admins: Int = 0,
    val mode: String = "none",
    val projecting: Boolean = false,
    val locked: Boolean = false,
)

/** Settings and shared state of the employee app. */
object Agent {
    lateinit var app: Context
        private set

    @Volatile var server: AgentServer? = null
    @Volatile var control: ControlService? = null
    @Volatile var capturer: ScreenCapturer? = null
    @Volatile var service: AgentService? = null

    private val _status = MutableStateFlow(AgentStatus())
    val status: StateFlow<AgentStatus> = _status

    fun update(f: (AgentStatus) -> AgentStatus) { _status.value = f(_status.value) }

    fun init(ctx: Context) { app = ctx.applicationContext }

    private val prefs get() = app.getSharedPreferences("officesight", Context.MODE_PRIVATE)

    val isSetUp: Boolean get() = prefs.getString("key", null) != null
    val key: ByteArray? get() = prefs.getString("key", null)?.let { fromHex(it) }
    val employee: String get() = prefs.getString("employee", "") ?: ""
    val testMode: Boolean get() = prefs.getBoolean("test", false)
    val dataDir: File get() = File(app.filesDir, "agent").apply { mkdirs() }

    val deviceName: String
        get() = prefs.getString("device", null)?.takeIf { it.isNotBlank() } ?: defaultDeviceName()

    fun defaultDeviceName(): String {
        val maker = Build.MANUFACTURER.replaceFirstChar { it.uppercase() }
        val model = Build.MODEL
        return if (model.startsWith(maker, ignoreCase = true)) model else "$maker $model"
    }

    /** The device's own id: stays the same on every network, like the Windows and Mac ids (w-…, m-…). */
    val machineId: String
        get() {
            val raw = Settings.Secure.getString(app.contentResolver, Settings.Secure.ANDROID_ID) ?: "unknown"
            val clean = raw.filter { it.isLetterOrDigit() }.take(32).ifEmpty { "unknown" }
            val tag = hex(MessageDigest.getInstance("SHA-256").digest((clean + "/officesight").toByteArray())).take(8)
            return "a-$clean-$tag"
        }

    /** Slow on purpose (200,000 rounds): call off the main thread. */
    fun setup(password: String, employee: String, device: String, adminAddress: String, test: Boolean = false) {
        val k = Crypto.deriveKey(password)
        prefs.edit()
            .putString("key", hex(k))
            .putString("employee", employee.trim())
            .putString("device", device.trim())
            .putBoolean("test", test)
            .apply()
        if (adminAddress.isNotBlank()) {
            val hubs = File(dataDir, "hubs.txt")
            val list = Callback.cleanHubs(listOf(adminAddress) + (try { hubs.readText() } catch (e: Exception) { "" }))
            if (list.isNotEmpty()) hubs.writeText(list.joinToString("\n") + "\n")
        }
    }

    fun updateNames(employee: String, device: String) {
        prefs.edit().putString("employee", employee.trim()).putString("device", device.trim()).apply()
    }

    fun addAdminAddress(address: String): Boolean {
        server?.let { return it.addHub(address) }
        val list = Callback.cleanHubs(listOf(address))
        if (list.isEmpty()) return false
        val hubs = File(dataDir, "hubs.txt")
        val merged = Callback.cleanHubs(list + (try { hubs.readText() } catch (e: Exception) { "" }))
        hubs.writeText(merged.joinToString("\n") + "\n")
        return true
    }

    fun adminAddresses(): List<String> =
        Callback.cleanHubs(listOf(try { File(dataDir, "hubs.txt").readText() } catch (e: Exception) { "" }))

    /** Slow (200,000 rounds): call off the main thread. */
    fun checkPassword(password: String): Boolean {
        val k = key ?: return false
        return Crypto.equal(Crypto.deriveKey(password), k)
    }

    /** Turns OfficeSight off on this phone (only with the office password). */
    fun forget() {
        app.stopService(Intent(app, AgentService::class.java))
        (app.getSystemService(Context.JOB_SCHEDULER_SERVICE) as JobScheduler).cancel(WatchdogJob.ID)
        prefs.edit().clear().apply()
    }

    fun startService(ctx: Context) {
        if (!isSetUp) return
        try {
            ctx.startForegroundService(Intent(ctx, AgentService::class.java))
        } catch (_: Exception) {
            // Android refused a start from the background; the watchdog job tries again.
        }
        scheduleWatchdog(ctx)
    }

    private fun scheduleWatchdog(ctx: Context) {
        val js = ctx.getSystemService(Context.JOB_SCHEDULER_SERVICE) as JobScheduler
        if (js.getPendingJob(WatchdogJob.ID) != null) return
        js.schedule(
            JobInfo.Builder(WatchdogJob.ID, ComponentName(ctx, WatchdogJob::class.java))
                .setPeriodic(15 * 60 * 1000L)
                .setPersisted(true)
                .build()
        )
    }

    @Suppress("DEPRECATION")
    fun serviceRunning(ctx: Context): Boolean {
        val am = ctx.getSystemService(Context.ACTIVITY_SERVICE) as ActivityManager
        return am.getRunningServices(50).any { it.service.className == AgentService::class.java.name }
    }
}
