package com.welape.markio.library

import java.net.InetAddress
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertTrue
import okhttp3.Dns
import okhttp3.HttpUrl.Companion.toHttpUrl

/** 认不认得出是本地网络里的。没点过头就去连，只会等很久再说连不上。 */
class LocalNetworkTest : Bench() {
    @Test
    fun 光看名字就知道的() {
        for (host in listOf(
            "10.0.0.8", "172.16.0.1", "172.31.255.254", "192.168.1.2", "169.254.10.1", "fe80::1", "[fe80::1]", "fd12:3456::8", "fc00::1", "::ffff:192.168.1.2",
            "nas.local", "NAS.Local", "nas.local.", "nas", "DiskStation",
        )) assertTrue(LocalNetwork.isLocal(host), host)
        for (host in listOf(
            "172.15.0.1", "172.32.0.1", "11.0.0.1", "192.169.1.1", "169.253.1.1", "8.8.8.8", "2001:db8::1", "::1", "127.0.0.1", "localhost", "dav.jianguoyun.com",
            // 看着像地址，其实是域名。
            "10.example.com", "192.168.1.2.example.com", "local", "local.example.com", "",
        )) assertEquals(host == "local", LocalNetwork.isLocal(host), host)
    }

    private fun names(vararg addresses: String) = Dns { host -> addresses.map { InetAddress.getByAddress(host, InetAddress.getByName(it).address) } }

    @Test
    fun 域名要查过才知道() = test {
        assertTrue(LocalNetwork.leads("https://nas.example.com:5006/dav", names("192.168.1.2")))
        assertTrue(LocalNetwork.leads("https://nas.example.com", names("fd00::8")))
        assertFalse(LocalNetwork.leads("https://nas.example.com", names("203.0.113.8")))
        // 外面也有一个，走得通就不用问。
        assertFalse(LocalNetwork.leads("https://nas.example.com", names("192.168.1.2", "203.0.113.8")))
        assertFalse(LocalNetwork.leads("https://没有.example.com", Dns { throw java.net.UnknownHostException(it) }))
        assertTrue(LocalNetwork.leads("http://[fe80::1]:8080/", Dns { error("不用查") }))
        assertTrue(LocalNetwork.leads("http://nas:5005/dav/笔记", Dns { error("不用查") }))
        assertFalse(LocalNetwork.leads("不是地址", Dns { error("不用查") }))
    }

    @Test
    fun 没点过头的不去连直说原因() = test {
        var isAllowed = false
        val dav = FakeDAV()
        dav.put("春茶", "茶.md")
        val door = Doorway(dav).also { closeLater { it.close() } }
        // 域名查出来在本地网络里。
        val near = Web(timeout = 1, names = names("192.168.1.2"), mayReachLocal = { isAllowed }).also { closeLater { it.close() } }
        for (address in listOf("http://nas.example.com/dav/", "http://192.168.1.2/dav/", "http://nas.local/dav/")) {
            val trouble = throws<Trouble> { WebDAV(address.toHttpUrl(), "小陈", "密码", near).read("茶.md", null) }
            assertEquals(Trouble.Code.NoPermission to "没有允许访问本地网络", trouble.code to trouble.message, address)
        }
        // 别处的、本机的照样连得上，点过头以后也不再拦。
        val here = Web(timeout = 1, names = names("127.0.0.1"), mayReachLocal = { isAllowed }).also { closeLater { it.close() } }
        for (allowed in listOf(false, true)) {
            isAllowed = allowed
            assertEquals("春茶", String(WebDAV("http://nas.example.com:${door.port}/dav/笔记".toHttpUrl(), "小陈", "密码", here).read("茶.md", null).data))
        }
        assertEquals("春茶", String(WebDAV("http://nas.local:${door.port}/dav/笔记".toHttpUrl(), "小陈", "密码", here).read("茶.md", null).data))
    }
}
