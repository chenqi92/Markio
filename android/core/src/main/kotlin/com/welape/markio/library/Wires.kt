package com.welape.markio.library

import java.io.File
import java.util.concurrent.locks.ReentrantLock
import kotlin.concurrent.withLock

/** 当前的网络是不是按流量算钱的。 */
interface NetworkMeter {
    val isMetered: Boolean
}

internal object PlainNetwork : NetworkMeter {
    override val isMetered: Boolean get() = false
}

/**
 * 每处来源各走各的连接：这一处认了自签证书，别处和登录绝不跟着认；断开了连接池也一起清掉。
 * 测试传了 `only` 时大家都走那一个假通道。
 */
internal class Wires(
    private val home: File,
    private val only: Transport?,
    val vouched: Vouched,
    val mayReachLocal: () -> Boolean = { true },
) : AutoCloseable {
    constructor(
        only: Transport?,
        vouched: Vouched,
        mayReachLocal: () -> Boolean = { true },
    ) : this(File(System.getProperty("java.io.tmpdir"), "markio-wires"), only, vouched, mayReachLocal)
    private val lock = ReentrantLock()
    private val owned = HashMap<PlaceID, Transport>()
    private val listening = HashMap<PlaceID, Transport>()
    private var cachedIdentity: DeviceIdentity? = null
    private val sharedPlain: Transport by lazy { only ?: Web(mayReachLocal = mayReachLocal) }

    /** 登录和公共接口用的，绝不认自签证书。 */
    val plain: Transport get() = sharedPlain

    /** 这台设备自己的双向 TLS 证书与私钥（按需生成并保存在 `home/peer/`）。 */
    fun deviceIdentity(): DeviceIdentity = lock.withLock {
        cachedIdentity ?: DeviceIdentity.loadOrCreate(home).also { cachedIdentity = it }
    }

    /** 给单个来源新建一条通道（探测、挑文件夹或正式连接用）。 */
    fun make(origin: Place.Origin, patience: Long = 30): Transport {
        if (only != null) return only
        if (origin is Place.Origin.Peer) {
            val tls = deviceIdentity().clientTls(pinnedServerSpki = origin.spki)
            return Web(patience = patience, mayReachLocal = mayReachLocal, vouched = tls)
        }
        val door = if (Vouched.mayAsk(origin)) Vouched.door(origin) else null
        return Web(patience = patience, mayReachLocal = mayReachLocal, vouched = door?.let { (h, p) -> vouched.tlsFor(h, p) })
    }

    /** 这一处来源平时用的通道。 */
    fun wire(place: PlaceID, origin: Place.Origin): Transport {
        if (only != null) return only
        return lock.withLock {
            owned[place] ?: make(origin).also { owned[place] = it }
        }
    }

    /** 挂着长轮询等通知用的通道（读超时更宽裕）。 */
    fun listenWire(place: PlaceID, origin: Place.Origin): Transport {
        if (only != null) return only
        return lock.withLock {
            listening[place] ?: make(origin, patience = 65).also { listening[place] = it }
        }
    }

    /** 换了地址或断开了，旧连接池整个收掉。 */
    fun drop(place: PlaceID) {
        if (only != null) return
        val old = lock.withLock { listOfNotNull(owned.remove(place), listening.remove(place)) }
        old.forEach { (it as? AutoCloseable)?.close() }
    }

    fun closeOne(transport: Transport) {
        if (only != null || transport === sharedPlain) return
        val isHeld = lock.withLock { owned.values.any { it === transport } || listening.values.any { it === transport } }
        if (!isHeld) (transport as? AutoCloseable)?.close()
    }

    override fun close() {
        val list = lock.withLock {
            val all = owned.values + listening.values
            owned.clear()
            listening.clear()
            all
        }
        list.forEach { (it as? AutoCloseable)?.close() }
        if (only == null) (sharedPlain as? AutoCloseable)?.close()
    }
}
