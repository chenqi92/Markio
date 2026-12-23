package com.welape.markio.model

import java.time.Duration
import java.time.Instant
import java.time.ZoneId
import java.time.format.DateTimeFormatter
import java.util.Locale

/** 哪一天几点几分，挑旧版本的时候要分得清。 */
fun Instant.precise(zone: ZoneId = ZoneId.systemDefault()): String = atZone(zone).format(DateTimeFormatter.ofPattern("yyyy年M月d日 HH:mm", Locale.SIMPLIFIED_CHINESE))

/** 近的说多久以前，远的说哪天。 */
fun Instant.short(now: Instant = Instant.now(), zone: ZoneId = ZoneId.systemDefault()): String {
    val past = Duration.between(this, now).seconds
    val day = atZone(zone)
    val today = now.atZone(zone).toLocalDate()
    fun say(pattern: String) = day.format(DateTimeFormatter.ofPattern(pattern, Locale.SIMPLIFIED_CHINESE))
    return when {
        past < 60 -> "刚刚"
        past < 3600 -> "${past / 60} 分钟前"
        day.toLocalDate() == today -> say("今天 HH:mm")
        day.toLocalDate() == today.minusDays(1) -> "昨天"
        past < 6 * 86400 -> say("EEE")
        day.year == today.year -> say("M月d日")
        else -> say("yyyy年M月d日")
    }
}
