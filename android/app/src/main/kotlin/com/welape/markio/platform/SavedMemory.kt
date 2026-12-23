package com.welape.markio.platform

import android.content.Context
import androidx.core.content.edit
import com.welape.markio.design.Skin
import com.welape.markio.model.Memory
import com.welape.markio.model.Shade

/** 几个小选择，存在系统的偏好里。 */
class SavedMemory(context: Context) : Memory {
    private val own = context.getSharedPreferences("markio", Context.MODE_PRIVATE)
    private val colors = context.getSharedPreferences("bookColors", Context.MODE_PRIVATE)

    override var skin: String
        get() = own.getString("skin", null) ?: Skin.FIRST
        set(value) = own.edit { putString("skin", value) }

    override var shade: Shade
        get() = Shade.entries.firstOrNull { it.name == own.getString("shade", null) } ?: Shade.Auto
        set(value) = own.edit { putString("shade", value.name) }

    override var bookColors: Map<String, Int>
        get() = colors.all.mapNotNull { (id, color) -> (color as? Int)?.let { id to it } }.toMap()
        set(value) = colors.edit { value.forEach { (id, color) -> putInt(id, color) } }
}
