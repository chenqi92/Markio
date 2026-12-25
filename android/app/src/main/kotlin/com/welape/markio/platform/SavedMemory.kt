package com.welape.markio.platform

import android.content.Context
import androidx.core.content.edit
import com.welape.markio.design.Skin
import com.welape.markio.library.FileTree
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

    override var order: FileTree.Order
        get() = FileTree.Order.entries.firstOrNull { it.code == own.getString("order", null) } ?: FileTree.Order.NAME
        set(value) = own.edit { putString("order", value.code) }

    override var showsExtras: Boolean
        get() = own.getBoolean("showsExtras", false)
        set(value) = own.edit { putBoolean("showsExtras", value) }

    override var followsDoc: Boolean
        get() = own.getBoolean("followsDoc", true)
        set(value) = own.edit { putBoolean("followsDoc", value) }

    override var view: String
        get() = own.getString("view", null).orEmpty()
        set(value) = own.edit { putString("view", value) }

    override var zoom: Float
        get() = own.getFloat("zoom", 1f)
        set(value) = own.edit { putFloat("zoom", value) }

    override var isWrapped: Boolean
        get() = own.getBoolean("isWrapped", true)
        set(value) = own.edit { putBoolean("isWrapped", value) }

    override var showsBlanks: Boolean
        get() = own.getBoolean("showsBlanks", false)
        set(value) = own.edit { putBoolean("showsBlanks", value) }

    override var savesItself: Boolean
        get() = own.getBoolean("savesItself", true)
        set(value) = own.edit { putBoolean("savesItself", value) }

    override var isFocusing: Boolean
        get() = own.getBoolean("isFocusing", false)
        set(value) = own.edit { putBoolean("isFocusing", value) }

    override var showsOutline: Boolean
        get() = own.getBoolean("showsOutline", false)
        set(value) = own.edit { putBoolean("showsOutline", value) }

    override var smartQuotes: Boolean
        get() = own.getBoolean("smartQuotes", false)
        set(value) = own.edit { putBoolean("smartQuotes", value) }

    override var allowedImageDomains: Set<String>
        get() = own.getStringSet("allowedImageDomains", emptySet())?.toSet().orEmpty()
        set(value) = own.edit { putStringSet("allowedImageDomains", value.toSet()) }

    override var dailyFolder: String
        get() = own.getString("dailyFolder", null) ?: "日记"
        set(value) = own.edit { putString("dailyFolder", value) }

    override var dailyFormat: String
        get() = own.getString("dailyFormat", null) ?: "yyyy-MM-dd"
        set(value) = own.edit { putString("dailyFormat", value) }

    override var dailyTemplate: String
        get() = own.getString("dailyTemplate", null).orEmpty()
        set(value) = own.edit { putString("dailyTemplate", value) }

    override var quickNoteDraft: String
        get() = own.getString("quickNoteDraft", null).orEmpty()
        set(value) = own.edit { putString("quickNoteDraft", value) }

    override var savedSearches: List<String>
        get() = own.getString("savedSearches", null).orEmpty().split('\n').filter { it.isNotBlank() }
        set(value) = own.edit { putString("savedSearches", value.filter { it.isNotBlank() }.distinct().joinToString("\n")) }

    override var bookSortModes: Map<String, String>
        get() = own.getString("bookSortModes", null).orEmpty()
            .split('\n')
            .mapNotNull { line ->
                val tab = line.indexOf('\t')
                if (tab <= 0) null else line.substring(0, tab) to line.substring(tab + 1)
            }
            .toMap()
        set(value) = own.edit {
            putString("bookSortModes", value.entries.joinToString("\n") { "${it.key}\t${it.value}" })
        }

    override var bookColors: Map<String, Int>
        get() = colors.all.mapNotNull { (id, color) -> (color as? Int)?.let { id to it } }.toMap()
        set(value) = colors.edit { value.forEach { (id, color) -> putInt(id, color) } }
}
