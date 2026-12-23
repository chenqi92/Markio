package com.welape.markio.library

import kotlin.test.Test
import kotlin.test.fail
import kotlinx.coroutines.runBlocking

/** 跑更多种子：`MARKIO_SEEDS=500 MARKIO_FROM=100 gradle :core:test --tests '*SimulationTest'`，重放一个再加 `MARKIO_LOG=1`。 */
class SimulationTest {
    private fun play(losesBooks: Boolean = false, server: (Clock) -> FakeServer) {
        val failures = seeds.mapNotNull { seed ->
            val bench = object : Bench() {}
            val world = World(bench, seed, losesBooks, server)
            try {
                runBlocking { world.play() }
                null
            } catch (error: Exception) {
                if (System.getenv("MARKIO_LOG") != null) println(world.log.joinToString("\n"))
                "种子 $seed：${error.message ?: error}"
            } finally {
                bench.tidy()
            }
        }
        if (failures.isNotEmpty()) fail("${failures.size} 个没过\n" + failures.joinToString("\n"))
    }

    private fun dav(manner: FakeDAV.Manner, losesBooks: Boolean = false) = play(losesBooks) { clock -> FakeDAV(manner) { clock.now } }

    @Test
    fun 样样都会的服务器() = dav(FakeDAV.Manner(), losesBooks = true)

    @Test
    fun 只有写的时候认版本() = dav(FakeDAV.Manner(guardsDelete = false, guardsMove = false, tears = true, tellsTag = false))

    @Test
    fun 不认版本但能换名字() = dav(FakeDAV.careless)

    @Test
    fun 什么都不会的服务器() = dav(FakeDAV.careless.copy(canMove = false, tears = true))

    @Test
    fun 认条件的S3() = play(losesBooks = true) { clock -> FakeS3 { clock.now } }

    @Test
    fun 不认条件的S3() = play { clock -> FakeS3(FakeS3.careless) { clock.now } }

    @Test
    fun 连标记都不给的服务器() = dav(FakeDAV.careless.copy(tag = null, tears = true, tellsTag = false))

    internal companion object {
        val from = System.getenv("MARKIO_FROM")?.toInt() ?: 0
        val seeds = from until from + (System.getenv("MARKIO_SEEDS")?.toInt() ?: 2)
    }
}
