package app.officesight.agent

import android.app.Activity
import android.app.admin.DeviceAdminReceiver
import android.app.job.JobParameters
import android.app.job.JobService
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.media.projection.MediaProjectionConfig
import android.media.projection.MediaProjectionManager
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.provider.OpenableColumns
import android.widget.Toast
import app.officesight.core.FileAccess
import java.io.File

/** Shows Android's own "Start now" question for screen viewing, then hands the answer to the service. */
class ProjectionActivity : Activity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        if (Agent.capturer != null || !Agent.isSetUp) { finish(); return }
        val mpm = getSystemService(Context.MEDIA_PROJECTION_SERVICE) as MediaProjectionManager
        // Whole screen only (Android 14 would otherwise also offer a single app).
        val intent = if (Build.VERSION.SDK_INT >= 34) mpm.createScreenCaptureIntent(MediaProjectionConfig.createConfigForDefaultDisplay()) else mpm.createScreenCaptureIntent()
        @Suppress("DEPRECATION")
        startActivityForResult(intent, 1)
    }

    @Deprecated("Deprecated in Java")
    override fun onActivityResult(requestCode: Int, resultCode: Int, data: Intent?) {
        @Suppress("DEPRECATION")
        super.onActivityResult(requestCode, resultCode, data)
        if (resultCode == RESULT_OK && data != null) {
            Notices.clearAttention(this)
            startForegroundService(Intent(this, AgentService::class.java).setAction(AgentService.ACTION_PROJECTION).putExtra("code", resultCode).putExtra("data", data))
        } else {
            Agent.server?.store?.audit("Screen viewing was not allowed")
        }
        finish()
    }
}

/** "Share → Send to my office": copies the files into Download/OfficeSight/Send to Admin for the admin to collect. */
class ShareActivity : Activity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        if (!Agent.isSetUp) { Toast.makeText(this, "Set up OfficeSight first.", Toast.LENGTH_LONG).show(); finish(); return }
        val uris = ArrayList<Uri>()
        @Suppress("DEPRECATION")
        when (intent?.action) {
            Intent.ACTION_SEND -> (intent.getParcelableExtra<Uri>(Intent.EXTRA_STREAM))?.let { uris.add(it) }
            Intent.ACTION_SEND_MULTIPLE -> intent.getParcelableArrayListExtra<Uri>(Intent.EXTRA_STREAM)?.let { uris.addAll(it) }
        }
        val text = intent?.getStringExtra(Intent.EXTRA_TEXT)
        if (uris.isEmpty() && text.isNullOrBlank()) { finish(); return }
        val app = applicationContext
        Thread {
            val n = try { copyToOutbox(app, uris, text) } catch (e: Exception) { -1 }
            runOnUiThread {
                Toast.makeText(app, if (n > 0) "Sent to your office ($n). Your admin will collect it." else "Couldn't send that. Turn on Files in OfficeSight.", Toast.LENGTH_LONG).show()
                finish()
            }
        }.start()
    }

    companion object {
        fun copyToOutbox(ctx: Context, uris: List<Uri>, text: String?): Int {
            val outbox = File(AndroidPlatform(ctx).folders().outbox)
            var n = 0
            for (u in uris) {
                // Only files another app hands over (content://). A file:// link, or one pointing into this app's own
                // storage, would make OfficeSight read with its own permissions: its key and settings, for example.
                if (!isSafeToCopy(ctx, u)) continue
                var name = "file"
                ctx.contentResolver.query(u, arrayOf(OpenableColumns.DISPLAY_NAME), null, null, null)?.use { c ->
                    if (c.moveToFirst()) c.getString(0)?.let { name = it }
                }
                name = name.replace('/', '_').replace('\\', '_').trim().ifBlank { "file" }
                if (name == "." || name == "..") name = "file"
                val dest = FileAccess.unique(File(outbox, name))
                ctx.contentResolver.openInputStream(u)?.use { input -> dest.outputStream().use { input.copyTo(it) } } ?: continue
                n++
            }
            if (uris.isEmpty() && !text.isNullOrBlank()) {
                FileAccess.unique(File(outbox, "Note.txt")).writeText(text)
                n++
            }
            return n
        }

        fun isSafeToCopy(ctx: Context, u: Uri): Boolean {
            if (u.scheme != "content") return false
            val authority = u.authority ?: return false
            return !authority.startsWith(ctx.packageName)
        }
    }
}

/** Starts OfficeSight after the phone restarts or the app is updated. */
class BootReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
        Agent.startService(context)
    }
}

/** Every 15 minutes: starts OfficeSight again if Android stopped it. */
class WatchdogJob : JobService() {
    override fun onStartJob(params: JobParameters?): Boolean {
        if (Agent.isSetUp && Agent.server == null) {
            Agent.startService(this)
            Agent.server?.addAlert("tamper", "OfficeSight was stopped on this phone and has been started again")
        }
        return false
    }

    override fun onStopJob(params: JobParameters?): Boolean = true

    companion object { const val ID = 4781 }
}

/** Lock protection: lets the office lock the screen, and asks before OfficeSight can be removed. */
class AdminReceiver : DeviceAdminReceiver() {
    override fun onDisableRequested(context: Context, intent: Intent): CharSequence =
        "Your office uses this to lock the screen when asked and to know if OfficeSight is removed. Your office will be told if you turn it off."

    override fun onDisabled(context: Context, intent: Intent) {
        Agent.server?.addAlert("tamper", "Lock protection was turned off on this phone")
    }
}
