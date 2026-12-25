package com.welape.markio.library

import com.welape.markio.text.canon
import com.welape.markio.text.fieldsOf
import com.welape.markio.text.texts
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertNull
import org.junit.jupiter.api.condition.EnabledIfEnvironmentVariable

@EnabledIfEnvironmentVariable(named = FAKE, matches = ".+")
class SceneTest : Bench() {
    @Test
    fun 一步一步走() = test {
        val file = DriveCases.readFile("cases/scenes.json")
        DriveCases.checkScenes(file)
        for (scene in DriveCases.each(file["scenes"], "name", "on", "steps", "out")) {
            val sceneName = scene["name"] as String
            for (kind in texts(scene["on"])!!) {
                runScene(sceneName, kind, scene)
            }
        }
    }

    private suspend fun runScene(sceneName: String, kind: String, scene: Map<String, Any?>) {
        val server = cloud(
            isOne = kind != "dropbox",
            isWork = kind == "onedrive-work",
            isMute = kind == "onedrive-work",
            isBusy = kind == "dropbox",
            more = "page=2",
        )
        val device = Rig(this, server, width = 4)
        Ledger(scratch().file("同步.sqlite")).use { ledger ->
            val engine = Engine(device.folder, server.remote(server), ledger, "书房", width = 4, now = { device.clock.now })
            for (step in DriveCases.each(scene["steps"], "write", "remove", "move", "there", "lag", "bump", "sync", "stuck", "reads", "here")) {
                when (step.keys.single()) {
                    "write" -> device.put(fieldsOf(step["write"]).mapValues { it.value as String })
                    "remove" -> for (path in texts(step["remove"])!!) device.disk.file(path).delete()
                    "move" -> texts(step["move"])!!.let { device.disk.move(it[0], it[1]) }
                    "there" -> {
                        val there = fieldsOf(step["there"])
                        when (there.keys.single()) {
                            "write" -> for ((path, text) in fieldsOf(there["write"])) server.put(text as String, path)
                            "remove" -> for (path in texts(there["remove"])!!) server.delete(path)
                            "move" -> texts(there["move"])!!.let { server.move(it[0], it[1]) }
                            "package" -> server.makeBook(there["package"] as String)
                            "here" -> {
                                val want = fieldsOf(there["here"]).entries.associate { it.key.canon() to (it.value as String) }
                                assertEquals(want, server.all, "$sceneName [$kind] there.here")
                            }
                            "folder" -> {
                                val folder = fieldsOf(there["folder"])
                                val gone = folder["remove"] as? String
                                if (gone != null) server.delete(gone) else texts(folder["move"])!!.let { server.move(it[0], it[1]) }
                            }
                        }
                    }
                    "lag" -> server.lag((step["lag"] as Number).toInt())
                    "bump" -> server.bump()
                    "sync" -> {
                        server.forgetRequests()
                        fine(engine.run())
                    }
                    "stuck" -> {
                        val report = engine.run()
                        assertNull(report.stopped)
                        val want = texts(step["stuck"])!!.map { it.canon() }.sorted()
                        val got = report.troubles.keys.map { it.canon() }.sorted()
                        assertEquals(want, got, "$sceneName [$kind] stuck: ${report.troubles}")
                    }
                    "reads" -> {
                        val count = server.requests.count(FakeCloud::isRead)
                        assertEquals((step["reads"] as Number).toInt(), count, "$sceneName [$kind] reads")
                    }
                    "here" -> {
                        val want = fieldsOf(step["here"]).entries.associate { it.key.canon() to (it.value as String) }
                        val got = device.disk.all().entries.associate { it.key.canon() to it.value }
                        assertEquals(want, got, "$sceneName [$kind] here")
                    }
                }
            }
            val wantOut = fieldsOf(scene["out"]).entries.associate { it.key.canon() to (it.value as String) }
            val gotDisk = device.disk.all().entries.associate { it.key.canon() to it.value }
            assertEquals(wantOut, gotDisk, "$sceneName [$kind] out")
            sameCloud(server, device)
        }
    }
}
