package com.welape.markio.library

import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.launch

/** 把整棵树问一遍。 */
internal class DavList(
    private val dav: WebDAV,
    private val width: Int,
    private val shuts: (String) -> Boolean = { false },
) {
    private class Answer(val folder: String, val level: WebDAV.Level?, val failure: Trouble?)

    val seenFolders = LinkedHashMap<String, Long?>()

    suspend fun run(): RemoteListing = coroutineScope {
        val out = RemoteListing()
        val folders = arrayListOf("")
        val answers = Channel<Answer>(Channel.UNLIMITED)
        var known = 0
        var running = 0
        while (running > 0 || folders.isNotEmpty()) {
            while (running < width && folders.isNotEmpty()) {
                val folder = folders.removeAt(folders.lastIndex)
                if (folder.isNotEmpty() && shuts(folder)) continue
                known += 1
                // 链接绕了圈的，文件夹会没完没了。
                if (known > MOST || folder.count { it == '/' } >= DEEPEST) {
                    out.unseen[folder] = "文件夹套得太深"
                    continue
                }
                running += 1
                launch { answers.send(ask(folder)) }
            }
            if (running == 0) break
            val answer = answers.receive()
            running -= 1
            val level = answer.level
            if (level != null) {
                seenFolders[answer.folder] = level.seenEpochSec
                out.files += level.files
                folders += level.folders.filter { !shuts(it) }
                out.unseen += level.unclear
                continue
            }
            val trouble = answer.failure!!
            // 最外面都列不出来，或者账号不对、证书不信、网断了，别的也不用问了。
            if (answer.folder.isEmpty() || trouble.isAway || trouble.code == Trouble.Code.BadCredentials || trouble.code == Trouble.Code.Untrusted) throw trouble
            out.unseen[answer.folder] = trouble.message
        }
        RemoteListing(isWhole = out.unseen.isEmpty()).also {
            it.files += out.files
            it.unseen += out.unseen
        }
    }

    private suspend fun ask(folder: String): Answer = try {
        Answer(folder, dav.level(folder), null)
    } catch (trouble: Trouble) {
        Answer(folder, null, trouble)
    } catch (refused: Refused) {
        Answer(folder, null, refused.trouble)
    }

    private companion object {
        const val MOST = 20_000
        const val DEEPEST = 64
    }
}
