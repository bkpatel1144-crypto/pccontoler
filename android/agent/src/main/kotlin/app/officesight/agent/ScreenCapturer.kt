package app.officesight.agent

import android.content.Context
import android.graphics.Bitmap
import android.graphics.PixelFormat
import android.hardware.display.DisplayManager
import android.hardware.display.VirtualDisplay
import android.media.Image
import android.media.ImageReader
import android.media.projection.MediaProjection
import android.os.Build
import android.os.Handler
import android.os.HandlerThread
import android.util.DisplayMetrics
import android.view.Display
import android.view.WindowManager
import app.officesight.core.Capture
import java.io.ByteArrayOutputStream

/** The screen as pictures, while the employee allows screen viewing (Android shows its own screen-sharing sign too). */
class ScreenCapturer(private val ctx: Context, private val projection: MediaProjection, private val onStopped: () -> Unit) {
    private val thread = HandlerThread("OfficeSight capture").apply { start() }
    private val handler = Handler(thread.looper)
    private val lock = Any()
    private var reader: ImageReader? = null
    private var display: VirtualDisplay? = null
    private var width = 0
    private var height = 0
    private var latest: Image? = null
    private var cached: Bitmap? = null
    @Volatile private var stopped = false
    private val dm = ctx.getSystemService(Context.DISPLAY_SERVICE) as DisplayManager

    private val displayListener = object : DisplayManager.DisplayListener {
        override fun onDisplayAdded(displayId: Int) {}
        override fun onDisplayRemoved(displayId: Int) {}
        override fun onDisplayChanged(displayId: Int) {
            if (displayId == Display.DEFAULT_DISPLAY) handler.post { resizeIfRotated() }
        }
    }

    init {
        projection.registerCallback(object : MediaProjection.Callback() {
            override fun onStop() { stop(); onStopped() }
        }, handler)
        val (w, h, dpi) = targetSize()
        width = w; height = h
        val r = newReader(w, h)
        reader = r
        display = projection.createVirtualDisplay("OfficeSight", w, h, dpi, DisplayManager.VIRTUAL_DISPLAY_FLAG_AUTO_MIRROR, r.surface, null, handler)
        dm.registerDisplayListener(displayListener, handler)
    }

    /** Real screen size scaled so the long side is at most 1920 pixels. */
    private fun targetSize(): Triple<Int, Int, Int> {
        val wm = ctx.getSystemService(Context.WINDOW_SERVICE) as WindowManager
        val w: Int
        val h: Int
        val dpi: Int
        if (Build.VERSION.SDK_INT >= 30) {
            val b = wm.maximumWindowMetrics.bounds
            w = b.width(); h = b.height()
            dpi = ctx.resources.displayMetrics.densityDpi
        } else {
            val m = DisplayMetrics()
            @Suppress("DEPRECATION")
            wm.defaultDisplay.getRealMetrics(m)
            w = m.widthPixels; h = m.heightPixels; dpi = m.densityDpi
        }
        val s = minOf(1.0, 1920.0 / maxOf(w, h))
        return Triple(((w * s).toInt() / 2) * 2, ((h * s).toInt() / 2) * 2, (dpi * s).toInt().coerceAtLeast(120))
    }

    private fun newReader(w: Int, h: Int): ImageReader {
        val r = ImageReader.newInstance(w, h, PixelFormat.RGBA_8888, 2)
        r.setOnImageAvailableListener({ ir ->
            val img = try { ir.acquireLatestImage() } catch (e: Exception) { null } ?: return@setOnImageAvailableListener
            synchronized(lock) { latest?.close(); latest = img }
        }, handler)
        return r
    }

    private fun resizeIfRotated() {
        if (stopped) return
        val (w, h, dpi) = targetSize()
        if (w == width && h == height) return
        synchronized(lock) {
            latest?.close(); latest = null
            cached = null
            width = w; height = h
            val old = reader
            val r = newReader(w, h)
            reader = r
            display?.resize(w, h, dpi)
            display?.surface = r.surface
            old?.close()
        }
    }

    val size: Pair<Int, Int> get() = synchronized(lock) { width to height }

    /** The newest picture, scaled to at most [maxWidth] pixels wide, as JPEG. */
    fun frame(maxWidth: Int, quality: Int): Capture {
        val bmp = synchronized(lock) {
            val img = latest
            if (img != null) {
                latest = null
                try {
                    val plane = img.planes[0]
                    val rowPixels = plane.rowStride / plane.pixelStride
                    val full = Bitmap.createBitmap(rowPixels, img.height, Bitmap.Config.ARGB_8888)
                    full.copyPixelsFromBuffer(plane.buffer)
                    val cropped = if (rowPixels != img.width) Bitmap.createBitmap(full, 0, 0, img.width, img.height).also { full.recycle() } else full
                    cached?.recycle()
                    cached = cropped
                } catch (_: Exception) {
                } finally {
                    img.close()
                }
            }
            cached?.let { it.copy(Bitmap.Config.ARGB_8888, false) }
        } ?: return Capture(null, 0, 0, "screen-starting")
        val w = minOf(maxWidth, bmp.width)
        val h = (bmp.height.toLong() * w / bmp.width).toInt().coerceAtLeast(1)
        val scaled = if (w != bmp.width) Bitmap.createScaledBitmap(bmp, w, h, true) else bmp
        val out = ByteArrayOutputStream()
        scaled.compress(Bitmap.CompressFormat.JPEG, quality, out)
        if (scaled !== bmp) scaled.recycle()
        bmp.recycle()
        return Capture(out.toByteArray(), w, h)
    }

    fun stop() {
        if (stopped) return
        stopped = true
        try { dm.unregisterDisplayListener(displayListener) } catch (_: Exception) {}
        synchronized(lock) {
            latest?.close(); latest = null
            cached?.recycle(); cached = null
        }
        try { display?.release() } catch (_: Exception) {}
        try { reader?.close() } catch (_: Exception) {}
        try { projection.stop() } catch (_: Exception) {}
        thread.quitSafely()
    }
}
