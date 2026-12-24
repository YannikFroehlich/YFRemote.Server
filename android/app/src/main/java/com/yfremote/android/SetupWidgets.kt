package com.yfremote.android

import android.app.Dialog
import android.content.res.ColorStateList
import android.graphics.Color
import android.graphics.drawable.ColorDrawable
import android.graphics.drawable.GradientDrawable
import android.graphics.drawable.InsetDrawable
import android.graphics.drawable.RippleDrawable
import android.graphics.drawable.StateListDrawable
import android.os.Build
import android.util.TypedValue
import android.view.View
import android.view.ViewGroup
import android.view.Window
import android.view.WindowManager
import android.widget.Button
import android.widget.EditText
import android.widget.LinearLayout
import android.widget.TextView
import androidx.core.content.ContextCompat

// Bausteine, aus denen die Seiten der SetupActivity bestehen.

internal fun SetupActivity.card(title: String): LinearLayout = column().apply {
    background = GradientDrawable().apply {
        cornerRadius = dp(24).toFloat()
        setColor(color(R.color.brand_surface))
        setStroke(dp(1), color(R.color.brand_surface_stroke))
    }
    setPadding(dp(20), dp(18), dp(20), dp(20))
    layoutParams = LinearLayout.LayoutParams(
        ViewGroup.LayoutParams.MATCH_PARENT,
        ViewGroup.LayoutParams.WRAP_CONTENT,
    ).apply { bottomMargin = dp(16) }
    layoutTransition = smoothResize()

    addView(
        TextView(this@card).apply {
            text = title
            setTextSize(TypedValue.COMPLEX_UNIT_SP, 17f)
            typeface = mediumFont
            setTextColor(color(R.color.brand_text))
            setPadding(0, 0, 0, dp(12))
        },
    )
}

internal fun SetupActivity.primaryButton(text: String, onClick: () -> Unit): Button = styledButton(
    text,
    GradientDrawable(
        GradientDrawable.Orientation.LEFT_RIGHT,
        intArrayOf(color(R.color.brand_accent), color(R.color.brand_accent_deep)),
    ),
    color(R.color.brand_background),
    onClick,
)

internal fun SetupActivity.secondaryButton(text: String, onClick: () -> Unit): Button = styledButton(
    text,
    GradientDrawable().apply { setColor(color(R.color.brand_surface_high)) },
    color(R.color.brand_text),
    onClick,
)

internal fun SetupActivity.styledButton(
    text: String,
    fill: GradientDrawable,
    textColor: Int,
    onClick: () -> Unit,
): Button = Button(this).apply {
    this.text = text
    isAllCaps = false
    setTextSize(TypedValue.COMPLEX_UNIT_SP, 15f)
    typeface = mediumFont
    setTextColor(textColor)
    // Ripple statt Farbwechsel beim Druecken; die Pillenform des Hintergrunds begrenzt sie.
    background = RippleDrawable(
        ColorStateList.valueOf(withAlpha(Color.WHITE, 0x33)),
        fill.apply { cornerRadius = dp(24).toFloat() },
        null,
    )
    // Das Material-Theme hebt Buttons per Elevation-Animation an - zusammen mit einem
    // eigenen Hintergrund sieht das nach abgeschnittenem Schatten aus.
    stateListAnimator = null
    layoutParams = LinearLayout.LayoutParams(
        ViewGroup.LayoutParams.MATCH_PARENT,
        dp(48),
    ).apply { topMargin = dp(8) }
    setOnClickListener { onClick() }
    pressScale()
}

internal fun SetupActivity.mutedText(): TextView = TextView(this).apply {
    setTextSize(TypedValue.COMPLEX_UNIT_SP, 14f)
    setTextColor(color(R.color.brand_text_muted))
}

internal fun SetupActivity.textInput(hint: String): EditText = EditText(this).apply {
    fun box(stroke: Int) = GradientDrawable().apply {
        cornerRadius = dp(16).toFloat()
        setColor(color(R.color.brand_background))
        setStroke(dp(if (stroke == color(R.color.brand_accent)) 2 else 1), stroke)
    }

    this.hint = hint
    setSingleLine()
    setTextSize(TypedValue.COMPLEX_UNIT_SP, 15f)
    setTextColor(color(R.color.brand_text))
    setHintTextColor(color(R.color.brand_text_muted))
    background = StateListDrawable().apply {
        addState(intArrayOf(android.R.attr.state_focused), box(color(R.color.brand_accent)))
        addState(intArrayOf(), box(color(R.color.brand_surface_stroke)))
        // Der Akzentrahmen blendet beim Fokus weich ein.
        setEnterFadeDuration(200)
        setExitFadeDuration(200)
    }
    setPadding(dp(14), 0, dp(14), 0)
    layoutParams = LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, dp(48)).apply {
        topMargin = dp(8)
    }
}

internal fun SetupActivity.column(): LinearLayout =
    LinearLayout(this).apply { orientation = LinearLayout.VERTICAL }

// Eigener Dialog statt AlertDialog: der kommt im grauen System-Look und passt nicht zu den
// Karten und Buttons der App.
internal fun SetupActivity.showDialog(dialog: Dialog, content: View) {
    dialog.requestWindowFeature(Window.FEATURE_NO_TITLE)
    dialog.setContentView(content)
    dialog.window?.apply {
        // Der Abstand zum Bildschirmrand kommt aus dem Hintergrund, so wie beim System-Dialog.
        setBackgroundDrawable(InsetDrawable(ColorDrawable(Color.TRANSPARENT), dp(20)))
        setWindowAnimations(R.style.DialogAnimation)
        // Ab Android 12 verschwimmt die App dahinter, sofern das Geraet Unschaerfe unterstuetzt.
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) {
            addFlags(WindowManager.LayoutParams.FLAG_BLUR_BEHIND)
            attributes = attributes.apply { blurBehindRadius = dp(24) }
        }
    }
    dialog.show()
    dialog.window?.setLayout(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT)
}

internal fun SetupActivity.color(id: Int): Int = ContextCompat.getColor(this, id)

internal fun SetupActivity.withAlpha(color: Int, alpha: Int): Int = (color and 0x00FFFFFF) or (alpha shl 24)

internal fun SetupActivity.dp(value: Int): Int = (value * resources.displayMetrics.density).toInt()
