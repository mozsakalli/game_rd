package com.digitoy.client

import android.app.Activity
import android.app.Dialog
import android.content.ClipData
import android.content.ClipboardManager
import android.content.Context
import android.content.res.AssetManager
import android.graphics.Color
import android.graphics.drawable.ColorDrawable
import android.opengl.GLSurfaceView
import android.os.Build
import android.os.Bundle
import android.text.Editable
import android.text.InputFilter
import android.text.InputType
import android.text.TextWatcher
import android.view.Gravity
import android.view.MotionEvent
import android.view.View
import android.view.Window
import android.view.WindowInsets
import android.view.WindowInsetsController
import android.view.WindowManager
import android.view.inputmethod.EditorInfo
import android.view.inputmethod.InputMethodManager
import android.widget.Button
import android.widget.EditText
import android.widget.LinearLayout
import javax.microedition.khronos.egl.EGLConfig
import javax.microedition.khronos.opengles.GL10

// DigitoyClient Android host: GLSurfaceView (EGL/GLES3, depth/stencil=0, adjustNothing) +
// Klavye ustune yapisik native Dialog input bar (Unity TouchScreenKeyboard yontemi — tum OEM'lerde %100).
class MainActivity : Activity() {
    companion object {
        init {
            System.loadLibrary("digitoyclient")
        }

        const val TOUCH_DOWN = 0
        const val TOUCH_MOVE = 1
        const val TOUCH_UP = 2
        const val TOUCH_CANCEL = 3

        @Volatile private var instance: MainActivity? = null

        @JvmStatic external fun nativeInit(appContext: Context, assets: AssetManager, filesDir: String, w: Int, h: Int, density: Float)
        @JvmStatic external fun nativeResize(w: Int, h: Int)
        @JvmStatic external fun nativeFrame()
        @JvmStatic external fun nativeTouch(action: Int, x: Float, y: Float)
        @JvmStatic external fun nativeLifecycle(resumed: Boolean)
        @JvmStatic external fun nativeInputChanged(text: String)
        @JvmStatic external fun nativeInputSubmit(text: String)
        @JvmStatic external fun nativeInputDismiss()

        @JvmStatic fun showKeyboard(value: String, placeholder: String, inputType: String, enterHint: String, submitLabel: String, maxLen: Int) {
            instance?.runOnUiThread {
                instance?.showInputDialogUi(value, placeholder, inputType, enterHint, submitLabel, maxLen)
            }
        }

        @JvmStatic fun hideKeyboard() {
            instance?.runOnUiThread {
                instance?.hideInputDialogUi()
            }
        }

        @JvmStatic fun copyText(text: String) {
            instance?.runOnUiThread {
                val act = instance ?: return@runOnUiThread
                val cm = act.getSystemService(Context.CLIPBOARD_SERVICE) as? ClipboardManager
                cm?.setPrimaryClip(ClipData.newPlainText("digitoy", text))
            }
        }

        @JvmStatic fun readClipboardText(): String {
            val act = instance ?: return ""
            val latch = java.util.concurrent.CountDownLatch(1)
            var result = ""
            act.runOnUiThread {
                try {
                    val cm = act.getSystemService(Context.CLIPBOARD_SERVICE) as? ClipboardManager
                    val clip = cm?.primaryClip
                    if (clip != null && clip.itemCount > 0) {
                        result = clip.getItemAt(0).coerceToText(act)?.toString() ?: ""
                    }
                } catch (_: Throwable) {}
                latch.countDown()
            }
            try { latch.await(500, java.util.concurrent.TimeUnit.MILLISECONDS) } catch (_: Throwable) {}
            return result
        }
    }

    private lateinit var glView: ClientGlView
    private var inputDialog: Dialog? = null
    private var submittedFlag = false

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        instance = this
        window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
        hideSystemBars()
        glView = ClientGlView(this)
        setContentView(glView)
    }

    private fun showInputDialogUi(value: String, placeholder: String, inputType: String, enterHint: String, submitLabel: String, maxLen: Int) {
        hideInputDialogUi()
        submittedFlag = false

        val dp = resources.displayMetrics.density
        val dlg = Dialog(this)
        dlg.requestWindowFeature(Window.FEATURE_NO_TITLE)
        dlg.setCanceledOnTouchOutside(true)

        val bar = LinearLayout(this).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
            setBackgroundColor(Color.parseColor("#F0121A18"))
            setPadding((10 * dp).toInt(), (8 * dp).toInt(), (10 * dp).toInt(), (8 * dp).toInt())
        }

        val editText = EditText(this).apply {
            setSingleLine(true)
            setTextColor(Color.WHITE)
            setHintTextColor(Color.parseColor("#99FFFFFF"))
            setBackgroundColor(Color.parseColor("#33FFFFFF"))
            setPadding((10 * dp).toInt(), (8 * dp).toInt(), (10 * dp).toInt(), (8 * dp).toInt())
            hint = placeholder
            this.inputType = when (inputType) {
                "password" -> InputType.TYPE_CLASS_TEXT or InputType.TYPE_TEXT_VARIATION_PASSWORD
                "number" -> InputType.TYPE_CLASS_NUMBER or InputType.TYPE_NUMBER_FLAG_DECIMAL or InputType.TYPE_NUMBER_FLAG_SIGNED
                else -> InputType.TYPE_CLASS_TEXT or InputType.TYPE_TEXT_FLAG_NO_SUGGESTIONS
            }
            val actionFlag = when (enterHint) {
                "send" -> EditorInfo.IME_ACTION_SEND
                "search" -> EditorInfo.IME_ACTION_SEARCH
                "go" -> EditorInfo.IME_ACTION_GO
                "next" -> EditorInfo.IME_ACTION_NEXT
                else -> EditorInfo.IME_ACTION_DONE
            }
            imeOptions = actionFlag or EditorInfo.IME_FLAG_NO_EXTRACT_UI
            if (maxLen > 0) filters = arrayOf(InputFilter.LengthFilter(maxLen))
            setText(value)
            setSelection(text?.length ?: 0)
        }

        val submitBtn = Button(this).apply {
            text = submitLabel.ifEmpty { "OK" }
            setTextColor(Color.WHITE)
            setBackgroundColor(Color.parseColor("#24A852"))
            setOnClickListener {
                submittedFlag = true
                val txt = editText.text?.toString() ?: ""
                hideInputDialogUi()
                glView.queueEvent { nativeInputSubmit(txt) }
            }
        }

        editText.addTextChangedListener(object : TextWatcher {
            override fun beforeTextChanged(s: CharSequence?, start: Int, count: Int, after: Int) {}
            override fun onTextChanged(s: CharSequence?, start: Int, before: Int, count: Int) {}
            override fun afterTextChanged(s: Editable?) {
                val txt = s?.toString() ?: ""
                glView.queueEvent { nativeInputChanged(txt) }
            }
        })
        editText.setOnEditorActionListener { _, _, _ ->
            submittedFlag = true
            val txt = editText.text?.toString() ?: ""
            hideInputDialogUi()
            glView.queueEvent { nativeInputSubmit(txt) }
            true
        }

        bar.addView(editText, LinearLayout.LayoutParams(0, LinearLayout.LayoutParams.WRAP_CONTENT, 1f).apply {
            marginEnd = (8 * dp).toInt()
        })
        bar.addView(submitBtn, LinearLayout.LayoutParams(LinearLayout.LayoutParams.WRAP_CONTENT, LinearLayout.LayoutParams.WRAP_CONTENT))

        dlg.setContentView(bar)
        dlg.window?.let { w ->
            w.setBackgroundDrawable(ColorDrawable(Color.TRANSPARENT))
            w.clearFlags(WindowManager.LayoutParams.FLAG_DIM_BEHIND)
            w.setLayout(WindowManager.LayoutParams.MATCH_PARENT, WindowManager.LayoutParams.WRAP_CONTENT)
            w.setGravity(Gravity.BOTTOM)
            @Suppress("DEPRECATION")
            w.setSoftInputMode(WindowManager.LayoutParams.SOFT_INPUT_ADJUST_RESIZE or WindowManager.LayoutParams.SOFT_INPUT_STATE_ALWAYS_VISIBLE)
        }
        dlg.setOnDismissListener {
            if (!submittedFlag) {
                glView.queueEvent { nativeInputDismiss() }
            }
            inputDialog = null
            hideSystemBars()
        }

        inputDialog = dlg
        dlg.show()
        editText.requestFocus()
        editText.post {
            val imm = getSystemService(Context.INPUT_METHOD_SERVICE) as? InputMethodManager
            imm?.showSoftInput(editText, InputMethodManager.SHOW_IMPLICIT)
        }
    }

    private fun hideInputDialogUi() {
        inputDialog?.let { dlg ->
            if (dlg.isShowing) {
                try { dlg.dismiss() } catch (_: Exception) {}
            }
        }
        inputDialog = null
        hideSystemBars()
    }

    override fun onResume() {
        super.onResume()
        hideSystemBars()
        glView.onResume()
        glView.queueEvent { nativeLifecycle(true) }
    }

    override fun onPause() {
        glView.queueEvent { nativeLifecycle(false) }
        glView.onPause()
        super.onPause()
    }

    override fun onWindowFocusChanged(hasFocus: Boolean) {
        super.onWindowFocusChanged(hasFocus)
        if (hasFocus) hideSystemBars()
    }

    override fun onDestroy() {
        super.onDestroy()
        android.os.Process.killProcess(android.os.Process.myPid())
    }

    @Suppress("DEPRECATION")
    private fun hideSystemBars() {
        if (Build.VERSION.SDK_INT >= 30) {
            window.setDecorFitsSystemWindows(false)
            window.insetsController?.let {
                it.hide(WindowInsets.Type.systemBars())
                it.systemBarsBehavior = WindowInsetsController.BEHAVIOR_SHOW_TRANSIENT_BARS_BY_SWIPE
            }
        } else {
            window.decorView.systemUiVisibility = (View.SYSTEM_UI_FLAG_IMMERSIVE_STICKY
                or View.SYSTEM_UI_FLAG_LAYOUT_STABLE or View.SYSTEM_UI_FLAG_LAYOUT_HIDE_NAVIGATION
                or View.SYSTEM_UI_FLAG_LAYOUT_FULLSCREEN or View.SYSTEM_UI_FLAG_HIDE_NAVIGATION
                or View.SYSTEM_UI_FLAG_FULLSCREEN)
        }
    }

    private class ClientGlView(context: Context) : GLSurfaceView(context) {
        private val density = resources.displayMetrics.density
        @Volatile private var ready = false

        init {
            setEGLContextClientVersion(3)
            // 2D UI: 0 depth, 0 stencil -> Mali/Adreno tile bant genisliginde ciddi tasarruf
            setEGLConfigChooser(8, 8, 8, 8, 0, 0)
            preserveEGLContextOnPause = true
            setRenderer(ClientRenderer())
            renderMode = RENDERMODE_CONTINUOUSLY
        }

        override fun onTouchEvent(e: MotionEvent): Boolean {
            if (!ready) return true
            val act = when (e.actionMasked) {
                MotionEvent.ACTION_DOWN, MotionEvent.ACTION_POINTER_DOWN -> TOUCH_DOWN
                MotionEvent.ACTION_MOVE -> TOUCH_MOVE
                MotionEvent.ACTION_UP, MotionEvent.ACTION_POINTER_UP -> TOUCH_UP
                MotionEvent.ACTION_CANCEL -> TOUCH_CANCEL
                else -> return true
            }
            val idx = if (act == TOUCH_MOVE) 0 else e.actionIndex
            if (idx >= e.pointerCount) return true
            val px = e.getX(idx)
            val py = e.getY(idx)
            queueEvent { nativeTouch(act, px, py) }
            return true
        }

        private inner class ClientRenderer : Renderer {
            override fun onSurfaceCreated(gl: GL10?, config: EGLConfig?) {}

            override fun onSurfaceChanged(gl: GL10?, width: Int, height: Int) {
                if (!ready) {
                    com.digitoy.host.Music.assets = context.assets
                    com.digitoy.host.Prefs.init(context)
                    nativeInit(context.applicationContext, context.assets, context.filesDir.absolutePath, width, height, density)
                    ready = true
                } else {
                    nativeResize(width, height)
                }
            }

            override fun onDrawFrame(gl: GL10?) {
                if (ready) nativeFrame()
            }
        }
    }
}
