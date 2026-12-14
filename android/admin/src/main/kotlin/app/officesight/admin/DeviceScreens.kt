package app.officesight.admin

import android.graphics.BitmapFactory
import android.net.Uri
import android.provider.OpenableColumns
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.gestures.awaitEachGesture
import androidx.compose.foundation.gestures.awaitFirstDown
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.FilterChip
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.SnackbarHostState
import androidx.compose.material3.Surface
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.ImageBitmap
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import app.officesight.core.AgentClient
import app.officesight.core.Clock
import app.officesight.core.DayReport
import app.officesight.core.Msg
import app.officesight.core.RemoteEntry
import app.officesight.core.RemotePath
import app.officesight.core.WakeOnLan
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.util.Date

/** Runs a request off the main thread; errors come back as text. */
suspend fun <T> ask(id: String, f: (AgentClient) -> T): Result<T> = withContext(Dispatchers.IO) {
    val c = Admin.client(id) ?: return@withContext Result.failure(Exception("This device is offline."))
    try { Result.success(f(c)) } catch (e: Exception) { Result.failure(e) }
}

@Composable
fun deviceState(id: String): DeviceState? {
    val list by Admin.devices.collectAsState()
    return list.firstOrNull { it.id == id }
}

// ---------- one device ----------

@OptIn(ExperimentalLayoutApi::class)
@Composable
fun DeviceScreen(id: String, go: (Page) -> Unit, back: () -> Unit) {
    val d = deviceState(id) ?: run { LaunchedEffect(Unit) { back() }; return }
    val scope = rememberCoroutineScope()
    val snack = remember { SnackbarHostState() }
    var dialog by remember { mutableStateOf("") }
    fun send(label: String, m: Msg) = scope.launch {
        val r = ask(id) { it.request(m) }
        snack.showSnackbar(r.fold({ label }, { it.message ?: "Didn't work." }))
    }
    LaunchedEffect(id) { Admin.clearInbox(id) }

    PageScaffold(d.name, back, snack = snack) { pad ->
        Column(Modifier.padding(pad).fillMaxSize().verticalScroll(rememberScrollState()).padding(20.dp), verticalArrangement = Arrangement.spacedBy(16.dp)) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                DeviceIcon(d, 56)
                Spacer(Modifier.width(16.dp))
                Column(Modifier.weight(1f)) {
                    Text(d.name, style = MaterialTheme.typography.titleLarge, fontWeight = FontWeight.SemiBold)
                    Text(listOf(d.user, if (d.isAndroid) "Android phone" else if (d.isMac) "Mac" else "Windows PC").filter { it.isNotBlank() }.joinToString(" · "),
                        color = MaterialTheme.colorScheme.onSurfaceVariant)
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        Box(Modifier.size(8.dp).background(if (d.online) Green else MaterialTheme.colorScheme.outline, CircleShape))
                        Spacer(Modifier.width(6.dp))
                        Text(d.status, maxLines = 1, overflow = TextOverflow.Ellipsis)
                    }
                }
            }
            if (d.online && d.title.isNotBlank()) Text(d.title, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)

            if (!d.online) {
                Surface(shape = RoundedCornerShape(14.dp), color = MaterialTheme.colorScheme.surfaceVariant, modifier = Modifier.fillMaxWidth()) {
                    Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                        Text(if (d.isAndroid) "This phone is offline. It may be off, on another Wi-Fi, or OfficeSight was closed on it." else "This computer is offline. It may be off, asleep or on another network.")
                        d.pc.lastSeen?.let { Text("Last seen ${Clock.format("d MMM, HH:mm", Date(it))}", style = MaterialTheme.typography.bodySmall) }
                        if (!d.isAndroid && WakeOnLan.isValid(d.pc.mac)) OutlinedButton(onClick = {
                            scope.launch {
                                val r = withContext(Dispatchers.IO) { runCatching { WakeOnLan.send(d.pc.mac, d.pc.ip.ifBlank { d.pc.host }) } }
                                snack.showSnackbar(r.fold({ "Wake-up sent. It can take a minute to come online." }, { it.message ?: "Couldn't send." }))
                            }
                        }) { Text("Wake up") }
                    }
                }
            }

            FlowRow(horizontalArrangement = Arrangement.spacedBy(10.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
                Action("Live view", d.online, primary = true) { go(Page.Live(id)) }
                Action("Files", d.online) { go(Page.Files(id)) }
                Action("Work report", d.online) { go(Page.Report(id)) }
                Action("Screenshots", d.online) { go(Page.Shots(id)) }
                Action("Message", d.online) { dialog = "msg" }
                Action("Open website", d.online) { dialog = "url" }
                Action("Lock screen", d.online) { send("Locked. Only you can unlock it.", Msg("lock").set("lock", true)) }
                Action("Unlock", d.online) { send("Unlocked.", Msg("lock").set("lock", false)) }
                Action("Details", d.online) { go(Page.Info(id)) }
            }

            if (!d.isAndroid && d.online) {
                HorizontalDivider()
                Text("Power", fontWeight = FontWeight.SemiBold)
                FlowRow(horizontalArrangement = Arrangement.spacedBy(10.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
                    Action("Sign out", true) { dialog = "logoff" }
                    Action("Restart", true) { dialog = "restart" }
                    Action("Shut down", true) { dialog = "shutdown" }
                }
            }
            if (d.isAndroid) Text("Phones can't be restarted or shut down from here. Screen viewing needs the employee to tap Allow on the phone after each restart.",
                style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)

            HorizontalDivider()
            TextButton(onClick = { dialog = "group" }) { Text(if (d.pc.group.isBlank()) "Add to a group" else "Group: ${d.pc.group}") }
            TextButton(onClick = { dialog = "remove" }, colors = ButtonDefaults.textButtonColors(contentColor = MaterialTheme.colorScheme.error)) { Text("Remove from list") }
        }
    }

    when (dialog) {
        "msg" -> TextDialog("Message to ${d.name}", "Message", "Send", multi = true, close = { dialog = "" }) { send("Message shown on the screen.", Msg("msg").set("text", it)) }
        "url" -> TextDialog("Open a website", "Address, like https://example.com", "Open", close = { dialog = "" }) {
            val u = if (it.startsWith("http://") || it.startsWith("https://")) it else "https://$it"
            send("Opened.", Msg("open").set("url", u))
        }
        "group" -> TextDialog("Group", "Like Reception or Lab", "Save", initial = d.pc.group, close = { dialog = "" }) { Admin.rename(id, it.trim()) }
        "remove" -> Confirm("Remove ${d.name}?", "It comes back by itself if it is found on the network again.", "Remove", close = { dialog = "" }) { Admin.remove(id); back() }
        "logoff", "restart", "shutdown" -> {
            val what = mapOf("logoff" to "Sign out", "restart" to "Restart", "shutdown" to "Shut down")[dialog]!!
            val a = dialog
            Confirm("$what ${d.name}?", "Unsaved work on it may be lost. The employee sees a warning first.", what, close = { dialog = "" }) {
                send("$what started.", Msg("power").set("a", a))
            }
        }
    }
}

@Composable
fun Action(label: String, enabled: Boolean, primary: Boolean = false, onClick: () -> Unit) {
    if (primary) Button(onClick = onClick, enabled = enabled) { Text(label) }
    else OutlinedButton(onClick = onClick, enabled = enabled) { Text(label) }
}

@Composable
fun TextDialog(title: String, label: String, ok: String, multi: Boolean = false, initial: String = "", close: () -> Unit, done: (String) -> Unit) {
    var text by remember { mutableStateOf(initial) }
    AlertDialog(
        onDismissRequest = close,
        title = { Text(title) },
        text = { OutlinedTextField(text, { text = it }, label = { Text(label) }, singleLine = !multi, minLines = if (multi) 3 else 1, modifier = Modifier.fillMaxWidth()) },
        confirmButton = { TextButton(enabled = text.isNotBlank() || initial.isNotEmpty(), onClick = { close(); done(text.trim()) }) { Text(ok) } },
        dismissButton = { TextButton(onClick = close) { Text("Cancel") } },
    )
}

@Composable
fun Confirm(title: String, text: String, ok: String, close: () -> Unit, done: () -> Unit) {
    AlertDialog(
        onDismissRequest = close,
        title = { Text(title) },
        text = { Text(text) },
        confirmButton = { TextButton(onClick = { close(); done() }, colors = ButtonDefaults.textButtonColors(contentColor = MaterialTheme.colorScheme.error)) { Text(ok) } },
        dismissButton = { TextButton(onClick = close) { Text("Cancel") } },
    )
}

// ---------- live view and control ----------

@Composable
fun LiveScreen(id: String, back: () -> Unit) {
    val d = deviceState(id)
    var image by remember { mutableStateOf<ImageBitmap?>(null) }
    var note by remember { mutableStateOf("") }
    var control by remember { mutableStateOf(false) }
    var typed by remember { mutableStateOf("") }
    val isAndroid = d?.isAndroid == true

    LaunchedEffect(id) {
        withContext(Dispatchers.IO) {
            while (isActive) {
                val c = Admin.client(id)
                if (c == null) { note = "offline"; delay(1000); continue }
                try {
                    val r = c.request(Msg("frame").set("w", 1280).set("q", 55), 15_000)
                    note = r["note"] ?: ""
                    if (r.body.isNotEmpty()) BitmapFactory.decodeByteArray(r.body, 0, r.body.size)?.let { image = it.asImageBitmap() }
                } catch (e: Exception) { note = "error"; delay(1000) }
                delay(40)
            }
        }
    }
    LaunchedEffect(id, control) { ask(id) { it.request(Msg("mode").set("m", if (control) "control" else "view")) } }
    DisposableEffect(id) { onDispose { Thread { try { Admin.client(id)?.request(Msg("mode").set("m", "none")) } catch (_: Exception) {} }.start() } }

    // One thread sends every touch and key, so they arrive in the order they happened.
    val sender = remember { java.util.concurrent.Executors.newSingleThreadExecutor() }
    DisposableEffect(sender) { onDispose { sender.shutdown() } }
    fun post(m: Msg) { val c = Admin.client(id) ?: return; try { sender.execute { c.post(m) } } catch (_: Exception) {} }
    fun key(vk: Int) { post(Msg("key").set("vk", vk).set("down", true)); post(Msg("key").set("vk", vk).set("down", false)) }
    fun typeText(s: String) {
        for (ch in s) {
            val (vk, shift) = Keys.vkFor(ch) ?: continue
            if (shift) post(Msg("key").set("vk", 0x10).set("down", true))
            post(Msg("key").set("vk", vk).set("down", true))
            post(Msg("key").set("vk", vk).set("down", false))
            if (shift) post(Msg("key").set("vk", 0x10).set("down", false))
        }
    }

    PageScaffold(d?.name ?: "Live view", back, actions = {
        Row(verticalAlignment = Alignment.CenterVertically, modifier = Modifier.padding(end = 8.dp)) {
            Text("Control", style = MaterialTheme.typography.labelLarge, color = if (control) Red else MaterialTheme.colorScheme.onSurface)
            Spacer(Modifier.width(8.dp))
            Switch(control, { control = it })
        }
    }) { pad ->
        Column(Modifier.padding(pad).fillMaxSize().imePadding()) {
            Surface(color = if (control) Red else Color(0xFF18181B), modifier = Modifier.fillMaxWidth()) {
                Text(if (control) "You are controlling this device. The employee sees a red notice." else "You are viewing. The employee sees a black notice.",
                    color = Color.White, style = MaterialTheme.typography.bodySmall, modifier = Modifier.padding(horizontal = 16.dp, vertical = 6.dp))
            }
            BoxWithConstraints(Modifier.weight(1f).fillMaxWidth().background(Color.Black), contentAlignment = Alignment.Center) {
                val img = image
                val boxW = constraints.maxWidth.toFloat()
                val boxH = constraints.maxHeight.toFloat()
                if (img == null || note == "screen-sharing-off") {
                    Column(Modifier.padding(24.dp), horizontalAlignment = Alignment.CenterHorizontally, verticalArrangement = Arrangement.spacedBy(12.dp)) {
                        if (note == "screen-sharing-off") {
                            Text("Screen viewing is off on this phone", color = Color.White, fontWeight = FontWeight.SemiBold)
                            Text("Android asks the employee once after every restart. They got a notification: ask them to tap it and then Start now.",
                                color = Color(0xFFD4D4D8))
                        } else if (note == "offline") Text("This device is offline.", color = Color.White)
                        else CircularProgressIndicator(color = Color.White)
                    }
                } else {
                    val scale = minOf(boxW / img.width, boxH / img.height)
                    val dw = img.width * scale
                    val dh = img.height * scale
                    val ox = (boxW - dw) / 2
                    val oy = (boxH - dh) / 2
                    fun norm(p: Offset): Pair<Double, Double> = (((p.x - ox) / dw).toDouble().coerceIn(0.0, 1.0)) to (((p.y - oy) / dh).toDouble().coerceIn(0.0, 1.0))
                    fun mouse(a: String, p: Offset, b: String = "left") {
                        val (x, y) = norm(p)
                        post(Msg("mouse").set("a", a).set("b", b).set("x", x).set("y", y))
                    }
                    Image(img, "Screen of ${d?.name}", contentScale = ContentScale.Fit,
                        modifier = Modifier.fillMaxSize().pointerInput(control, isAndroid, dw, dh) {
                            if (!control) return@pointerInput
                            awaitEachGesture {
                                val down = awaitFirstDown()
                                val start = down.position
                                val t0 = System.currentTimeMillis()
                                var last = start
                                var pressed = false      // PCs: the button goes down only once a drag starts (a long press is a right click)
                                var scrollAcc = 0f
                                var lastSent = 0L
                                if (isAndroid) { mouse("down", start); pressed = true }
                                while (true) {
                                    val ev = awaitPointerEvent()
                                    val active = ev.changes.filter { it.pressed }
                                    ev.changes.forEach { it.consume() }
                                    if (active.isEmpty()) break
                                    if (active.size >= 2 && !isAndroid) {
                                        if (pressed) { mouse("up", last); pressed = false }
                                        val dy = active.map { it.position.y - it.previousPosition.y }.average().toFloat()
                                        scrollAcc += dy
                                        while (scrollAcc > 40) { post(Msg("wheel").set("d", 120)); scrollAcc -= 40 }
                                        while (scrollAcc < -40) { post(Msg("wheel").set("d", -120)); scrollAcc += 40 }
                                        continue
                                    }
                                    val p = active.first().position
                                    if (!pressed && !isAndroid && (p - start).getDistance() > 12) { mouse("move", start); mouse("down", start); pressed = true }
                                    val now = System.currentTimeMillis()
                                    if (pressed && now - lastSent > 25) { mouse("move", p); lastSent = now }
                                    last = p
                                }
                                val held = System.currentTimeMillis() - t0
                                if (pressed) { mouse("move", last); mouse("up", last) }
                                else if (!isAndroid) {
                                    val b = if (held > 600) "right" else "left"
                                    mouse("move", start); mouse("down", start, b); mouse("up", start, b)
                                }
                            }
                        })
                }
            }
            if (control) {
                Row(Modifier.fillMaxWidth().horizontalScroll(rememberScrollState()).padding(horizontal = 8.dp, vertical = 6.dp), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    if (isAndroid) {
                        OutlinedButton(onClick = { key(0x1B) }) { Text("Back") }
                        OutlinedButton(onClick = { key(0x24) }) { Text("Home") }
                        OutlinedButton(onClick = { key(0x5D) }) { Text("Recent apps") }
                    } else {
                        OutlinedButton(onClick = { key(0x1B) }) { Text("Esc") }
                        OutlinedButton(onClick = { key(0x09) }) { Text("Tab") }
                    }
                    OutlinedButton(onClick = { key(0x08) }) { Text("⌫") }
                    OutlinedButton(onClick = { key(0x0D) }) { Text("Enter") }
                }
                Row(Modifier.fillMaxWidth().navigationBarsPadding().padding(horizontal = 8.dp, vertical = 4.dp), verticalAlignment = Alignment.CenterVertically) {
                    OutlinedTextField(typed, { typed = it }, label = { Text("Type on the device") }, singleLine = true, modifier = Modifier.weight(1f),
                        keyboardOptions = KeyboardOptions(imeAction = ImeAction.Send), keyboardActions = KeyboardActions(onSend = { typeText(typed); typed = "" }))
                    Spacer(Modifier.width(8.dp))
                    Button(onClick = { typeText(typed); typed = "" }) { Text("Send") }
                }
            } else {
                Text(if (isAndroid) "Turn on Control to tap, swipe and type on the phone." else "Turn on Control to click, drag (long press = right click, two fingers = scroll) and type.",
                    style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant,
                    modifier = Modifier.navigationBarsPadding().padding(12.dp))
            }
        }
    }
}

/** Characters to Windows virtual-key codes (US layout), the way the desktop admin apps send them. */
object Keys {
    private const val SHIFTED = ")!@#$%^&*("
    private val plain = mapOf(' ' to 0x20, ';' to 0xBA, '=' to 0xBB, ',' to 0xBC, '-' to 0xBD, '.' to 0xBE, '/' to 0xBF, '`' to 0xC0, '[' to 0xDB, '\\' to 0xDC, ']' to 0xDD, '\'' to 0xDE)
    private val shifted = mapOf(':' to 0xBA, '+' to 0xBB, '<' to 0xBC, '_' to 0xBD, '>' to 0xBE, '?' to 0xBF, '~' to 0xC0, '{' to 0xDB, '|' to 0xDC, '}' to 0xDD, '"' to 0xDE)

    fun vkFor(c: Char): Pair<Int, Boolean>? = when {
        c in 'a'..'z' -> (c.code - 32) to false
        c in 'A'..'Z' -> c.code to true
        c in '0'..'9' -> c.code to false
        c in SHIFTED -> (0x30 + SHIFTED.indexOf(c)) to true
        c in plain -> plain[c]!! to false
        c in shifted -> shifted[c]!! to true
        c == '\n' -> 0x0D to false
        else -> null
    }
}

// ---------- files ----------

@Composable
fun FilesScreen(id: String, back: () -> Unit) {
    val ctx = LocalContext.current
    val scope = rememberCoroutineScope()
    val snack = remember { SnackbarHostState() }
    var path by remember { mutableStateOf<String?>(null) }
    var entries by remember { mutableStateOf<List<RemoteEntry>>(emptyList()) }
    var paths by remember { mutableStateOf<Msg?>(null) }
    var loading by remember { mutableStateOf(true) }
    var error by remember { mutableStateOf("") }
    var pendingDownload by remember { mutableStateOf<RemoteEntry?>(null) }
    var progress by remember { mutableStateOf("") }
    val d = deviceState(id)

    fun load(p: String) {
        path = p; loading = true; error = ""
        scope.launch {
            val r = ask(id) { it.list(p) }
            loading = false
            r.onSuccess { list -> entries = list.sortedWith(compareByDescending<RemoteEntry> { it.isDir }.thenBy { it.name.lowercase() }) }
                .onFailure { entries = emptyList(); error = it.message ?: "Couldn't open this folder." }
        }
    }
    LaunchedEffect(id) {
        val r = ask(id) { it.request(Msg("paths")) }
        paths = r.getOrNull()
        load(paths?.get("fromAdmin") ?: "")
    }

    val saveTo = rememberLauncherForActivityResult(ActivityResultContracts.CreateDocument("*/*")) { uri: Uri? ->
        val e = pendingDownload ?: return@rememberLauncherForActivityResult
        val dir = path ?: return@rememberLauncherForActivityResult
        pendingDownload = null
        if (uri == null) return@rememberLauncherForActivityResult
        scope.launch {
            val remote = RemotePath.join(dir, e.name)
            progress = "Copying ${e.name}…"
            val r = ask(id) { c ->
                ctx.contentResolver.openOutputStream(uri)?.use { out -> c.download(remote, out) { done, total -> progress = "Copying ${e.name}… ${pct(done, total)}" } }
                    ?: throw Exception("Couldn't save there.")
                // Collected from the employee's Send to Admin folder: it moves to Sent there.
                if (dir == paths?.get("outbox")) c.request(Msg("outdone").set("name", e.name))
            }
            progress = ""
            snack.showSnackbar(r.fold({ "Saved ${e.name}." }, { it.message ?: "Couldn't copy." }))
            load(dir)
        }
    }
    val pick = rememberLauncherForActivityResult(ActivityResultContracts.OpenDocument()) { uri: Uri? ->
        if (uri == null) return@rememberLauncherForActivityResult
        val dir = path?.takeIf { it.isNotEmpty() } ?: paths?.get("fromAdmin") ?: return@rememberLauncherForActivityResult
        scope.launch {
            var name = "file"
            var size = -1L
            ctx.contentResolver.query(uri, arrayOf(OpenableColumns.DISPLAY_NAME, OpenableColumns.SIZE), null, null, null)?.use { c ->
                if (c.moveToFirst()) { c.getString(0)?.let { name = it }; if (!c.isNull(1)) size = c.getLong(1) }
            }
            progress = "Sending $name…"
            val r = ask(id) { c ->
                val remote = RemotePath.join(dir, name)
                val report: (Long, Long) -> Unit = { done, total -> progress = "Sending $name… ${pct(done, total)}" }
                if (size >= 0) {
                    ctx.contentResolver.openInputStream(uri)?.use { input -> c.upload(input, size, remote, true, report) } ?: throw Exception("Couldn't read that file.")
                } else {
                    // The size isn't known: copy it here first so the last piece is marked correctly.
                    val tmp = java.io.File.createTempFile("send", ".tmp", ctx.cacheDir)
                    try {
                        ctx.contentResolver.openInputStream(uri)?.use { input -> tmp.outputStream().use { input.copyTo(it) } } ?: throw Exception("Couldn't read that file.")
                        c.upload(tmp, remote, true, report)
                    } finally { tmp.delete() }
                }
            }
            progress = ""
            snack.showSnackbar(r.fold({ "Sent $name. The employee gets a notification." }, { it.message ?: "Couldn't send." }))
            load(dir)
        }
    }

    PageScaffold("Files · ${d?.name ?: ""}", back, snack = snack) { pad ->
        Column(Modifier.padding(pad).fillMaxSize()) {
            Row(Modifier.fillMaxWidth().horizontalScroll(rememberScrollState()).padding(horizontal = 12.dp, vertical = 8.dp), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                val p = paths
                if (p != null) {
                    FilterChip(path == p["fromAdmin"], { load(p["fromAdmin"] ?: "") }, label = { Text("From Admin") })
                    FilterChip(path == p["outbox"], { load(p["outbox"] ?: "") }, label = { Text("Send to Admin") })
                    p["desktop"]?.takeIf { it.isNotBlank() && it != p["fromAdmin"] }?.let { dt ->
                        FilterChip(path == dt, { load(dt) }, label = { Text(if (d?.isAndroid == true) "OfficeSight" else "Desktop") })
                    }
                }
                FilterChip(path == "", { load("") }, label = { Text(if (d?.isAndroid == true) "All storage" else "Drives") })
            }
            Text(path?.ifEmpty { "All storage" } ?: "", style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant,
                maxLines = 1, overflow = TextOverflow.Ellipsis, modifier = Modifier.padding(horizontal = 16.dp))
            if (path == paths?.get("outbox") && path != null) Text("Files the employee shared with you. Saving one marks it as collected.",
                style = MaterialTheme.typography.bodySmall, modifier = Modifier.padding(horizontal = 16.dp, vertical = 4.dp))
            if (progress.isNotEmpty()) Text(progress, modifier = Modifier.padding(16.dp, 6.dp))
            Box(Modifier.weight(1f)) {
                when {
                    loading -> CircularProgressIndicator(Modifier.align(Alignment.Center))
                    error.isNotEmpty() -> Text(error, modifier = Modifier.padding(16.dp), color = MaterialTheme.colorScheme.error)
                    else -> LazyColumn(contentPadding = PaddingValues(bottom = 16.dp)) {
                        val cur = path
                        if (!cur.isNullOrEmpty()) item {
                            FileRow("..", "Up one folder", true) { load(RemotePath.parent(cur)) }
                        }
                        if (entries.isEmpty()) item { Text("This folder is empty.", modifier = Modifier.padding(16.dp), color = MaterialTheme.colorScheme.onSurfaceVariant) }
                        items(entries, key = { it.name }) { e ->
                            val sub = if (e.isDir) "Folder" else listOfNotNull(sizeText(e.size), e.modified?.let { Clock.format("d MMM yyyy, HH:mm", Date(it)) }).joinToString(" · ")
                            FileRow(e.name, sub, e.isDir) {
                                if (e.isDir) load(if (cur.isNullOrEmpty()) e.name else RemotePath.join(cur, e.name))
                                else { pendingDownload = e; saveTo.launch(e.name) }
                            }
                        }
                    }
                }
            }
            Button(onClick = { pick.launch(arrayOf("*/*")) }, enabled = progress.isEmpty() && paths != null,
                modifier = Modifier.fillMaxWidth().navigationBarsPadding().padding(16.dp).height(52.dp)) {
                Text(if (path.isNullOrEmpty() || path == paths?.get("fromAdmin")) "Send a file to From Admin" else "Send a file to this folder")
            }
        }
    }
}

@Composable
fun FileRow(name: String, sub: String, dir: Boolean, onClick: () -> Unit) {
    Row(Modifier.fillMaxWidth().clickable(onClick = onClick).padding(horizontal = 16.dp, vertical = 12.dp), verticalAlignment = Alignment.CenterVertically) {
        Box(Modifier.size(36.dp).background(MaterialTheme.colorScheme.surfaceVariant, RoundedCornerShape(8.dp)), contentAlignment = Alignment.Center) {
            Text(if (dir) "▸" else "≡", fontWeight = FontWeight.Bold)
        }
        Spacer(Modifier.width(14.dp))
        Column(Modifier.weight(1f)) {
            Text(name, maxLines = 1, overflow = TextOverflow.Ellipsis)
            if (sub.isNotBlank()) Text(sub, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
        }
    }
}

fun sizeText(b: Long): String? = when {
    b < 0 -> null
    b < 1024 -> "$b B"
    b < 1024 * 1024 -> "${b / 1024} KB"
    b < 1024L * 1024 * 1024 -> String.format("%.1f MB", b / 1048576.0)
    else -> String.format("%.2f GB", b / 1073741824.0)
}

fun pct(done: Long, total: Long) = if (total > 0) "${(done * 100 / total).coerceIn(0, 100)}%" else sizeText(done) ?: ""

// ---------- work report ----------

fun lastDays(n: Int): List<String> {
    val c = java.util.Calendar.getInstance()
    return (0 until n).map { i -> val d = (c.clone() as java.util.Calendar).apply { add(java.util.Calendar.DAY_OF_YEAR, -i) }; Clock.day(d.time) }
}

@Composable
fun DayChips(day: String, pick: (String) -> Unit) {
    Row(Modifier.fillMaxWidth().horizontalScroll(rememberScrollState()).padding(horizontal = 12.dp, vertical = 8.dp), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
        lastDays(7).forEachIndexed { i, d ->
            val label = when (i) { 0 -> "Today"; 1 -> "Yesterday"; else -> Clock.format("EEE d", java.text.SimpleDateFormat("yyyy-MM-dd", java.util.Locale.ROOT).parse(d)!!) }
            FilterChip(day == d, { pick(d) }, label = { Text(label) })
        }
    }
}

@Composable
fun ReportScreen(id: String, back: () -> Unit) {
    val d = deviceState(id)
    var day by remember { mutableStateOf(Admin.today()) }
    var report by remember { mutableStateOf<DayReport?>(null) }
    var error by remember { mutableStateOf("") }
    LaunchedEffect(id, day) {
        report = null; error = ""
        ask(id) { DayReport.fromMsg(it.request(Msg("report").set("date", day))) }.onSuccess { report = it }.onFailure { error = it.message ?: "" }
    }
    PageScaffold("Work report · ${d?.name ?: ""}", back) { pad ->
        Column(Modifier.padding(pad).fillMaxSize().verticalScroll(rememberScrollState())) {
            DayChips(day) { day = it }
            val r = report
            when {
                error.isNotEmpty() -> Text(error, color = MaterialTheme.colorScheme.error, modifier = Modifier.padding(16.dp))
                r == null -> Box(Modifier.fillMaxWidth().padding(32.dp), contentAlignment = Alignment.Center) { CircularProgressIndicator() }
                r.activeMinutes + r.idleMinutes == 0 -> Text("No activity recorded on this day.", modifier = Modifier.padding(16.dp), color = MaterialTheme.colorScheme.onSurfaceVariant)
                else -> Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(16.dp)) {
                    Row(horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                        Stat("Active", hm(r.activeMinutes), Modifier.weight(1f))
                        Stat("Away", hm(r.idleMinutes), Modifier.weight(1f))
                        Stat("Day", "${r.first}–${r.last}", Modifier.weight(1f))
                    }
                    Text("Active minutes by hour", fontWeight = FontWeight.SemiBold)
                    Hours(r.hours)
                    if (r.apps.isNotEmpty()) { Text("Apps", fontWeight = FontWeight.SemiBold); Ranked(r.apps) }
                    if (r.sites.isNotEmpty()) { Text("Websites", fontWeight = FontWeight.SemiBold); Ranked(r.sites) }
                }
            }
        }
    }
}

fun hm(min: Int) = if (min >= 60) "${min / 60} h ${min % 60} min" else "$min min"

@Composable
fun Stat(label: String, value: String, modifier: Modifier) {
    Surface(shape = RoundedCornerShape(14.dp), color = MaterialTheme.colorScheme.surfaceVariant, modifier = modifier) {
        Column(Modifier.padding(12.dp)) {
            Text(label, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
            Text(value, fontWeight = FontWeight.SemiBold, maxLines = 1, overflow = TextOverflow.Ellipsis)
        }
    }
}

@Composable
fun Hours(hours: IntArray) {
    val ink = MaterialTheme.colorScheme.onSurface
    val track = MaterialTheme.colorScheme.surfaceVariant
    val first = hours.indexOfFirst { it > 0 }.let { if (it < 0) 8 else minOf(it, 8) }
    val last = hours.indexOfLast { it > 0 }.let { if (it < 0) 18 else maxOf(it, 18) }
    Column {
        Canvas(Modifier.fillMaxWidth().height(96.dp)) {
            val n = last - first + 1
            val gap = 4.dp.toPx()
            val bw = (size.width - gap * (n - 1)) / n
            for (i in 0 until n) {
                val v = hours[first + i].coerceIn(0, 60)
                val x = i * (bw + gap)
                drawRoundRect(track, Offset(x, 0f), Size(bw, size.height), androidx.compose.ui.geometry.CornerRadius(4f))
                val h = size.height * v / 60f
                if (h > 0) drawRoundRect(ink, Offset(x, size.height - h), Size(bw, h), androidx.compose.ui.geometry.CornerRadius(4f))
            }
        }
        Row(Modifier.fillMaxWidth()) {
            Text("%02d:00".format(first), style = MaterialTheme.typography.bodySmall, modifier = Modifier.weight(1f))
            Text("%02d:59".format(last), style = MaterialTheme.typography.bodySmall)
        }
    }
}

@Composable
fun Ranked(items: List<Pair<String, Int>>) {
    val max = items.maxOfOrNull { it.second }?.coerceAtLeast(1) ?: 1
    Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
        for ((name, min) in items.take(12)) {
            Column {
                Row {
                    Text(name, modifier = Modifier.weight(1f), maxLines = 1, overflow = TextOverflow.Ellipsis)
                    Text(hm(min), style = MaterialTheme.typography.bodySmall)
                }
                Box(Modifier.fillMaxWidth().height(6.dp).background(MaterialTheme.colorScheme.surfaceVariant, RoundedCornerShape(3.dp))) {
                    Box(Modifier.fillMaxWidth(min.toFloat() / max).height(6.dp).background(MaterialTheme.colorScheme.onSurface, RoundedCornerShape(3.dp)))
                }
            }
        }
    }
}

// ---------- screenshots ----------

@Composable
fun ShotsScreen(id: String, back: () -> Unit) {
    val d = deviceState(id)
    var day by remember { mutableStateOf(Admin.today()) }
    var names by remember { mutableStateOf<List<String>?>(null) }
    var open by remember { mutableStateOf<String?>(null) }
    var image by remember { mutableStateOf<ImageBitmap?>(null) }
    LaunchedEffect(id, day) {
        names = null; open = null
        names = ask(id) { c -> c.request(Msg("shots").set("date", day)).body.toString(Charsets.UTF_8).split('\n').filter { it.isNotBlank() }.sortedDescending() }.getOrElse { emptyList() }
    }
    LaunchedEffect(open) {
        image = null
        val n = open ?: return@LaunchedEffect
        image = ask(id) { c -> c.request(Msg("shot").set("date", day).set("name", n)).body }.getOrNull()
            ?.let { b -> BitmapFactory.decodeByteArray(b, 0, b.size)?.asImageBitmap() }
    }
    PageScaffold("Screenshots · ${d?.name ?: ""}", back) { pad ->
        Column(Modifier.padding(pad).fillMaxSize()) {
            DayChips(day) { day = it }
            val list = names
            if (open != null) {
                Column(Modifier.weight(1f).fillMaxWidth().padding(12.dp)) {
                    TextButton(onClick = { open = null }) { Text("← All screenshots") }
                    Text(time(open!!), fontWeight = FontWeight.SemiBold, modifier = Modifier.padding(horizontal = 12.dp))
                    val img = image
                    if (img == null) CircularProgressIndicator(Modifier.padding(24.dp))
                    else Image(img, "Screenshot at ${time(open!!)}", contentScale = ContentScale.Fit, modifier = Modifier.fillMaxSize().padding(top = 8.dp))
                }
            } else when {
                list == null -> CircularProgressIndicator(Modifier.padding(24.dp))
                list.isEmpty() -> Text("No screenshots on this day. Screenshots are taken while the screen is on, as set in Office rules.",
                    modifier = Modifier.padding(16.dp), color = MaterialTheme.colorScheme.onSurfaceVariant)
                else -> LazyColumn(contentPadding = PaddingValues(12.dp)) {
                    items(list) { n ->
                        Surface(shape = RoundedCornerShape(12.dp), border = BorderStroke(1.dp, MaterialTheme.colorScheme.outlineVariant),
                            modifier = Modifier.fillMaxWidth().padding(vertical = 4.dp).clickable { open = n }) {
                            Text(time(n), modifier = Modifier.padding(16.dp))
                        }
                    }
                }
            }
        }
    }
}

fun time(n: String) = if (n.length >= 6) "${n.substring(0, 2)}:${n.substring(2, 4)}:${n.substring(4, 6)}" else n

// ---------- details ----------

@Composable
fun InfoScreen(id: String, back: () -> Unit) {
    val d = deviceState(id)
    var info by remember { mutableStateOf<Msg?>(null) }
    var error by remember { mutableStateOf("") }
    LaunchedEffect(id) { ask(id) { it.request(Msg("info")) }.onSuccess { info = it }.onFailure { error = it.message ?: "" } }
    val labels = linkedMapOf(
        "machine" to "Name", "user" to "User", "model" to "Model", "os" to "System", "osBuild" to "Build", "cpu" to "Processor", "cores" to "Cores",
        "ramMB" to "Memory (MB)", "diskGB" to "Storage (GB)", "diskFreeGB" to "Free storage (GB)", "battery" to "Battery (%)", "uptimeMin" to "On for (min)",
        "ips" to "IP addresses", "macs" to "Network (MAC)", "v" to "OfficeSight",
    )
    PageScaffold("Details · ${d?.name ?: ""}", back) { pad ->
        Column(Modifier.padding(pad).fillMaxSize().verticalScroll(rememberScrollState()).padding(16.dp), verticalArrangement = Arrangement.spacedBy(2.dp)) {
            val m = info
            if (error.isNotEmpty()) Text(error, color = MaterialTheme.colorScheme.error)
            else if (m == null) CircularProgressIndicator()
            else {
                val shown = labels.keys.filter { !m[it].isNullOrBlank() && m[it] != "-1" } + m.keys.filter { it !in labels && it != "op" && it != "id" && it != "platform" }
                for (k in shown) {
                    Row(Modifier.fillMaxWidth().padding(vertical = 8.dp)) {
                        Text(labels[k] ?: k, color = MaterialTheme.colorScheme.onSurfaceVariant, modifier = Modifier.width(150.dp))
                        Text(m[k] ?: "", modifier = Modifier.weight(1f))
                    }
                    HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant)
                }
                d?.let {
                    Spacer(Modifier.height(12.dp))
                    Text("Network: ${listOf(it.pc.wifi, it.pc.net).filter { s -> s.isNotBlank() }.joinToString(" · ").ifBlank { "unknown" }}",
                        style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
                }
            }
        }
    }
}
