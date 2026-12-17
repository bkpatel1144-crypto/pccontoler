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
import android.os.PowerManager
import android.os.Process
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
import androidx.compose.material.icons.filled.Warning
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
    private var askedNotifications = false

    private val askNotifications = registerForActivityResult(ActivityResultContracts.RequestPermission()) { resumes++ }
    private val askStorage = registerForActivityResult(ActivityResultContracts.RequestMultiplePermissions()) { resumes++ }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        enableEdgeToEdge()
        if (BuildConfig.DEBUG && intent?.hasExtra("ci_password") == true) { ciSetup(intent); return }
        Agent.startService(this)
        setContent {
            OfficeTheme {
                Surface(Modifier.fillMaxSize(), color = MaterialTheme.colorScheme.background) {
                    var setUp by remember { mutableStateOf(Agent.isSetUp) }
                    if (!setUp) SetupScreen(onDone = { setUp = true; Agent.startService(this); askNotificationsIfNeeded() })
                    else HomeScreen(resumes, actions, onForgotten = { setUp = false })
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
        resumes++
        if (Agent.isSetUp && Agent.server == null) Agent.startService(this)
    }

    private fun askNotificationsIfNeeded() {
        if (Build.VERSION.SDK_INT >= 33 && ContextCompat.checkSelfPermission(this, Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED) {
            askedNotifications = true
            askNotifications.launch(Manifest.permission.POST_NOTIFICATIONS)
        }
    }

    /** What each "Turn on" button opens. */
    private val actions = object : SetupActions {
        override fun notifications() {
            // Ask once in the app; after that Android only lets the employee turn it on in Settings.
            if (Build.VERSION.SDK_INT >= 33 && !askedNotifications &&
                ContextCompat.checkSelfPermission(this@MainActivity, Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED
            ) { askedNotifications = true; askNotifications.launch(Manifest.permission.POST_NOTIFICATIONS) }
            else open(Intent(Settings.ACTION_APP_NOTIFICATION_SETTINGS).putExtra(Settings.EXTRA_APP_PACKAGE, packageName))
        }
        override fun viewing() { startActivity(Intent(this@MainActivity, ProjectionActivity::class.java)) }
        override fun control() { open(Intent(Settings.ACTION_ACCESSIBILITY_SETTINGS)) }
        override fun appInfo() { open(Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, Uri.parse("package:$packageName"))) }
        override fun files() {
            if (Build.VERSION.SDK_INT >= 30) {
                open(Intent(Settings.ACTION_MANAGE_APP_ALL_FILES_ACCESS_PERMISSION, Uri.parse("package:$packageName")), Intent(Settings.ACTION_MANAGE_ALL_FILES_ACCESS_PERMISSION))
            } else askStorage.launch(arrayOf(Manifest.permission.READ_EXTERNAL_STORAGE, Manifest.permission.WRITE_EXTERNAL_STORAGE))
        }
        override fun activity() { open(Intent(Settings.ACTION_USAGE_ACCESS_SETTINGS, Uri.parse("package:$packageName")), Intent(Settings.ACTION_USAGE_ACCESS_SETTINGS)) }
        override fun lock() {
            open(Intent(DevicePolicyManager.ACTION_ADD_DEVICE_ADMIN)
                .putExtra(DevicePolicyManager.EXTRA_DEVICE_ADMIN, ComponentName(this@MainActivity, AdminReceiver::class.java))
                .putExtra(DevicePolicyManager.EXTRA_ADD_EXPLANATION, getString(R.string.device_admin_description)))
        }
        @android.annotation.SuppressLint("BatteryLife")
        override fun battery() {
            open(Intent(Settings.ACTION_REQUEST_IGNORE_BATTERY_OPTIMIZATIONS, Uri.parse("package:$packageName")), Intent(Settings.ACTION_IGNORE_BATTERY_OPTIMIZATION_SETTINGS))
        }
    }

    private fun open(vararg intents: Intent) {
        for (i in intents) {
            try { startActivity(i); return } catch (_: Exception) {}
        }
    }
}

interface SetupActions {
    fun notifications(); fun viewing(); fun control(); fun appInfo(); fun files(); fun activity(); fun lock(); fun battery()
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
fun HomeScreen(resumes: Int, actions: SetupActions, onForgotten: () -> Unit) {
    val ctx = androidx.compose.ui.platform.LocalContext.current
    val status by Agent.status.collectAsState()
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
        // Read again each time the app comes back from Android's settings.
        val checks = remember(resumes, status) {
            listOf(
                Step("Notifications", "Shows the \"OfficeSight is on\" notice, messages and files from your office.", Checks.notifications(ctx), actions::notifications),
                Step("Screen viewing", "Lets your office see this screen. Android asks again after every restart: tap Start now.", status.projecting, actions::viewing, "Allow"),
                Step("Help and app rules", "In Accessibility, open Installed apps (or Downloaded apps) → OfficeSight → turn on. If Android says the setting is restricted, tap Fix below.", Checks.control(ctx), actions::control),
                Step("Files", "Lets your office send you files and collect the ones you share.", Checks.files(ctx), actions::files),
                Step("Work report", "Lets OfficeSight see which app is open, for the daily work report.", Checks.activity(ctx), actions::activity),
                Step("Lock protection", "Lets your office lock the screen, and tells them if OfficeSight is removed.", Checks.lock(ctx), actions::lock),
                Step("Keep running", "Stops Android from closing OfficeSight to save battery.", Checks.battery(ctx), actions::battery),
            )
        }
        val missing = checks.count { !it.done }
        Column(Modifier.padding(pad).fillMaxSize().verticalScroll(rememberScrollState()).padding(horizontal = 20.dp, vertical = 8.dp), verticalArrangement = Arrangement.spacedBy(16.dp)) {
            StatusCard(status, missing)
            Text("Setup", style = MaterialTheme.typography.titleMedium, fontWeight = FontWeight.SemiBold, modifier = Modifier.semantics { heading() })
            Surface(shape = RoundedCornerShape(16.dp), border = BorderStroke(1.dp, MaterialTheme.colorScheme.outlineVariant), color = MaterialTheme.colorScheme.surface) {
                Column {
                    checks.forEachIndexed { i, s ->
                        if (i > 0) HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant)
                        StepRow(s)
                    }
                }
            }
            if (!checks[2].done) {
                OutlinedButton(onClick = actions::appInfo, modifier = Modifier.fillMaxWidth()) { Text("Fix: allow restricted settings") }
                Text("On Android 13 and newer: App info → ⋮ (top right) → Allow restricted settings, then turn on Help and app rules again.",
                    style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
            }
            AskCard(show = { scope.launch { snack.showSnackbar(it) } })
            Text("Files your office sends are in Download/OfficeSight/${Const.FROM_ADMIN}. To send a file to your office, use Share → Send to my office, or put it in Download/OfficeSight/${Const.OUTBOX}.",
                style = MaterialTheme.typography.bodyMedium, color = MaterialTheme.colorScheme.onSurfaceVariant)
            Spacer(Modifier.height(24.dp))
        }
    }
}

class Step(val title: String, val text: String, val done: Boolean, val action: () -> Unit, val button: String = "Turn on")

@Composable
private fun StepRow(s: Step) {
    Row(Modifier.fillMaxWidth().padding(16.dp), verticalAlignment = Alignment.CenterVertically) {
        Icon(if (s.done) Icons.Filled.CheckCircle else Icons.Filled.Warning, null,
            tint = if (s.done) Green else MaterialTheme.colorScheme.onSurfaceVariant, modifier = Modifier.size(22.dp))
        Spacer(Modifier.width(14.dp))
        Column(Modifier.weight(1f)) {
            Text(s.title, fontWeight = FontWeight.Medium)
            Text(if (s.done) "On" else s.text, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
        }
        if (!s.done) {
            Spacer(Modifier.width(8.dp))
            Button(onClick = s.action, contentPadding = PaddingValues(horizontal = 16.dp)) { Text(s.button) }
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
