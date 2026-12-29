package com.windock.app

import android.view.View
import androidx.core.graphics.Insets
import androidx.core.view.ViewCompat
import androidx.core.view.WindowInsetsCompat

/** Keeps everything inside [root] clear of system bars, the camera cutout and the keyboard. */
internal fun keepClearOfEdges(root: View) {
    val edges = WindowInsetsCompat.Type.systemBars() or WindowInsetsCompat.Type.displayCutout()
    val keyboard = WindowInsetsCompat.Type.ime()
    ViewCompat.setOnApplyWindowInsetsListener(root) { view, insets ->
        val safe = insets.getInsets(edges)
        view.setPadding(safe.left, safe.top, safe.right, maxOf(safe.bottom, insets.getInsets(keyboard).bottom))
        // Newer WebViews pass these on to the page, which then left the same space a second time.
        // Zero them instead of consuming the event, or the WebView keeps its last values.
        WindowInsetsCompat.Builder(insets).setInsets(edges or keyboard, Insets.NONE).setDisplayCutout(null).build()
    }
}
