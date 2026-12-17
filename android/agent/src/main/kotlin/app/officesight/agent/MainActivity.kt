package app.officesight.agent

import android.Manifest
import android.app.AppOpsManager
import android.app.admin.DevicePolicyManager
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.os.Environment
import android.os.Handler
import android.os.Looper
import android.os.PowerManager
import android.os.Process
import android.os.SystemClock
import android.provider.Settings
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.ArrowBack
import androidx.compose.material.icons.filled.CheckCircle
import androidx.compose.material.icons.filled.Info
import androidx.compose.material.icons.filled.Settings
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.Checkbox
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Scaffold
import androidx.compose.material3.SnackbarHost
import androidx.compose.material3.SnackbarHostState
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.TopAppBar
import androidx.compose.material3.darkColorScheme
import androidx.compose.material3.lightColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.input.PasswordVisualTransformation
import androidx.compose.ui.unit.dp
import androidx.core.content.ContextCompat
import app.officesight.core.Const
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

private val Red = Color(0xFFC42B1C)
private val Green = Color(0xFF15803D)

@Composable
fun OfficeTheme(content: @Composable () -> Unit) {
    val dark = isSystemInDarkTheme()
    val scheme = if (dark) darkColorScheme(
        primary = Color(0xFFFAFAFA), onPrimary = Color(0xFF09090B), background = Color(0xFF09090B), onBackground = Color(0xFFFAFAFA),
        surface = Color(0xFF09090B), onSurface = Color(0xFFFAFAFA), surfaceVariant = Color(0xFF18181B), onSurfaceVariant = Color(0xFFA1A1AA),
        outline = Color(0xFF3F3F46), outlineVariant = Color(0xFF27272A), error = Color(0xFFF87171),
        secondaryContainer = Color(0xFF27272A), onSecondaryContainer = Color(0xFFFAFAFA),
    ) else lightColorScheme(
        primary = Color(0xFF09090B), onPrimary = Color.White, background = Color(0xFFFAFAFA), onBackground = Color(0xFF09090B),
        surface = Color(0xFFFAFAFA), onSurface = Color(0xFF09090B), surfaceVariant = Color(0xFFF4F4F5), onSurfaceVariant = Color(0xFF52525B),
        outline = Color(0xFFD4D4D8), outlineVariant = Color(0xFFE4E4E7), error = Red,
        secondaryContainer = Color(0xFFE4E4E7), onSecondaryContainer = Color(0xFF09090B),
    )
    MaterialTheme(colorScheme = scheme, content = content)
}

/** The lens logo, drawn the same way as the Windows and Mac icons. */
@Composable
fun Lens(size: Int = 40) {
    val fg = MaterialTheme.colorScheme.onPrimary
    val bg = MaterialTheme.colorScheme.primary
    Canvas(Modifier.size(size.dp)) {
        val r = this.size.minDimension / 2
        drawRoundRect(bg, cornerRadius = androidx.compose.ui.geometry.CornerRadius(r * 0.45f))
        val c = Offset(r, r)
        drawCircle(fg, r * 0.62f, c)
        drawCircle(bg, r * 0.42f, c)
        drawCircle(fg, r * 0.2f, c)
    }
}

class MainActivity : ComponentActivity() {
    private var resumes by mutableIntStateOf(0)
    /** Android stops showing its notification question after the employee says no twice; then only Settings can turn it on. */
    private var notificationsBlocked by mutableStateOf(false)
    private var notificationsAskedAt = 0L
    private val ui get() = getSharedPreferences("ui", MODE_PRIVATE)
    private val handler = Handler(Looper.getMainLooper())
    private var watching: Runnable? = null

    private val askNotifications = registerForActivityResult(ActivityResultContracts.RequestPermission()) { granted ->
        // An answer that comes back at once, without Android showing anything, means the question is blocked.
        if (!granted && Build.VERSION.SDK_INT >= 33 && SystemClock.uptimeMillis() - notificationsAskedAt < 400 &&
            !shouldShowRequestPermissionRationale(Manifest.permission.POST_NOTIFICATIONS)) notificationsBlocked = true
        resumes++
    }
    private val askStorage = registerForActivityResult(ActivityResultContracts.RequestMultiplePermissions()) { resumes++ }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        enableEdgeToEdge()
        if (BuildConfig.DEBUG && intent?.hasExtra("ci_password") == true) { ciSetup(intent); return }
        Agent.startService(this)
        setContent {
            OfficeTheme {
                Surface(Modifier.fillMaxSize(), color = MaterialTheme.colorScheme.background) {
                    val status by Agent.status.collectAsState()
                    var setUp by remember { mutableStateOf(Agent.isSetUp) }
                    var guide by remember { mutableStateOf(Agent.isSetUp && !ui.getBoolean("guide_seen", false) && permList(status.projecting).any { !it.done }) }
                    // Read again each time the app comes back from an Android question or a Settings page.
                    val perms = remember(resumes, status.projecting, notificationsBlocked) { permList(status.projecting) }
                    when {
                        !setUp -> SetupScreen(onDone = { setUp = true; Agent.startService(this); guide = true })
                        guide -> PermissionGuide(perms, onClose = { guide = false; ui.edit().putBoolean("guide_seen", true).apply() })
                        else -> HomeScreen(status, perms, onGuide = { guide = true }, appInfo = ::openAppInfo, onForgotten = { setUp = false })
                    }
                }
            }
        }
    }

    /**
     * Test builds only (never in the release app): the CI emulator test sets the phone up without tapping through the screens.
     * adb shell am start -n app.officesight.agent/.MainActivity --es ci_password P --es ci_admin 10.0.2.2:47952 --ez ci_view true
     */
    private fun ciSetup(i: Intent) {
        val app = applicationContext
        Thread {
            Agent.setup(i.getStringExtra("ci_password") ?: "", i.getStringExtra("ci_employee") ?: "CI tester", "CI emulator", i.getStringExtra("ci_admin") ?: "", test = true)
            runOnUiThread {
                Agent.startService(app)
                if (i.getBooleanExtra("ci_view", false)) startActivity(Intent(app, ProjectionActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
                finish()
            }
        }.start()
    }

    override fun onResume() {
        super.onResume()
        stopWatching()
        resumes++
        if (Agent.isSetUp && Agent.server == null) Agent.startService(this)
    }

    override fun onDestroy() { stopWatching(); super.onDestroy() }

    /** Everything the employee allows, in the order the guide asks. Android's own pop-ups come first, Settings switches last. */
    private fun permList(projecting: Boolean): List<Perm> {
        val control = Checks.control(this)
        val restricted = !control && Checks.restricted(this)
        return listOf(
            Perm("notifications", PermIcons.notifications, "Get notices from your office",
                "Shows that OfficeSight is on, and brings you messages and files from your office.",
                Checks.notifications(this), popup = Build.VERSION.SDK_INT >= 33 && !notificationsBlocked,
                hint = "Turn on Allow notifications.", switchLabel = "Allow notifications", ask = ::askNotificationsNow),
            Perm("viewing", PermIcons.viewing, "Let your office see this screen",
                "Android asks you to start sharing the screen: tap Start now. A black notice shows while your office watches full size. After the phone restarts, Android asks again.",
                projecting, popup = true, ask = { startActivity(Intent(this, ProjectionActivity::class.java)) }),
            Perm("battery", PermIcons.battery, "Keep OfficeSight running",
                "Stops Android from closing OfficeSight to save battery, so your office can always reach this phone.",
                Checks.battery(this), popup = true, ask = ::askBattery),
            Perm("lock", PermIcons.lock, "Lock protection",
                "Lets your office lock the screen, and tells them if OfficeSight is removed. Tap Activate on the next screen.",
                Checks.lock(this), popup = true, ask = ::askLock),
            Perm("files", PermIcons.files, "Files from your office",
                "Lets your office send you files and collect the ones you choose to share.",
                Checks.files(this), popup = Build.VERSION.SDK_INT < 30,
                hint = "Turn on Allow access to manage all files.", switchLabel = "Allow access to manage all files", ask = ::askFiles),
            Perm("report", PermIcons.report, "Daily work report",
                "Lets OfficeSight see which app is open, for the work report. It never reads what is inside your apps.",
                Checks.activity(this), popup = false,
                hint = "Turn on Permit usage access.", switchLabel = "Permit usage access", ask = ::askUsage),
            if (restricted) Perm("control", PermIcons.control, "Unlock help and app rules",
                "Android protects this setting for apps installed from a file. Unlock it once here, then turn it on in the next step.",
                false, popup = false, hint = "Tap ⋮ at the top right, then Allow restricted settings.", switchLabel = "Allow restricted settings",
                ask = { openUntil({ !Checks.restricted(this) }, appInfoIntent()) })
            else Perm("control", PermIcons.control, "Let your office help you",
                "Lets your office tap and type to help you, with a red notice the whole time, and keeps blocked apps closed.",
                control, popup = false, hint = "Tap OfficeSight (under Installed or Downloaded apps), then turn on Use OfficeSight.",
                switchLabel = "Use OfficeSight", ask = ::askControl),
        )
    }

    private fun askNotificationsNow() {
        if (Build.VERSION.SDK_INT >= 33 && !notificationsBlocked) {
            notificationsAskedAt = SystemClock.uptimeMillis()
            askNotifications.launch(Manifest.permission.POST_NOTIFICATIONS)
        } else openUntil({ Checks.notifications(this) }, Intent(Settings.ACTION_APP_NOTIFICATION_SETTINGS).putExtra(Settings.EXTRA_APP_PACKAGE, packageName))
    }

    @android.annotation.SuppressLint("BatteryLife")
    private fun askBattery() {
        open(Intent(Settings.ACTION_REQUEST_IGNORE_BATTERY_OPTIMIZATIONS, Uri.parse("package:$packageName")), Intent(Settings.ACTION_IGNORE_BATTERY_OPTIMIZATION_SETTINGS))
    }

    private fun askLock() {
        open(Intent(DevicePolicyManager.ACTION_ADD_DEVICE_ADMIN)
            .putExtra(DevicePolicyManager.EXTRA_DEVICE_ADMIN, ComponentName(this, AdminReceiver::class.java))
            .putExtra(DevicePolicyManager.EXTRA_ADD_EXPLANATION, getString(R.string.device_admin_description)))
    }

    private fun askFiles() {
        if (Build.VERSION.SDK_INT >= 30) openUntil({ Checks.files(this) },
            Intent(Settings.ACTION_MANAGE_APP_ALL_FILES_ACCESS_PERMISSION, Uri.parse("package:$packageName")), Intent(Settings.ACTION_MANAGE_ALL_FILES_ACCESS_PERMISSION))
        else askStorage.launch(arrayOf(Manifest.permission.READ_EXTERNAL_STORAGE, Manifest.permission.WRITE_EXTERNAL_STORAGE))
    }

    private fun askUsage() {
        openUntil({ Checks.activity(this) }, Intent(Settings.ACTION_USAGE_ACCESS_SETTINGS, Uri.parse("package:$packageName")), Intent(Settings.ACTION_USAGE_ACCESS_SETTINGS))
    }

    private fun askControl() {
        // OfficeSight's own page in Accessibility where Android allows it, otherwise the Accessibility list.
        openUntil({ Checks.control(this) },
            Intent("android.settings.ACCESSIBILITY_DETAILS_SETTINGS").putExtra(Intent.EXTRA_COMPONENT_NAME, ComponentName(this, ControlService::class.java).flattenToString()),
            Intent(Settings.ACTION_ACCESSIBILITY_SETTINGS))
    }

    private fun appInfoIntent() = Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, Uri.parse("package:$packageName"))
    private fun openAppInfo() { open(appInfoIntent()) }

    /** Opens a Settings page, then brings OfficeSight back by itself as soon as [granted] is true (gives up after 3 minutes). */
    private fun openUntil(granted: () -> Boolean, vararg intents: Intent) {
        stopWatching()
        if (!open(*intents)) return
        val until = SystemClock.uptimeMillis() + 180_000
        val check = object : Runnable {
            override fun run() {
                if (granted()) { watching = null; comeBack(); return }
                if (SystemClock.uptimeMillis() < until) handler.postDelayed(this, 500) else watching = null
            }
        }
        watching = check
        handler.postDelayed(check, 800)
    }

    private fun stopWatching() { watching?.let(handler::removeCallbacks); watching = null }

    /** Closes the Settings page (it sits on top of OfficeSight in the same task) and shows OfficeSight again. */
    private fun comeBack() {
        try { startActivity(Intent(this, MainActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_CLEAR_TOP or Intent.FLAG_ACTIVITY_SINGLE_TOP)) }
        catch (_: Exception) {}
    }

    private fun open(vararg intents: Intent): Boolean {
        for (i in intents) {
            try { startActivity(i); return true } catch (_: Exception) {}
        }
        return false
    }
}

// ---------- checks ----------

object Checks {
    fun notifications(ctx: Context) = androidx.core.app.NotificationManagerCompat.from(ctx).areNotificationsEnabled()
    fun control(ctx: Context): Boolean {
        if (Agent.control != null) return true
        val list = Settings.Secure.getString(ctx.contentResolver, Settings.Secure.ENABLED_ACCESSIBILITY_SERVICES) ?: return false
        return list.split(':').any { it.equals("${ctx.packageName}/${ControlService::class.java.name}", true) || it.equals("${ctx.packageName}/.ControlService", true) }
    }
    fun files(ctx: Context): Boolean = if (Build.VERSION.SDK_INT >= 30) Environment.isExternalStorageManager()
        else ContextCompat.checkSelfPermission(ctx, Manifest.permission.WRITE_EXTERNAL_STORAGE) == PackageManager.PERMISSION_GRANTED
    fun activity(ctx: Context): Boolean {
        val ops = ctx.getSystemService(Context.APP_OPS_SERVICE) as AppOpsManager
        @Suppress("DEPRECATION")
        val mode = if (Build.VERSION.SDK_INT >= 29) ops.unsafeCheckOpNoThrow(AppOpsManager.OPSTR_GET_USAGE_STATS, Process.myUid(), ctx.packageName)
            else ops.checkOpNoThrow(AppOpsManager.OPSTR_GET_USAGE_STATS, Process.myUid(), ctx.packageName)
        return mode == AppOpsManager.MODE_ALLOWED
    }
    /** Android 13+ keeps Accessibility locked for apps installed from a file until "Allow restricted settings" is tapped in App info. */
    fun restricted(ctx: Context): Boolean {
        if (Build.VERSION.SDK_INT < 33) return false
        return try {
            val ops = ctx.getSystemService(Context.APP_OPS_SERVICE) as AppOpsManager
            ops.unsafeCheckOpNoThrow("android:access_restricted_settings", Process.myUid(), ctx.packageName) == AppOpsManager.MODE_ERRORED
        } catch (_: Exception) { false }   // not readable on this phone: the home screen still offers the App info button
    }
    fun lock(ctx: Context) = (ctx.getSystemService(Context.DEVICE_POLICY_SERVICE) as DevicePolicyManager).isAdminActive(ComponentName(ctx, AdminReceiver::class.java))
    fun battery(ctx: Context) = (ctx.getSystemService(Context.POWER_SERVICE) as PowerManager).isIgnoringBatteryOptimizations(ctx.packageName)
}

// ---------- first start ----------

@Composable
fun SetupScreen(onDone: () -> Unit) {
    val scope = rememberCoroutineScope()
    var password by remember { mutableStateOf("") }
    var employee by remember { mutableStateOf("") }
    var device by remember { mutableStateOf(Agent.defaultDeviceName()) }
    var admin by remember { mutableStateOf("") }
    var agreed by remember { mutableStateOf(false) }
    var busy by remember { mutableStateOf(false) }
    var tried by remember { mutableStateOf(false) }
    val passwordError = tried && password.length < 8
    val nameError = tried && employee.isBlank()

    Column(
        Modifier.fillMaxSize().verticalScroll(rememberScrollState()).imePadding().padding(PaddingValues(24.dp, 56.dp, 24.dp, 32.dp)),
        verticalArrangement = Arrangement.spacedBy(16.dp),
    ) {
        Lens(48)
        Text("Set up OfficeSight", style = MaterialTheme.typography.headlineMedium, fontWeight = FontWeight.SemiBold, modifier = Modifier.semantics { heading() })
        Text("This phone belongs to your office. OfficeSight lets the office see the screen when needed, help you, send files and messages, and keep work apps and websites in order.",
            style = MaterialTheme.typography.bodyLarge, color = MaterialTheme.colorScheme.onSurfaceVariant)

        NoticeCard()

        OutlinedTextField(employee, { employee = it }, label = { Text("Employee name") }, singleLine = true, isError = nameError,
            supportingText = { Text(if (nameError) "Enter the name of the person who uses this phone." else "Shown to your office with this phone.") },
            keyboardOptions = KeyboardOptions(imeAction = ImeAction.Next), modifier = Modifier.fillMaxWidth())
        OutlinedTextField(device, { device = it }, label = { Text("Phone name") }, singleLine = true,
            supportingText = { Text("For example: Reception phone") },
            keyboardOptions = KeyboardOptions(imeAction = ImeAction.Next), modifier = Modifier.fillMaxWidth())
        OutlinedTextField(password, { password = it }, label = { Text("Office password") }, singleLine = true, isError = passwordError,
            visualTransformation = PasswordVisualTransformation(),
            supportingText = { Text(if (passwordError) "Enter the office password from the admin app (at least 8 characters)." else "The same password as in the OfficeSight admin app.") },
            keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Password, imeAction = ImeAction.Next), modifier = Modifier.fillMaxWidth())
        OutlinedTextField(admin, { admin = it }, label = { Text("Admin computer address (optional)") }, singleLine = true,
            supportingText = { Text("Only if the phone is on a different Wi-Fi from the admin computer. Like 192.168.1.20") },
            keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Uri, imeAction = ImeAction.Done), modifier = Modifier.fillMaxWidth())

        Row(verticalAlignment = Alignment.CenterVertically, modifier = Modifier.fillMaxWidth()) {
            Checkbox(agreed, { agreed = it })
            Text("I have read what my office can see and do on this phone.", style = MaterialTheme.typography.bodyMedium)
        }

        Button(
            onClick = {
                tried = true
                if (password.length < 8 || employee.isBlank() || !agreed || busy) return@Button
                busy = true
                scope.launch {
                    withContext(Dispatchers.Default) { Agent.setup(password, employee, device, admin) }
                    busy = false
                    onDone()
                }
            },
            enabled = agreed && !busy,
            modifier = Modifier.fillMaxWidth().height(52.dp),
        ) {
            if (busy) { CircularProgressIndicator(Modifier.size(20.dp), strokeWidth = 2.dp, color = MaterialTheme.colorScheme.onPrimary); Spacer(Modifier.width(12.dp)); Text("Setting up…") }
            else Text("Start OfficeSight")
        }
    }
}

@Composable
fun NoticeCard() {
    Surface(shape = RoundedCornerShape(16.dp), color = MaterialTheme.colorScheme.surfaceVariant, modifier = Modifier.fillMaxWidth()) {
        Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
            Text("What your office can see and do", fontWeight = FontWeight.SemiBold)
            Bullet("See a small preview of this screen, and watch it full size, after you allow screen viewing. A black notice shows while they watch full size.")
            Bullet("Tap and type to help you. A red notice shows the whole time.")
            Bullet("Which app is open and for how long, the website in the browser, and a screenshot every few minutes while the screen is on.")
            Bullet("Send you files and messages, collect files you share, lock the screen, block apps and websites.")
            Text("OfficeSight never reads passwords, messages or what you type. The \"OfficeSight is on\" notification is always shown.",
                style = MaterialTheme.typography.bodyMedium, color = MaterialTheme.colorScheme.onSurfaceVariant)
        }
    }
}

@Composable
private fun Bullet(text: String) {
    Row {
        Text("•", modifier = Modifier.width(16.dp))
        Text(text, style = MaterialTheme.typography.bodyMedium)
    }
}

// ---------- home ----------

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun HomeScreen(status: AgentStatus, perms: List<Perm>, onGuide: () -> Unit, appInfo: () -> Unit, onForgotten: () -> Unit) {
    var page by remember { mutableStateOf("home") }
    val snack = remember { SnackbarHostState() }
    val scope = rememberCoroutineScope()

    Scaffold(
        topBar = {
            TopAppBar(
                title = { Text(if (page == "home") "OfficeSight" else "Settings") },
                navigationIcon = {
                    if (page != "home") IconButton(onClick = { page = "home" }) { Icon(Icons.Filled.ArrowBack, "Back") }
                    else Box(Modifier.padding(start = 12.dp, end = 4.dp)) { Lens(32) }
                },
                actions = {
                    if (page == "home") IconButton(onClick = { page = "settings" }) { Icon(Icons.Filled.Settings, "Settings") }
                },
            )
        },
        snackbarHost = { SnackbarHost(snack) },
    ) { pad ->
        if (page == "settings") {
            SettingsScreen(Modifier.padding(pad), onForgotten = onForgotten, show = { scope.launch { snack.showSnackbar(it) } })
            return@Scaffold
        }
        val missing = perms.count { !it.done }
        val control = perms.first { it.id == "control" }
        Column(Modifier.padding(pad).fillMaxSize().verticalScroll(rememberScrollState()).padding(horizontal = 20.dp, vertical = 8.dp), verticalArrangement = Arrangement.spacedBy(16.dp)) {
            StatusCard(status, missing)
            if (missing > 0) Button(onClick = onGuide, modifier = Modifier.fillMaxWidth().height(48.dp)) { Text("Finish setup") }
            Text("Setup", style = MaterialTheme.typography.titleMedium, fontWeight = FontWeight.SemiBold, modifier = Modifier.semantics { heading() })
            Surface(shape = RoundedCornerShape(16.dp), border = BorderStroke(1.dp, MaterialTheme.colorScheme.outlineVariant), color = MaterialTheme.colorScheme.surface) {
                Column {
                    perms.forEachIndexed { i, p ->
                        if (i > 0) HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant)
                        StepRow(p)
                    }
                }
            }
            // Only when the phone does not say whether Accessibility is locked (the guide handles it when it does).
            if (!control.done && control.title != "Unlock help and app rules" && Build.VERSION.SDK_INT >= 33) {
                OutlinedButton(onClick = appInfo, modifier = Modifier.fillMaxWidth()) { Text("Android says the setting is restricted?") }
                Text("Open App info → ⋮ (top right) → Allow restricted settings, then turn on Let your office help you again.",
                    style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
            }
            AskCard(show = { scope.launch { snack.showSnackbar(it) } })
            Text("Files your office sends are in Download/OfficeSight/${Const.FROM_ADMIN}. To send a file to your office, use Share → Send to my office, or put it in Download/OfficeSight/${Const.OUTBOX}.",
                style = MaterialTheme.typography.bodyMedium, color = MaterialTheme.colorScheme.onSurfaceVariant)
            Spacer(Modifier.height(24.dp))
        }
    }
}

@Composable
private fun StepRow(p: Perm) {
    Row(Modifier.fillMaxWidth().padding(16.dp), verticalAlignment = Alignment.CenterVertically) {
        Icon(if (p.done) Icons.Filled.CheckCircle else p.icon, null,
            tint = if (p.done) Green else MaterialTheme.colorScheme.onSurfaceVariant, modifier = Modifier.size(22.dp))
        Spacer(Modifier.width(14.dp))
        Column(Modifier.weight(1f)) {
            Text(p.title, fontWeight = FontWeight.Medium)
            Text(if (p.done) "On" else p.why, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
        }
        if (!p.done) {
            Spacer(Modifier.width(8.dp))
            Button(onClick = p.ask, contentPadding = PaddingValues(horizontal = 16.dp)) { Text(if (p.popup) "Allow" else "Turn on") }
        }
    }
}

@Composable
private fun StatusCard(s: AgentStatus, missing: Int) {
    val (color, title, text) = when {
        s.mode == "control" -> Triple(Red, "Your office is controlling this phone", "They can tap and type. The red notice stays on screen until they stop.")
        s.mode == "view" -> Triple(MaterialTheme.colorScheme.onSurface, "Your office is viewing this screen", "The black notice stays on screen until they stop.")
        s.locked -> Triple(MaterialTheme.colorScheme.onSurface, "Locked by your office", "Speak to your manager to unlock this phone.")
        !s.running -> Triple(Red, "OfficeSight is starting", "If this stays, open Settings and check Keep running.")
        missing > 0 -> Triple(MaterialTheme.colorScheme.onSurface, "Almost ready", "$missing ${if (missing == 1) "step is" else "steps are"} left below.")
        else -> Triple(Green, "OfficeSight is on", if (s.admins > 0) "Connected to your office." else "Ready. Your office can connect at any time.")
    }
    Surface(shape = RoundedCornerShape(20.dp), color = MaterialTheme.colorScheme.surfaceVariant, modifier = Modifier.fillMaxWidth()) {
        Row(Modifier.padding(20.dp), verticalAlignment = Alignment.CenterVertically) {
            Box(Modifier.size(12.dp).background(color, CircleShape))
            Spacer(Modifier.width(14.dp))
            Column {
                Text(title, style = MaterialTheme.typography.titleMedium, fontWeight = FontWeight.SemiBold)
                Text(text, style = MaterialTheme.typography.bodyMedium, color = MaterialTheme.colorScheme.onSurfaceVariant)
            }
        }
    }
}

@Composable
private fun AskCard(show: (String) -> Unit) {
    var text by remember { mutableStateOf("") }
    Surface(shape = RoundedCornerShape(16.dp), border = BorderStroke(1.dp, MaterialTheme.colorScheme.outlineVariant), color = MaterialTheme.colorScheme.surface) {
        Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
            Text("Ask your office", style = MaterialTheme.typography.titleMedium, fontWeight = FontWeight.SemiBold)
            OutlinedTextField(text, { text = it }, label = { Text("Message") }, minLines = 2, modifier = Modifier.fillMaxWidth())
            Row(horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                Button(onClick = {
                    val s = Agent.server
                    if (s == null) { show("OfficeSight is still starting. Try again in a moment."); return@Button }
                    s.addInbox(text.ifBlank { "Please help me with my phone." }, true)
                    text = ""
                    show("Help request sent. Your office will see it in the admin app.")
                }) { Text("Ask for help") }
                OutlinedButton(onClick = {
                    val s = Agent.server
                    if (text.isBlank()) { show("Write a message first."); return@OutlinedButton }
                    if (s == null) { show("OfficeSight is still starting. Try again in a moment."); return@OutlinedButton }
                    s.addInbox(text, false)
                    text = ""
                    show("Message sent.")
                }) { Text("Send message") }
            }
        }
    }
}

// ---------- settings ----------

@Composable
fun SettingsScreen(modifier: Modifier, onForgotten: () -> Unit, show: (String) -> Unit) {
    val scope = rememberCoroutineScope()
    var employee by remember { mutableStateOf(Agent.employee) }
    var device by remember { mutableStateOf(Agent.deviceName) }
    var admin by remember { mutableStateOf("") }
    var admins by remember { mutableStateOf(Agent.adminAddresses()) }
    var confirmOff by remember { mutableStateOf(false) }

    Column(modifier.fillMaxSize().verticalScroll(rememberScrollState()).padding(20.dp), verticalArrangement = Arrangement.spacedBy(16.dp)) {
        Text("Names", style = MaterialTheme.typography.titleMedium, fontWeight = FontWeight.SemiBold)
        OutlinedTextField(employee, { employee = it }, label = { Text("Employee name") }, singleLine = true, modifier = Modifier.fillMaxWidth())
        OutlinedTextField(device, { device = it }, label = { Text("Phone name") }, singleLine = true, modifier = Modifier.fillMaxWidth())
        Button(onClick = {
            if (employee.isBlank()) { show("Enter the employee name."); return@Button }
            Agent.updateNames(employee, device); show("Saved. Your office sees the new names next time it looks.")
        }) { Text("Save names") }

        HorizontalDivider()
        Text("Admin computers on another network", style = MaterialTheme.typography.titleMedium, fontWeight = FontWeight.SemiBold)
        Text(if (admins.isEmpty()) "None. On the same Wi-Fi, the admin app finds this phone by itself." else admins.joinToString("\n"),
            color = MaterialTheme.colorScheme.onSurfaceVariant)
        OutlinedTextField(admin, { admin = it }, label = { Text("Address, like 192.168.1.20") }, singleLine = true,
            keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Uri), modifier = Modifier.fillMaxWidth())
        OutlinedButton(onClick = {
            if (Agent.addAdminAddress(admin)) { admin = ""; admins = Agent.adminAddresses(); show("Added. The phone connects to it in a few seconds.") }
            else show("That doesn't look like an address. Use the one shown in the admin app.")
        }) { Text("Add admin computer") }

        HorizontalDivider()
        Text("About", style = MaterialTheme.typography.titleMedium, fontWeight = FontWeight.SemiBold)
        NoticeCard()
        Row(verticalAlignment = Alignment.CenterVertically) {
            Icon(Icons.Filled.Info, null, tint = MaterialTheme.colorScheme.onSurfaceVariant, modifier = Modifier.size(18.dp))
            Spacer(Modifier.width(8.dp))
            Text("OfficeSight ${Const.VERSION} · ${Agent.machineId.takeLast(8)}", style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
        }

        HorizontalDivider()
        TextButton(onClick = { confirmOff = true }, colors = ButtonDefaults.textButtonColors(contentColor = MaterialTheme.colorScheme.error)) {
            Text("Turn off OfficeSight on this phone")
        }
    }

    if (confirmOff) {
        var pw by remember { mutableStateOf("") }
        var busy by remember { mutableStateOf(false) }
        var wrong by remember { mutableStateOf(false) }
        AlertDialog(
            onDismissRequest = { if (!busy) confirmOff = false },
            title = { Text("Turn off OfficeSight?") },
            text = {
                Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    Text("Your office can no longer reach this phone. Enter the office password to confirm.")
                    OutlinedTextField(pw, { pw = it; wrong = false }, label = { Text("Office password") }, singleLine = true, isError = wrong,
                        supportingText = { if (wrong) Text("That's not the office password.") },
                        visualTransformation = PasswordVisualTransformation(), modifier = Modifier.fillMaxWidth())
                }
            },
            confirmButton = {
                TextButton(enabled = !busy && pw.isNotEmpty(), onClick = {
                    busy = true
                    scope.launch {
                        val ok = withContext(Dispatchers.Default) { Agent.checkPassword(pw) }
                        busy = false
                        if (!ok) { wrong = true; return@launch }
                        Agent.server?.addAlert("tamper", "OfficeSight was turned off on this phone with the office password")
                        kotlinx.coroutines.delay(1500)   // let a connected admin see the alert
                        Agent.forget()
                        confirmOff = false
                        onForgotten()
                    }
                }, colors = ButtonDefaults.textButtonColors(contentColor = MaterialTheme.colorScheme.error)) { Text(if (busy) "Checking…" else "Turn off") }
            },
            dismissButton = { TextButton(enabled = !busy, onClick = { confirmOff = false }) { Text("Keep on") } },
        )
    }
}
