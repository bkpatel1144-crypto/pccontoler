package app.officesight.agent

import android.annotation.SuppressLint
import android.content.Context
import android.graphics.Color
import android.graphics.PixelFormat
import android.graphics.Typeface
import android.graphics.drawable.GradientDrawable
import android.os.Handler
import android.os.Looper
import android.util.TypedValue
import android.view.Gravity
import android.view.View
import android.view.WindowManager
import android.widget.Button
import android.widget.LinearLayout
import android.widget.TextView

/**
 * What the employee sees on top of every app: the black "viewing" notice, the red "controlling" notice,
 * the lock screen, messages and short rule notices. Drawn by the Accessibility part of the app.
 */
class Overlays(private val ctx: Context) {
    private val wm = ctx.getSystemService(Context.WINDOW_SERVICE) as WindowManager
    private val main = Handler(Looper.getMainLooper())
    private var banner: View? = null
    private var lock: View? = null
    private var message: View? = null
    private var toast: View? = null

    private fun dp(v: Float) = TypedValue.applyDimension(TypedValue.COMPLEX_UNIT_DIP, v, ctx.resources.displayMetrics).toInt()

    private fun params(w: Int, h: Int, touchable: Boolean, gravity: Int) = WindowManager.LayoutParams(
        w, h, WindowManager.LayoutParams.TYPE_ACCESSIBILITY_OVERLAY,
        (if (touchable) 0 else WindowManager.LayoutParams.FLAG_NOT_TOUCHABLE) or
            WindowManager.LayoutParams.FLAG_NOT_FOCUSABLE or WindowManager.LayoutParams.FLAG_LAYOUT_IN_SCREEN or
            WindowManager.LayoutParams.FLAG_NOT_TOUCH_MODAL,
        PixelFormat.TRANSLUCENT,
    ).apply { this.gravity = gravity }

    private fun add(v: View, p: WindowManager.LayoutParams): View? = try { wm.addView(v, p); v } catch (e: Exception) { null }
    private fun remove(v: View?) { if (v != null) try { wm.removeView(v) } catch (_: Exception) {} }

    private fun rounded(color: Int, radius: Float) = GradientDrawable().apply { setColor(color); cornerRadius = dp(radius).toFloat() }

    /** Black while the office views the screen, red while it controls the phone. Never hidden while either is going on. */
    fun setMode(mode: String) = main.post {
        remove(banner); banner = null
        if (mode != "view" && mode != "control") return@post
        val control = mode == "control"
        val tv = TextView(ctx).apply {
            text = if (control) "●  Your office is controlling this phone" else "●  Your office is viewing this screen"
            setTextColor(Color.WHITE)
            textSize = 13f
            typeface = Typeface.DEFAULT_BOLD
            setPadding(dp(16f), dp(8f), dp(16f), dp(8f))
            background = rounded(if (control) Color.rgb(196, 43, 28) else Color.rgb(24, 24, 27), 999f)
            elevation = dp(6f).toFloat()
        }
        val p = params(WindowManager.LayoutParams.WRAP_CONTENT, WindowManager.LayoutParams.WRAP_CONTENT, false, Gravity.TOP or Gravity.CENTER_HORIZONTAL)
        p.y = dp(36f)
        banner = add(tv, p)
    }

    /** Full-screen lock from the office; only the office can unlock it. */
    @SuppressLint("ClickableViewAccessibility")
    fun setLocked(on: Boolean) = main.post {
        remove(lock); lock = null
        if (!on) return@post
        val box = LinearLayout(ctx).apply {
            orientation = LinearLayout.VERTICAL
            gravity = Gravity.CENTER
            setBackgroundColor(Color.rgb(9, 9, 11))
            setPadding(dp(32f), dp(32f), dp(32f), dp(32f))
            setOnTouchListener { _, _ -> true }   // touches stay on the lock screen
        }
        box.addView(TextView(ctx).apply {
            text = "🔒"
            textSize = 48f
            gravity = Gravity.CENTER
        })
        box.addView(TextView(ctx).apply {
            text = "This phone is locked by your office"
            setTextColor(Color.WHITE)
            textSize = 22f
            typeface = Typeface.DEFAULT_BOLD
            gravity = Gravity.CENTER
            setPadding(0, dp(16f), 0, dp(8f))
        })
        box.addView(TextView(ctx).apply {
            text = "Please speak to your manager. Your work is safe and will be here when it's unlocked."
            setTextColor(Color.rgb(212, 212, 216))
            textSize = 15f
            gravity = Gravity.CENTER
        })
        lock = add(box, params(WindowManager.LayoutParams.MATCH_PARENT, WindowManager.LayoutParams.MATCH_PARENT, true, Gravity.CENTER))
        // Keep the notice on top of the lock screen.
        banner?.let { b -> val lp = b.layoutParams as? WindowManager.LayoutParams; remove(b); if (lp != null) banner = add(b, lp) }
    }

    fun showMessage(text: String) = main.post {
        remove(message); message = null
        val card = LinearLayout(ctx).apply {
            orientation = LinearLayout.VERTICAL
            background = rounded(Color.WHITE, 20f)
            elevation = dp(12f).toFloat()
            setPadding(dp(24f), dp(20f), dp(24f), dp(12f))
        }
        card.addView(TextView(ctx).apply {
            this.text = "Message from your office"
            setTextColor(Color.rgb(110, 110, 118))
            textSize = 13f
        })
        card.addView(TextView(ctx).apply {
            this.text = text
            setTextColor(Color.rgb(24, 24, 27))
            textSize = 17f
            setPadding(0, dp(8f), 0, dp(12f))
        })
        card.addView(Button(ctx).apply {
            this.text = "OK"
            setOnClickListener { remove(message); message = null }
        }, LinearLayout.LayoutParams(LinearLayout.LayoutParams.WRAP_CONTENT, LinearLayout.LayoutParams.WRAP_CONTENT).apply { gravity = Gravity.END })
        val w = (ctx.resources.displayMetrics.widthPixels * 0.86).toInt()
        message = add(card, params(w, WindowManager.LayoutParams.WRAP_CONTENT, true, Gravity.CENTER))
    }

    /** A short notice at the bottom (rules). */
    fun toast(text: String) = main.post {
        remove(toast)
        val tv = TextView(ctx).apply {
            this.text = text
            setTextColor(Color.WHITE)
            textSize = 14f
            setPadding(dp(18f), dp(12f), dp(18f), dp(12f))
            background = rounded(Color.rgb(24, 24, 27), 14f)
        }
        val p = params(WindowManager.LayoutParams.WRAP_CONTENT, WindowManager.LayoutParams.WRAP_CONTENT, false, Gravity.BOTTOM or Gravity.CENTER_HORIZONTAL)
        p.y = dp(96f)
        val v = add(tv, p)
        toast = v
        main.postDelayed({ if (toast === v) { remove(v); toast = null } }, 3500)
    }

    fun removeAll() {
        remove(banner); remove(lock); remove(message); remove(toast)
        banner = null; lock = null; message = null; toast = null
    }
}
