package com.welape.markio.platform

import android.Manifest
import android.app.AlarmManager
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.appwidget.AppWidgetManager
import android.appwidget.AppWidgetProvider
import android.content.BroadcastReceiver
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.os.Build
import android.service.quicksettings.TileService
import android.widget.RemoteViews
import androidx.core.app.NotificationCompat
import androidx.core.content.ContextCompat
import com.welape.markio.MainActivity
import com.welape.markio.MarkioApp
import com.welape.markio.R
import com.welape.markio.library.DocID
import com.welape.markio.library.SaveResult
import com.welape.markio.text.CalendarDay
import java.time.LocalDate
import java.time.LocalDateTime
import java.time.LocalTime
import java.time.ZoneId
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.launch

const val ACTION_OPEN_TODAY = "com.welape.markio.ACTION_TODAY"
const val ACTION_OPEN_QUICK_NOTE = "com.welape.markio.ACTION_QUICK_NOTE"
const val ACTION_OPEN_NEW_DOC = "com.welape.markio.ACTION_NEW_DOC"
const val ACTION_OPEN_CLIPBOARD = "com.welape.markio.ACTION_CLIPBOARD"
const val ACTION_OPEN_DOC = "com.welape.markio.ACTION_OPEN_DOC"
const val EXTRA_SHORTCUT_DOC_ID = "com.welape.markio.SHORTCUT_DOC_ID"

private const val ACTION_TODO_ALARM = "com.welape.markio.ACTION_TODO_ALARM"
private const val ACTION_TODO_DONE = "com.welape.markio.ACTION_TODO_DONE"
private const val EXTRA_TODO_DOC_ID = "com.welape.markio.TODO_DOC_ID"
private const val EXTRA_TODO_MARK = "com.welape.markio.TODO_MARK"
private const val EXTRA_TODO_TEXT = "com.welape.markio.TODO_TEXT"
private const val EXTRA_NOTIF_ID = "com.welape.markio.NOTIF_ID"
private const val TODO_CHANNEL_ID = "markio_todo_reminders"

/** 下拉控制中心里的“随手记”磁贴。 */
class QuickNoteTileService : TileService() {
    override fun onClick() {
        super.onClick()
        val intent = Intent(this, MainActivity::class.java)
            .setAction(ACTION_OPEN_QUICK_NOTE)
            .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_CLEAR_TOP)
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.UPSIDE_DOWN_CAKE) {
            val pi = PendingIntent.getActivity(this, 901, intent, PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE)
            startActivityAndCollapse(pi)
        } else {
            @Suppress("DEPRECATION")
            startActivityAndCollapse(intent)
        }
    }
}

/** 桌面小组件：今天、随手记、最近打开的三篇。 */
class MarkioAppWidgetProvider : AppWidgetProvider() {
    override fun onUpdate(context: Context, appWidgetManager: AppWidgetManager, appWidgetIds: IntArray) {
        updateAllWidgets(context, appWidgetManager, appWidgetIds)
    }

    companion object {
        fun refresh(context: Context) {
            val mgr = AppWidgetManager.getInstance(context) ?: return
            val ids = mgr.getAppWidgetIds(ComponentName(context, MarkioAppWidgetProvider::class.java))
            if (ids.isNotEmpty()) updateAllWidgets(context, mgr, ids)
        }

        private fun updateAllWidgets(context: Context, mgr: AppWidgetManager, ids: IntArray) {
            val app = context.applicationContext as? MarkioApp
            val recents = app?.model?.docs?.filter { it.original == null }?.take(3).orEmpty()

            for (widgetId in ids) {
                val views = RemoteViews(context.packageName, R.layout.markio_widget)
                views.setOnClickPendingIntent(R.id.widget_today, pendingMain(context, 1001, ACTION_OPEN_TODAY))
                views.setOnClickPendingIntent(R.id.widget_quick, pendingMain(context, 1002, ACTION_OPEN_QUICK_NOTE))

                val rowIds = intArrayOf(R.id.widget_recent_1, R.id.widget_recent_2, R.id.widget_recent_3)
                for (i in rowIds.indices) {
                    val card = recents.getOrNull(i)
                    if (card != null) {
                        views.setTextViewText(rowIds[i], card.name)
                        views.setViewVisibility(rowIds[i], android.view.View.VISIBLE)
                        val openIntent = Intent(context, MainActivity::class.java)
                            .setAction(ACTION_OPEN_DOC)
                            .putExtra(EXTRA_SHORTCUT_DOC_ID, card.id.toString())
                            .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_CLEAR_TOP)
                        val pi = PendingIntent.getActivity(
                            context,
                            1100 + i,
                            openIntent,
                            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE,
                        )
                        views.setOnClickPendingIntent(rowIds[i], pi)
                    } else {
                        views.setViewVisibility(rowIds[i], android.view.View.GONE)
                    }
                }
                mgr.updateAppWidget(widgetId, views)
            }
        }

        private fun pendingMain(context: Context, reqCode: Int, action: String): PendingIntent {
            val intent = Intent(context, MainActivity::class.java)
                .setAction(action)
                .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_CLEAR_TOP)
            return PendingIntent.getActivity(context, reqCode, intent, PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE)
        }
    }
}

/** 带钟点的待办提醒调度与通知栏“做完了”直勾回写。 */
object TodoReminderScheduler {
    fun hasNotificationPermission(context: Context): Boolean =
        Build.VERSION.SDK_INT < Build.VERSION_CODES.TIRAMISU ||
            ContextCompat.checkSelfPermission(context, Manifest.permission.POST_NOTIFICATIONS) == PackageManager.PERMISSION_GRANTED

    fun ensureChannel(context: Context) {
        val nm = context.getSystemService(NotificationManager::class.java) ?: return
        if (nm.getNotificationChannel(TODO_CHANNEL_ID) == null) {
            nm.createNotificationChannel(
                NotificationChannel(TODO_CHANNEL_ID, "待办提醒", NotificationManager.IMPORTANCE_HIGH),
            )
        }
    }

    fun schedule(context: Context, docId: DocID, mark: Int, text: String, day: CalendarDay, atHHmm: String) {
        val parts = atHHmm.split(':')
        val h = parts.getOrNull(0)?.toIntOrNull() ?: return
        val m = parts.getOrNull(1)?.toIntOrNull() ?: return
        val triggerDate = runCatching { LocalDate.of(day.year, day.month, day.day) }.getOrNull() ?: return
        val triggerMillis = LocalDateTime.of(triggerDate, LocalTime.of(h.coerceIn(0, 23), m.coerceIn(0, 59)))
            .atZone(ZoneId.systemDefault())
            .toInstant()
            .toEpochMilli()
        if (triggerMillis <= System.currentTimeMillis()) return

        ensureChannel(context)
        val alarm = context.getSystemService(AlarmManager::class.java) ?: return
        val reqCode = (docId.hashCode() * 31 + mark) and 0x7FFFFFFF
        val intent = Intent(context, TodoReminderReceiver::class.java)
            .setAction(ACTION_TODO_ALARM)
            .putExtra(EXTRA_TODO_DOC_ID, docId.toString())
            .putExtra(EXTRA_TODO_MARK, mark)
            .putExtra(EXTRA_TODO_TEXT, text)
            .putExtra(EXTRA_NOTIF_ID, reqCode)
        val pi = PendingIntent.getBroadcast(context, reqCode, intent, PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE)
        alarm.setAndAllowWhileIdle(AlarmManager.RTC_WAKEUP, triggerMillis, pi)
    }
}

class TodoReminderReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
        when (intent.action) {
            ACTION_TODO_ALARM -> showReminderNotification(context, intent)
            ACTION_TODO_DONE -> markTodoDoneInBackground(context, intent)
        }
    }

    private fun showReminderNotification(context: Context, intent: Intent) {
        if (!TodoReminderScheduler.hasNotificationPermission(context)) return
        TodoReminderScheduler.ensureChannel(context)
        val docIdStr = intent.getStringExtra(EXTRA_TODO_DOC_ID) ?: return
        val mark = intent.getIntExtra(EXTRA_TODO_MARK, -1).takeIf { it >= 0 } ?: return
        val text = intent.getStringExtra(EXTRA_TODO_TEXT).orEmpty().ifEmpty { "待办提醒" }
        val notifId = intent.getIntExtra(EXTRA_NOTIF_ID, 2001)

        val openIntent = Intent(context, MainActivity::class.java)
            .setAction(ACTION_OPEN_DOC)
            .putExtra(EXTRA_SHORTCUT_DOC_ID, docIdStr)
            .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_CLEAR_TOP)
        val openPi = PendingIntent.getActivity(context, notifId, openIntent, PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE)

        val doneIntent = Intent(context, TodoReminderReceiver::class.java)
            .setAction(ACTION_TODO_DONE)
            .putExtra(EXTRA_TODO_DOC_ID, docIdStr)
            .putExtra(EXTRA_TODO_MARK, mark)
            .putExtra(EXTRA_NOTIF_ID, notifId)
        val donePi = PendingIntent.getBroadcast(context, notifId + 1, doneIntent, PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE)

        val notif = NotificationCompat.Builder(context, TODO_CHANNEL_ID)
            .setSmallIcon(R.mipmap.icon)
            .setContentTitle("待办")
            .setContentText(text)
            .setContentIntent(openPi)
            .setAutoCancel(true)
            .addAction(0, "做完了", donePi)
            .build()
        context.getSystemService(NotificationManager::class.java)?.notify(notifId, notif)
    }

    private fun markTodoDoneInBackground(context: Context, intent: Intent) {
        val notifId = intent.getIntExtra(EXTRA_NOTIF_ID, -1)
        if (notifId >= 0) context.getSystemService(NotificationManager::class.java)?.cancel(notifId)
        val docId = intent.getStringExtra(EXTRA_TODO_DOC_ID)?.let { runCatching { DocID.fromString(it) }.getOrNull() } ?: return
        val mark = intent.getIntExtra(EXTRA_TODO_MARK, -1).takeIf { it > 0 } ?: return
        val app = context.applicationContext as? MarkioApp ?: return
        val pending = goAsync()
        CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate).launch {
            try {
                var (_, text, version) = app.model.library.open(docId, isQuiet = true)
                while (mark > 0 && mark < text.length && text.startsWith("[ ]", mark - 1)) {
                    when (val res = app.model.library.save(docId, text.replaceRange(mark, mark + 1, "x"), version)) {
                        is SaveResult.Written -> {
                            app.model.tell(docId)
                            app.model.refresh()
                            break
                        }
                        is SaveResult.ChangedOnDisk -> {
                            text = res.text
                            version = res.version
                        }
                    }
                }
            } catch (_: Exception) {
            } finally {
                pending.finish()
            }
        }
    }
}
