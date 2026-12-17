package app.officesight.admin

import android.Manifest
import android.content.Intent
import android.content.pm.PackageManager
import android.os.Build
import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.compose.BackHandler
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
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
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Add
import androidx.compose.material.icons.filled.ArrowBack
import androidx.compose.material.icons.filled.Notifications
import androidx.compose.material.icons.filled.Refresh
import androidx.compose.material.icons.filled.Settings
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Badge
import androidx.compose.material3.BadgedBox
import androidx.compose.material3.Button
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.FilterChip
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
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.TopAppBar
import androidx.compose.material3.darkColorScheme
import androidx.compose.material3.lightColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.input.PasswordVisualTransformation
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.core.content.ContextCompat
import app.officesight.core.LocalNet
import app.officesight.core.Msg
import app.officesight.core.Policy
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

val Red = Color(0xFFC42B1C)
val Green = Color(0xFF15803D)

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

@Composable
fun Lens(size: Int = 40) {
    val fg = MaterialTheme.colorScheme.onPrimary
    val bg = MaterialTheme.colorScheme.primary
    Canvas(Modifier.size(size.dp)) {
        val r = this.size.minDimension / 2
        drawRoundRect(bg, cornerRadius = CornerRadius(r * 0.45f))
        val c = Offset(r, r)
        drawCircle(fg, r * 0.62f, c)
        drawCircle(bg, r * 0.42f, c)
        drawCircle(fg, r * 0.2f, c)
    }
}

/** Where the app is: a small stack, so Back goes to the previous page. */
sealed class Page {
    data object Devices : Page()
    data object Notes : Page()
    data object Settings : Page()
    data object Rules : Page()
    data class Device(val id: String) : Page()
    data class Live(val id: String) : Page()
    data class Files(val id: String) : Page()
    data class Report(val id: String) : Page()
    data class Shots(val id: String) : Page()
    data class Info(val id: String) : Page()
}

class AdminActivity : ComponentActivity() {
    private val askNotifications = registerForActivityResult(ActivityResultContracts.RequestPermission()) {}
    private var stack by mutableStateOf(listOf<Page>(Page.Devices))

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        enableEdgeToEdge()
        if (intent?.getStringExtra("page") == "notes") stack = listOf(Page.Devices, Page.Notes)
        if (BuildConfig.DEBUG && intent?.hasExtra("ci_password") == true) ciSetup(intent)
        setContent {
            OfficeTheme {
                Surface(Modifier.fillMaxSize(), color = MaterialTheme.colorScheme.background) {
                    var setUp by remember { mutableStateOf(Admin.isSetUp) }
                    if (!setUp) PasswordScreen(first = true, onDone = { setUp = true; start() })
                    else {
                        BackHandler(stack.size > 1) { stack = stack.dropLast(1) }
                        Pages(stack.last(), go = { stack = stack + it }, back = { if (stack.size > 1) stack = stack.dropLast(1) })
                    }
                }
            }
        }
        if (Admin.isSetUp) start()
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        if (intent.getStringExtra("page") == "notes" && stack.last() != Page.Notes) stack = stack + Page.Notes
    }

    /**
     * Debug builds only: the emulator test (android/ci/e2e.sh) sets the password, adds a device by address, waits for it,
     * fetches one picture through the app's own connection and opens the live screen, logging each step as "OfficeSightCI".
     */
    private fun ciSetup(i: Intent) {
        val log = { t: String -> android.util.Log.i("OfficeSightCI", t) }
        Admin.setPassword(i.getStringExtra("ci_password") ?: return)
        i.getStringExtra("ci_add")?.let { log("admin add ${it}: ${Admin.addByAddress(it)}") }
        Thread {
            val until = System.currentTimeMillis() + 60_000
            var d: DeviceState? = null
            while (d == null && System.currentTimeMillis() < until) {
                d = Admin.devices.value.firstOrNull { it.online && Admin.client(it.id) != null }
                if (d == null) Thread.sleep(500)
            }
            if (d == null) { log("admin FAIL: no device online: ${Admin.devices.value.map { it.pc.host + " " + it.error }}"); return@Thread }
            log("admin online: ${d.pc.machine} platform=${d.pc.platform} user=${d.user} app=${d.app}")
            try {
                val f = Admin.client(d.id)!!.request(Msg("frame").set("w", 480).set("q", 50), 20_000)
                log("admin frame: ${f.int("w")}x${f.int("h")} ${f.body.size} bytes")
            } catch (e: Exception) { log("admin FAIL: frame ${e.message}") }
            val id = d.id
            runOnUiThread { stack = listOf(Page.Devices, Page.Device(id), Page.Live(id)) }
        }.start()
    }

    private fun start() {
        Admin.start()
        if (Build.VERSION.SDK_INT >= 33 && ContextCompat.checkSelfPermission(this, Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED) {
            askNotifications.launch(Manifest.permission.POST_NOTIFICATIONS)
        }
    }
}

@Composable
fun Pages(page: Page, go: (Page) -> Unit, back: () -> Unit) {
    when (page) {
        Page.Devices -> DevicesScreen(go)
        Page.Notes -> NotesScreen(back)
        Page.Settings -> SettingsScreen(back, go)
        Page.Rules -> RulesScreen(back)
        is Page.Device -> DeviceScreen(page.id, go, back)
        is Page.Live -> LiveScreen(page.id, back)
        is Page.Files -> FilesScreen(page.id, back)
        is Page.Report -> ReportScreen(page.id, back)
        is Page.Shots -> ShotsScreen(page.id, back)
        is Page.Info -> InfoScreen(page.id, back)
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun PageScaffold(
    title: String,
    back: (() -> Unit)?,
    actions: @Composable () -> Unit = {},
    snack: SnackbarHostState? = null,
    content: @Composable (PaddingValues) -> Unit,
) {
    Scaffold(
        topBar = {
            TopAppBar(
                title = { Text(title, maxLines = 1, overflow = TextOverflow.Ellipsis) },
                navigationIcon = {
                    if (back != null) IconButton(onClick = back) { Icon(Icons.Filled.ArrowBack, "Back") }
                    else Box(Modifier.padding(start = 12.dp, end = 4.dp)) { Lens(32) }
                },
                actions = { actions() },
            )
        },
        snackbarHost = { if (snack != null) SnackbarHost(snack) },
        content = content,
    )
}

// ---------- office password ----------

@Composable
fun PasswordScreen(first: Boolean, onDone: () -> Unit) {
    val scope = rememberCoroutineScope()
    var pw by remember { mutableStateOf("") }
    var pw2 by remember { mutableStateOf("") }
    var busy by remember { mutableStateOf(false) }
    var tried by remember { mutableStateOf(false) }
    val short = tried && pw.length < 8
    val differs = tried && !short && pw != pw2
    Column(
        Modifier.fillMaxSize().verticalScroll(rememberScrollState()).imePadding().padding(PaddingValues(24.dp, 56.dp, 24.dp, 32.dp)),
        verticalArrangement = Arrangement.spacedBy(16.dp),
    ) {
        Lens(48)
        Text(if (first) "OfficeSight Admin" else "Office password", style = MaterialTheme.typography.headlineMedium, fontWeight = FontWeight.SemiBold,
            modifier = Modifier.semantics { heading() })
        Text("Enter the office password: the same one as in the OfficeSight admin app on your computer and on every employee device.",
            color = MaterialTheme.colorScheme.onSurfaceVariant)
        OutlinedTextField(pw, { pw = it }, label = { Text("Office password") }, singleLine = true, isError = short,
            supportingText = { if (short) Text("Office passwords have at least 8 characters.") },
            visualTransformation = PasswordVisualTransformation(), keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Password),
            modifier = Modifier.fillMaxWidth())
        OutlinedTextField(pw2, { pw2 = it }, label = { Text("Type it again") }, singleLine = true, isError = differs,
            supportingText = { if (differs) Text("The two passwords are different.") },
            visualTransformation = PasswordVisualTransformation(), keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Password),
            modifier = Modifier.fillMaxWidth())
        Button(onClick = {
            tried = true
            if (pw.length < 8 || pw != pw2 || busy) return@Button
            busy = true
            scope.launch { withContext(Dispatchers.Default) { Admin.setPassword(pw) }; busy = false; onDone() }
        }, modifier = Modifier.fillMaxWidth().height(52.dp), enabled = !busy) {
            if (busy) { CircularProgressIndicator(Modifier.size(20.dp), strokeWidth = 2.dp, color = MaterialTheme.colorScheme.onPrimary); Spacer(Modifier.width(12.dp)); Text("Saving…") }
            else Text(if (first) "Continue" else "Save password")
        }
    }
}

// ---------- devices ----------

@Composable
fun DevicesScreen(go: (Page) -> Unit) {
    val devices by Admin.devices.collectAsState()
    val notes by Admin.notes.collectAsState()
    var adding by remember { mutableStateOf(false) }
    var filter by remember { mutableStateOf("all") }
    PageScaffold("OfficeSight", back = null, actions = {
        IconButton(onClick = { Admin.scanNow() }) { Icon(Icons.Filled.Refresh, "Look for devices") }
        IconButton(onClick = { go(Page.Notes) }) {
            BadgedBox(badge = { if (notes.any { it.help || it.alert }) Badge() }) { Icon(Icons.Filled.Notifications, "Help requests and alerts") }
        }
        IconButton(onClick = { go(Page.Settings) }) { Icon(Icons.Filled.Settings, "Settings") }
    }) { pad ->
        val shown = devices.filter {
            when (filter) { "phones" -> it.isAndroid; "computers" -> !it.isAndroid; "online" -> it.online; else -> true }
        }.sortedWith(compareByDescending<DeviceState> { it.online }.thenBy { it.pc.group.lowercase() }.thenBy { it.name.lowercase() })
        LazyColumn(Modifier.padding(pad).fillMaxSize(), contentPadding = PaddingValues(16.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
            item {
                val online = devices.count { it.online }
                Text("$online of ${devices.size} online", color = MaterialTheme.colorScheme.onSurfaceVariant)
                Row(horizontalArrangement = Arrangement.spacedBy(8.dp), modifier = Modifier.padding(top = 8.dp)) {
                    for ((k, label) in listOf("all" to "All", "online" to "Online", "computers" to "Computers", "phones" to "Phones")) {
                        FilterChip(filter == k, { filter = k }, label = { Text(label) })
                    }
                }
            }
            if (devices.isEmpty()) item {
                Surface(shape = RoundedCornerShape(16.dp), color = MaterialTheme.colorScheme.surfaceVariant, modifier = Modifier.fillMaxWidth()) {
                    Column(Modifier.padding(20.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                        Text("Looking for devices…", fontWeight = FontWeight.SemiBold)
                        Text("Computers and phones with OfficeSight on this Wi-Fi appear here by themselves. On another network, add one by its address.",
                            color = MaterialTheme.colorScheme.onSurfaceVariant)
                        OutlinedButton(onClick = { adding = true }) { Text("Add by address") }
                    }
                }
            }
            items(shown, key = { it.id }) { d -> DeviceRow(d) { go(Page.Device(d.id)) } }
            if (devices.isNotEmpty()) item {
                TextButton(onClick = { adding = true }) { Icon(Icons.Filled.Add, null); Spacer(Modifier.width(6.dp)); Text("Add by address") }
            }
        }
    }
    if (adding) AddDialog { adding = false }
}

@Composable
fun DeviceIcon(d: DeviceState, size: Int = 40) {
    val c = MaterialTheme.colorScheme
    Box(Modifier.size(size.dp).background(c.surfaceVariant, RoundedCornerShape(10.dp)), contentAlignment = Alignment.Center) {
        Canvas(Modifier.size((size * 0.55).dp)) {
            val w = this.size.width; val h = this.size.height
            val ink = c.onSurface
            if (d.isAndroid) {
                drawRoundRect(ink, topLeft = Offset(w * 0.25f, 0f), size = androidx.compose.ui.geometry.Size(w * 0.5f, h), cornerRadius = CornerRadius(w * 0.1f),
                    style = androidx.compose.ui.graphics.drawscope.Stroke(w * 0.08f))
                drawCircle(ink, w * 0.04f, Offset(w * 0.5f, h * 0.86f))
            } else {
                drawRoundRect(ink, topLeft = Offset(0f, h * 0.08f), size = androidx.compose.ui.geometry.Size(w, h * 0.62f), cornerRadius = CornerRadius(w * 0.06f),
                    style = androidx.compose.ui.graphics.drawscope.Stroke(w * 0.08f))
                drawLine(ink, Offset(w * 0.3f, h * 0.92f), Offset(w * 0.7f, h * 0.92f), w * 0.08f)
                drawLine(ink, Offset(w * 0.5f, h * 0.72f), Offset(w * 0.5f, h * 0.92f), w * 0.08f)
            }
        }
    }
}

@Composable
fun DeviceRow(d: DeviceState, onClick: () -> Unit) {
    Surface(shape = RoundedCornerShape(16.dp), border = BorderStroke(1.dp, MaterialTheme.colorScheme.outlineVariant),
        modifier = Modifier.fillMaxWidth().clickable(onClick = onClick)) {
        Row(Modifier.padding(14.dp), verticalAlignment = Alignment.CenterVertically) {
            DeviceIcon(d)
            Spacer(Modifier.width(14.dp))
            Column(Modifier.weight(1f)) {
                Text(d.name, fontWeight = FontWeight.SemiBold, maxLines = 1, overflow = TextOverflow.Ellipsis)
                val who = listOf(d.user, if (d.isAndroid) "Android" else if (d.isMac) "Mac" else "Windows", d.pc.group).filter { it.isNotBlank() }.joinToString(" · ")
                Text(who, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant, maxLines = 1, overflow = TextOverflow.Ellipsis)
                Row(verticalAlignment = Alignment.CenterVertically, modifier = Modifier.padding(top = 4.dp)) {
                    Box(Modifier.size(8.dp).background(if (d.online) Green else MaterialTheme.colorScheme.outline, CircleShape))
                    Spacer(Modifier.width(6.dp))
                    Text(d.status, style = MaterialTheme.typography.bodySmall, maxLines = 1, overflow = TextOverflow.Ellipsis)
                }
            }
            if (d.inbox > 0) Badge { Text(d.inbox.toString()) }
        }
    }
}

@Composable
fun AddDialog(close: () -> Unit) {
    var text by remember { mutableStateOf("") }
    var bad by remember { mutableStateOf(false) }
    // Devices on another Wi-Fi that dial this phone are accepted for the next 30 minutes.
    LaunchedEffect(Unit) { Admin.acceptNewDevices(30 * 60 * 1000L) }
    AlertDialog(
        onDismissRequest = close,
        title = { Text("Add by address") },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                Text("The address shown in OfficeSight on that computer or phone.")
                Text("A device on another Wi-Fi can also connect to this phone for the next 30 minutes: type this phone's address in OfficeSight on that device.",
                    color = MaterialTheme.colorScheme.onSurfaceVariant)
                OutlinedTextField(text, { text = it; bad = false }, label = { Text("Address, like 192.168.1.20") }, singleLine = true, isError = bad,
                    supportingText = { if (bad) Text("That isn't an address. Use numbers and dots, like 192.168.1.20.") },
                    keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Uri))
            }
        },
        confirmButton = { TextButton(onClick = { if (Admin.addByAddress(text)) close() else bad = true }) { Text("Add") } },
        dismissButton = { TextButton(onClick = close) { Text("Cancel") } },
    )
}

// ---------- help requests and alerts ----------

@Composable
fun NotesScreen(back: () -> Unit) {
    val notes by Admin.notes.collectAsState()
    PageScaffold("Help and alerts", back) { pad ->
        if (notes.isEmpty()) {
            Box(Modifier.padding(pad).fillMaxSize().padding(24.dp)) {
                Text("No help requests or alerts yet. When an employee taps Ask for help, it shows here and on this phone's notifications.",
                    color = MaterialTheme.colorScheme.onSurfaceVariant)
            }
            return@PageScaffold
        }
        LazyColumn(Modifier.padding(pad).fillMaxSize(), contentPadding = PaddingValues(16.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
            items(notes) { n ->
                Surface(shape = RoundedCornerShape(14.dp), color = MaterialTheme.colorScheme.surfaceVariant, modifier = Modifier.fillMaxWidth()) {
                    Column(Modifier.padding(14.dp)) {
                        Row {
                            Text(n.device, fontWeight = FontWeight.SemiBold, modifier = Modifier.weight(1f))
                            Text(n.time, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
                        }
                        if (n.help || n.alert) Text(if (n.help) "Asks for help" else "Alert", color = if (n.alert) Red else MaterialTheme.colorScheme.onSurface,
                            style = MaterialTheme.typography.labelMedium, modifier = Modifier.padding(top = 2.dp))
                        Text(n.text, modifier = Modifier.padding(top = 4.dp))
                    }
                }
            }
        }
    }
}

// ---------- settings ----------

@Composable
fun SettingsScreen(back: () -> Unit, go: (Page) -> Unit) {
    var changing by remember { mutableStateOf(false) }
    if (changing) {
        BackHandler { changing = false }
        PasswordScreen(first = false) { changing = false }
        return
    }
    PageScaffold("Settings", back) { pad ->
        Column(Modifier.padding(pad).fillMaxSize().verticalScroll(rememberScrollState()).padding(20.dp), verticalArrangement = Arrangement.spacedBy(14.dp)) {
            SettingRow("Office rules", "Blocked apps and websites, work hours, screenshots. Sent to every device.") { go(Page.Rules) }
            HorizontalDivider()
            SettingRow("Office password", "Change it here when you change it everywhere else.") { changing = true }
            HorizontalDivider()
            val ips = remember { LocalNet.interfaces().map { it.ip } }
            Text("This phone's address", fontWeight = FontWeight.SemiBold)
            Text(if (ips.isEmpty()) "Not on a network." else ips.joinToString(", ") + "\nDevices on another Wi-Fi can be set to connect to this address.",
                color = MaterialTheme.colorScheme.onSurfaceVariant)
            HorizontalDivider()
            Text("Monitoring is always visible on employee devices: a notification or tray icon, and a notice while you view (black) or control (red). Tell employees in writing before you use OfficeSight.",
                style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
            Text("OfficeSight Admin ${app.officesight.core.Const.VERSION}", style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
        }
    }
}

@Composable
fun SettingRow(title: String, text: String, onClick: () -> Unit) {
    Column(Modifier.fillMaxWidth().clickable(onClick = onClick).padding(vertical = 6.dp)) {
        Text(title, fontWeight = FontWeight.SemiBold)
        Text(text, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
    }
}

// ---------- office rules ----------

@Composable
fun RulesScreen(back: () -> Unit) {
    val scope = rememberCoroutineScope()
    val snack = remember { SnackbarHostState() }
    val p0 = remember { Admin.policy() }
    var apps by remember { mutableStateOf(p0.blockedApps.joinToString("\n")) }
    var sites by remember { mutableStateOf(p0.blockedSites.joinToString("\n")) }
    var shots by remember { mutableStateOf(p0.shotMinutes.toString()) }
    var keep by remember { mutableStateOf(p0.keepDays.toString()) }
    var hoursOn by remember { mutableStateOf(p0.hoursOn) }
    var from by remember { mutableStateOf(p0.from) }
    var to by remember { mutableStateOf(p0.to) }
    var days by remember { mutableStateOf(p0.days.toSet()) }
    var usb by remember { mutableStateOf(p0.blockUsb) }
    var busy by remember { mutableStateOf(false) }

    PageScaffold("Office rules", back, snack = snack) { pad ->
        Column(Modifier.padding(pad).fillMaxSize().verticalScroll(rememberScrollState()).imePadding().padding(20.dp), verticalArrangement = Arrangement.spacedBy(14.dp)) {
            OutlinedTextField(apps, { apps = it }, label = { Text("Blocked apps") }, minLines = 3, modifier = Modifier.fillMaxWidth(),
                supportingText = { Text("One per line. Windows: steam or steam.exe. Mac: the app name. Android: the app name or package, like com.instagram.android.") })
            OutlinedTextField(sites, { sites = it }, label = { Text("Blocked websites") }, minLines = 3, modifier = Modifier.fillMaxWidth(),
                supportingText = { Text("One per line, like youtube.com. Includes every page under it.") })
            Row(verticalAlignment = Alignment.CenterVertically) {
                Column(Modifier.weight(1f)) {
                    Text("Only during work hours", fontWeight = FontWeight.Medium)
                    Text("Outside these hours nothing is blocked.", style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
                }
                Switch(hoursOn, { hoursOn = it })
            }
            if (hoursOn) {
                Row(horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                    OutlinedTextField(from, { from = it }, label = { Text("From") }, singleLine = true, modifier = Modifier.weight(1f))
                    OutlinedTextField(to, { to = it }, label = { Text("To") }, singleLine = true, modifier = Modifier.weight(1f))
                }
                Row(horizontalArrangement = Arrangement.spacedBy(4.dp)) {
                    listOf("M", "T", "W", "T", "F", "S", "S").forEachIndexed { i, l ->
                        val d = i + 1
                        FilterChip(d in days, { days = if (d in days) days - d else days + d }, label = { Text(l) })
                    }
                }
            }
            Row(horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                OutlinedTextField(shots, { shots = it.filter(Char::isDigit).take(3) }, label = { Text("Screenshot every (min)") }, singleLine = true,
                    keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Number), supportingText = { Text("0 = never") }, modifier = Modifier.weight(1f))
                OutlinedTextField(keep, { keep = it.filter(Char::isDigit).take(2) }, label = { Text("Keep for (days)") }, singleLine = true,
                    keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Number), modifier = Modifier.weight(1f))
            }
            Row(verticalAlignment = Alignment.CenterVertically) {
                Column(Modifier.weight(1f)) {
                    Text("Block USB drives", fontWeight = FontWeight.Medium)
                    Text("Windows computers only.", style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
                }
                Switch(usb, { usb = it })
            }
            Button(enabled = !busy, modifier = Modifier.fillMaxWidth().height(52.dp), onClick = {
                val p = Policy(
                    blockedApps = Policy.splitApps(apps), blockedSites = Policy.splitSites(sites), blockUsb = usb,
                    shotMinutes = (shots.toIntOrNull() ?: 5).coerceIn(0, 120), keepDays = (keep.toIntOrNull() ?: 7).coerceIn(1, 90),
                    hoursOn = hoursOn, from = Policy.cleanTime(from, "09:00"), to = Policy.cleanTime(to, "18:00"), days = days.sorted(),
                )
                busy = true
                scope.launch {
                    val n = withContext(Dispatchers.IO) { Admin.setPolicy(p) }
                    busy = false
                    snack.showSnackbar("Saved. Sent to $n ${if (n == 1) "device" else "devices"} now; the rest get it when they connect.")
                }
            }) { Text(if (busy) "Sending…" else "Save and send to all devices") }
        }
    }
}
