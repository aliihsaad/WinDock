package com.windock.app

import android.view.View
import android.widget.FrameLayout
import androidx.core.graphics.Insets
import androidx.core.view.ViewCompat
import androidx.core.view.WindowInsetsCompat
import androidx.core.view.WindowInsetsCompat.Type
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.filters.SdkSuppress
import androidx.test.platform.app.InstrumentationRegistry
import org.junit.Assert.assertEquals
import org.junit.Test
import org.junit.runner.RunWith

/** The page is told about screen edges too, so space the app already left must not reach it again. */
@RunWith(AndroidJUnit4::class)
class EdgeInsetsTest {
    private val instrumentation = InstrumentationRegistry.getInstrumentation()

    /**
     * Sends [insets] through a padded root and returns its padding and what its child still sees:
     * null if it hears nothing, because Android before 11 stops once no space is left to report.
     */
    private fun send(insets: WindowInsetsCompat): Pair<Insets, WindowInsetsCompat?> {
        var seen: WindowInsetsCompat? = null
        lateinit var root: FrameLayout
        instrumentation.runOnMainSync {
            root = FrameLayout(instrumentation.targetContext)
            val page = View(instrumentation.targetContext).also(root::addView)
            ViewCompat.setOnApplyWindowInsetsListener(page) { _, received -> received.also { seen = it } }
            keepClearOfEdges(root)
            ViewCompat.dispatchApplyWindowInsets(root, insets)
        }
        return Insets.of(root.paddingLeft, root.paddingTop, root.paddingRight, root.paddingBottom) to seen
    }

    @Test fun leavesSpaceForSystemBarsOnlyOnce() {
        val (padding, page) = send(WindowInsetsCompat.Builder()
            .setInsets(Type.statusBars(), Insets.of(0, 53, 0, 0))
            .setInsets(Type.navigationBars(), Insets.of(0, 0, 0, 30)).build())
        assertEquals(Insets.of(0, 53, 0, 30), padding)
        assertEquals(Insets.NONE, page?.getInsets(Type.systemBars()) ?: Insets.NONE)
    }

    @SdkSuppress(minSdkVersion = 30)
    @Test fun leavesSpaceForTheCameraAndKeyboardOnlyOnce() {
        val (padding, page) = send(WindowInsetsCompat.Builder()
            .setInsets(Type.displayCutout(), Insets.of(80, 0, 0, 0))
            .setInsets(Type.ime(), Insets.of(0, 0, 0, 400)).build())
        assertEquals(Insets.of(80, 0, 0, 400), padding)
        assertEquals(Insets.NONE, page!!.getInsets(Type.displayCutout() or Type.ime()))
    }
}
