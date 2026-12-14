package app.officesight.agent

import android.accessibilityservice.AccessibilityService
import android.accessibilityservice.GestureDescription
import android.graphics.Path
import android.os.Build
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.os.SystemClock
import android.view.accessibility.AccessibilityEvent
import android.view.accessibility.AccessibilityNodeInfo
import app.officesight.core.Msg
import app.officesight.core.Policy
import java.net.URI

/**
 * Turned on once in Android's Accessibility settings. Lets the office help by tapping and typing (only while the
 * admin is in control mode, with a red notice on screen), shows the notices, the lock screen and messages,
 * and applies the app and website rules. It never reads passwords or keeps what the employee types.
 */
class ControlService : AccessibilityService() {
    lateinit var overlays: Overlays
        private set
    lateinit var input: InputController
        private set

    @Volatile var foregroundPackage: String? = null
        private set
    @Volatile var currentSite: String? = null
        private set
    @Volatile var lastInteraction = System.currentTimeMillis()
        private set
    @Volatile var policy = Policy()

    private val main = Handler(Looper.getMainLooper())
    private var lastUrlCheck = 0L
    private val lastBlocked = HashMap<String, Long>()
    private var disabling = false

    override fun onServiceConnected() {
        super.onServiceConnected()
        overlays = Overlays(this)
        input = InputController(this)
        Agent.control = this
        Agent.server?.let { s ->
            policy = s.currentPolicy
            overlays.setMode(s.mode)
            overlays.setLocked(s.isLocked)
        }
        Agent.startService(this)   // in case Android stopped the app: Accessibility brings it back
    }

    override fun onAccessibilityEvent(e: AccessibilityEvent) {
        val pkg = e.packageName?.toString() ?: return
        when (e.eventType) {
            AccessibilityEvent.TYPE_VIEW_CLICKED, AccessibilityEvent.TYPE_VIEW_LONG_CLICKED, AccessibilityEvent.TYPE_VIEW_SCROLLED,
            AccessibilityEvent.TYPE_VIEW_TEXT_CHANGED, AccessibilityEvent.TYPE_TOUCH_INTERACTION_START, AccessibilityEvent.TYPE_VIEW_FOCUSED ->
                lastInteraction = System.currentTimeMillis()
            AccessibilityEvent.TYPE_WINDOW_STATE_CHANGED -> {
                lastInteraction = System.currentTimeMillis()
                if (pkg != packageName && pkg != "com.android.systemui" && !isKeyboard(pkg)) {
                    if (foregroundPackage != pkg) currentSite = null
                    foregroundPackage = pkg
                    checkApp(pkg)
                }
            }
        }
        if (pkg in BROWSER_URL_BARS && pkg == foregroundPackage) checkSite(pkg)
    }

    private fun isKeyboard(pkg: String) = pkg.contains("inputmethod") || pkg.contains("keyboard") || pkg == "com.google.android.inputmethod.latin"

    // ---------- rules ----------

    private fun checkApp(pkg: String) {
        val p = policy
        if (p.blockedApps.isEmpty() || !p.blocksActive()) return
        val label = AndroidPlatform.appLabel(this, pkg)
        val hit = p.blockedApps.any { b -> b == pkg.lowercase() || b == label.lowercase() || pkg.lowercase().endsWith(".$b") }
        if (!hit) return
        performGlobalAction(GLOBAL_ACTION_HOME)
        overlays.toast("$label is blocked by your office.")
        if (throttle("app:$pkg")) Agent.server?.addAlert("app", "Closed $label (blocked app)")
    }

    private fun checkSite(pkg: String) {
        val now = SystemClock.elapsedRealtime()
        if (now - lastUrlCheck < 800) return
        lastUrlCheck = now
        val root = rootInActiveWindow ?: return
        val ids = BROWSER_URL_BARS[pkg] ?: return
        var text: String? = null
        for (id in ids) {
            val nodes = try { root.findAccessibilityNodeInfosByViewId("$pkg:id/$id") } catch (e: Exception) { null } ?: continue
            val n = nodes.firstOrNull() ?: continue
            if (n.isFocused) return   // the employee is still typing an address
            text = n.text?.toString()
            if (!text.isNullOrBlank()) break
        }
        val host = hostOf(text ?: return) ?: return
        currentSite = host
        val p = policy
        if (p.blockedSites.isEmpty() || !p.blocksActive() || !Policy.siteBlocked(host, p.blockedSites)) return
        performGlobalAction(GLOBAL_ACTION_BACK)
        main.postDelayed({ if (currentSite == host) performGlobalAction(GLOBAL_ACTION_HOME) }, 1500)
        overlays.toast("$host is blocked by your office.")
        if (throttle("site:$host")) Agent.server?.addAlert("app", "Left $host (blocked website)")
    }

    private fun throttle(k: String): Boolean {
        val now = SystemClock.elapsedRealtime()
        val last = lastBlocked[k] ?: 0L
        if (now - last < 60_000 && last != 0L) return false
        lastBlocked[k] = now
        return true
    }

    // ---------- control helpers for InputController ----------

    fun focusedEditable(): AccessibilityNodeInfo? {
        val f = findFocus(AccessibilityNodeInfo.FOCUS_INPUT) ?: return null
        return if (f.isEditable) f else null
    }

    fun setText(node: AccessibilityNodeInfo, text: String, cursor: Int) {
        val args = Bundle().apply { putCharSequence(AccessibilityNodeInfo.ACTION_ARGUMENT_SET_TEXT_CHARSEQUENCE, text) }
        node.performAction(AccessibilityNodeInfo.ACTION_SET_TEXT, args)
        val sel = Bundle().apply {
            putInt(AccessibilityNodeInfo.ACTION_ARGUMENT_SELECTION_START_INT, cursor)
            putInt(AccessibilityNodeInfo.ACTION_ARGUMENT_SELECTION_END_INT, cursor)
        }
        node.performAction(AccessibilityNodeInfo.ACTION_SET_SELECTION, sel)
    }

    fun gesture(path: Path, durationMs: Long) {
        val stroke = GestureDescription.StrokeDescription(path, 0, durationMs.coerceIn(1, 10_000))
        try { dispatchGesture(GestureDescription.Builder().addStroke(stroke).build(), null, null) } catch (_: Exception) {}
    }

    fun pressEnter(node: AccessibilityNodeInfo?) {
        if (node != null && Build.VERSION.SDK_INT >= 30) {
            if (node.performAction(AccessibilityNodeInfo.AccessibilityAction.ACTION_IME_ENTER.id)) return
        }
        node?.let {
            val t = it.text?.toString() ?: ""
            if (it.isMultiLine) setText(it, t + "\n", t.length + 1)
        }
    }

    override fun onInterrupt() {}

    override fun onUnbind(intent: android.content.Intent?): Boolean {
        disabling = true
        return super.onUnbind(intent)
    }

    override fun onDestroy() {
        if (Agent.control === this) Agent.control = null
        try { overlays.removeAll() } catch (_: Exception) {}
        if (disabling && Agent.isSetUp) Agent.server?.addAlert("tamper", "Control and app rules were turned off on this phone")
        super.onDestroy()
    }

    companion object {
        /** Address bars of the usual browsers (view ids), to apply the website rules and name sites in the work report. */
        val BROWSER_URL_BARS = mapOf(
            "com.android.chrome" to listOf("url_bar"),
            "com.chrome.beta" to listOf("url_bar"),
            "com.microsoft.emmx" to listOf("url_bar"),
            "com.brave.browser" to listOf("url_bar"),
            "com.sec.android.app.sbrowser" to listOf("location_bar_edit_text"),
            "org.mozilla.firefox" to listOf("mozac_browser_toolbar_url_view", "url_bar_title"),
            "com.opera.browser" to listOf("url_field"),
            "com.duckduckgo.mobile.android" to listOf("omnibarTextInput"),
            "com.mi.globalbrowser" to listOf("url"),
        )

        fun hostOf(text: String): String? {
            var t = text.trim().lowercase()
            if (t.isEmpty() || ' ' in t) return null
            if (!t.contains("://")) t = "https://$t"
            val h = try { URI(t).host } catch (e: Exception) { null } ?: return null
            return if ('.' in h) h.removePrefix("www.") else null
        }
    }
}

/** The admin's mouse and keyboard, turned into taps, swipes and typing. Only used in control mode. */
class InputController(private val s: ControlService) {
    private val points = ArrayList<Pair<Float, Float>>()
    private var downAt = 0L
    private var lastX = 0.5f
    private var lastY = 0.5f
    private var shift = false
    private var ctrl = false

    private fun screen(): Pair<Int, Int> = AndroidPlatform(s).screenSize()

    fun handle(m: Msg) {
        when (m.op) {
            "mouse" -> mouse(m)
            "wheel" -> wheel(m.int("d"))
            "key" -> key(m.int("vk"), m.bool("down"))
        }
    }

    private fun mouse(m: Msg) {
        val (w, h) = screen()
        val x = (m.double("x").coerceIn(0.0, 1.0) * (w - 1)).toFloat()
        val y = (m.double("y").coerceIn(0.0, 1.0) * (h - 1)).toFloat()
        lastX = x; lastY = y
        val b = m["b"] ?: "left"
        when (m["a"]) {
            "down" -> when (b) {
                "right" -> s.performGlobalAction(AccessibilityService.GLOBAL_ACTION_BACK)
                "middle" -> s.performGlobalAction(AccessibilityService.GLOBAL_ACTION_HOME)
                else -> { points.clear(); points.add(x to y); downAt = SystemClock.uptimeMillis() }
            }
            "move" -> if (downAt != 0L && points.size < 400) {
                val (px, py) = points.last()
                if (Math.hypot((x - px).toDouble(), (y - py).toDouble()) > 4) points.add(x to y)
            }
            "up" -> if (b == "left" && downAt != 0L) {
                if (points.last() != (x to y)) points.add(x to y)
                val held = SystemClock.uptimeMillis() - downAt
                downAt = 0L
                val path = Path()
                path.moveTo(points[0].first, points[0].second)
                for (i in 1 until points.size) path.lineTo(points[i].first, points[i].second)
                // A tap stays short; a press-and-hold or a drag keeps its real length so long-press and swipes work.
                val dur = if (points.size == 1) (if (held >= 450) held.coerceAtMost(1500) else 60L) else held.coerceIn(80, 3000)
                s.gesture(path, dur)
                points.clear()
            }
        }
    }

    /** One wheel notch (120) scrolls about a seventh of the screen; up = content moves down. */
    private fun wheel(d: Int) {
        if (d == 0) return
        val (_, h) = screen()
        val dist = (h / 7f) * (d / 120f).coerceIn(-5f, 5f)
        val y1 = lastY.coerceIn(h * 0.2f, h * 0.8f)
        val y2 = (y1 + dist).coerceIn(5f, h - 5f)
        val p = Path().apply { moveTo(lastX, y1); lineTo(lastX, y2) }
        s.gesture(p, 250)
    }

    private fun key(vk: Int, down: Boolean) {
        when (vk) {
            0x10, 0xA0, 0xA1 -> { shift = down; return }
            0x11, 0xA2, 0xA3, 0x5B, 0x5C -> {
                // The Windows key (or Command, sent by a Mac admin as Ctrl) goes home on its own; held with a letter it is a shortcut.
                ctrl = down
                return
            }
        }
        if (!down) return
        val node = s.focusedEditable()
        if (ctrl && node != null) {
            when (vk) {
                0x41 -> { val t = node.text?.toString() ?: ""; selectRange(node, 0, t.length) }
                0x43 -> node.performAction(AccessibilityNodeInfo.ACTION_COPY)
                0x56 -> node.performAction(AccessibilityNodeInfo.ACTION_PASTE)
                0x58 -> node.performAction(AccessibilityNodeInfo.ACTION_CUT)
            }
            return
        }
        when (vk) {
            0x1B -> s.performGlobalAction(AccessibilityService.GLOBAL_ACTION_BACK)            // Esc
            0x24 -> s.performGlobalAction(AccessibilityService.GLOBAL_ACTION_HOME)            // Home
            0x5D -> s.performGlobalAction(AccessibilityService.GLOBAL_ACTION_RECENTS)         // Menu key
            0x0D -> s.pressEnter(node)
            0x08 -> node?.let { backspace(it) }
            0x2E -> node?.let { delete(it) }
            0x25 -> node?.let { moveCursor(it, -1) }
            0x27 -> node?.let { moveCursor(it, +1) }
            else -> {
                val ch = charFor(vk, shift) ?: return
                node?.let { insert(it, ch.toString()) }
            }
        }
    }

    private fun text(n: AccessibilityNodeInfo): String {
        if (Build.VERSION.SDK_INT >= 26 && n.isShowingHintText) return ""
        return n.text?.toString() ?: ""
    }

    private fun selection(n: AccessibilityNodeInfo, len: Int): Pair<Int, Int> {
        var a = n.textSelectionStart
        var b = n.textSelectionEnd
        if (a < 0 || b < 0) { a = len; b = len }
        return minOf(a, b).coerceIn(0, len) to maxOf(a, b).coerceIn(0, len)
    }

    private fun insert(n: AccessibilityNodeInfo, s0: String) {
        val t = text(n)
        val (a, b) = selection(n, t.length)
        s.setText(n, t.substring(0, a) + s0 + t.substring(b), a + s0.length)
    }

    private fun backspace(n: AccessibilityNodeInfo) {
        val t = text(n)
        val (a, b) = selection(n, t.length)
        if (a != b) s.setText(n, t.substring(0, a) + t.substring(b), a)
        else if (a > 0) s.setText(n, t.substring(0, a - 1) + t.substring(a), a - 1)
    }

    private fun delete(n: AccessibilityNodeInfo) {
        val t = text(n)
        val (a, b) = selection(n, t.length)
        if (a != b) s.setText(n, t.substring(0, a) + t.substring(b), a)
        else if (a < t.length) s.setText(n, t.substring(0, a) + t.substring(a + 1), a)
    }

    private fun moveCursor(n: AccessibilityNodeInfo, d: Int) {
        val t = text(n)
        val (a, _) = selection(n, t.length)
        val c = (a + d).coerceIn(0, t.length)
        selectRange(n, c, c)
    }

    private fun selectRange(n: AccessibilityNodeInfo, a: Int, b: Int) {
        val sel = Bundle().apply {
            putInt(AccessibilityNodeInfo.ACTION_ARGUMENT_SELECTION_START_INT, a)
            putInt(AccessibilityNodeInfo.ACTION_ARGUMENT_SELECTION_END_INT, b)
        }
        n.performAction(AccessibilityNodeInfo.ACTION_SET_SELECTION, sel)
    }

    companion object {
        /** Windows virtual-key codes to characters (US keyboard layout, like the admin apps send). */
        fun charFor(vk: Int, shift: Boolean): Char? {
            if (vk in 0x41..0x5A) return if (shift) vk.toChar() else (vk + 32).toChar()
            if (vk in 0x30..0x39) return if (shift) ")!@#$%^&*("[vk - 0x30] else vk.toChar()
            if (vk in 0x60..0x69) return ('0' + (vk - 0x60))
            return when (vk) {
                0x20 -> ' '
                0x6A -> '*'; 0x6B -> '+'; 0x6D -> '-'; 0x6E -> '.'; 0x6F -> '/'
                0xBA -> if (shift) ':' else ';'
                0xBB -> if (shift) '+' else '='
                0xBC -> if (shift) '<' else ','
                0xBD -> if (shift) '_' else '-'
                0xBE -> if (shift) '>' else '.'
                0xBF -> if (shift) '?' else '/'
                0xC0 -> if (shift) '~' else '`'
                0xDB -> if (shift) '{' else '['
                0xDC -> if (shift) '|' else '\\'
                0xDD -> if (shift) '}' else ']'
                0xDE -> if (shift) '"' else '\''
                else -> null
            }
        }
    }
}
