package com.welape.markio.ai

import com.welape.markio.library.DiskTree
import com.welape.markio.library.Json
import com.welape.markio.library.LocalNetwork
import com.welape.markio.library.SecretStore
import com.welape.markio.library.Streaming
import com.welape.markio.library.Trouble
import com.welape.markio.library.Web
import com.welape.markio.library.away
import java.io.File
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.last
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import okhttp3.HttpUrl.Companion.toHttpUrlOrNull

/** 选了哪一家、哪个模型，记在这台设备上。密钥不在这里。 */
data class Choice(
    val provider: String? = null,
    /** 自己填的地址。 */
    val bases: Map<String, String> = emptyMap(),
    /** 每一家上次用的是哪个。 */
    val models: Map<String, Model> = emptyMap(),
    /** 填过密钥的有哪几处，一家的一个地址算一处。 */
    val keyed: Set<String> = emptySet(),
    /** 点过“发”的地址，不再问。 */
    val allowed: Set<String> = emptySet(),
    /** 上次翻译成什么。 */
    val language: String = "",
    /** 意思相近的也找，用的是哪一家的哪个模型。空的是没开。 */
    val near: Near? = null,
) {
    /** 整个库的字只许发给正用着的这一家，别的一家要用得重新答应。 */
    internal val settled: Choice get() = if (provider == null || near == null || near.provider == provider) this else copy(near = null)
}

/** 模型这一块的家底：接哪一家、密钥、说过的话。没选好之前，一个字也不往外发。 */
class Assistant internal constructor(home: File, private val secrets: SecretStore, private val web: Streaming, rest: (suspend (Int) -> Unit)? = null) {
    /** `mayReachLocal` 是系统让不让连本地网络里的机器，每次要连之前都会问。 */
    constructor(home: File, secrets: SecretStore, mayReachLocal: () -> Boolean = { true }) : this(home, secrets, Web(timeout = 20, most = 64L shl 20, patience = 300, mayReachLocal = mayReachLocal))

    internal val sender = if (rest == null) Sender(web) else Sender(web, rest)
    val chats = Chats(File(home, "chats"))

    /** 意思相近的也找得到。 */
    val nearness = Nearness(home, this)
    private val tree = DiskTree(home.toPath())
    private val turn = Mutex()
    private var isRead = false
    private val now = MutableStateFlow(Choice())
    val choice: StateFlow<Choice> = now.asStateFlow()

    /** 上次选的读回来。读不懂的当没选过。 */
    suspend fun begin() = turn.withLock { recall() }

    private suspend fun recall() {
        if (isRead) return
        val old = away { try { tree.read(NAME).decodeToString() } catch (_: Trouble) { "" } }.let(::read) ?: Choice()
        // 从前换过一家的，还记着往原来那一家发。
        now.value = old.settled
        isRead = true
        if (now.value != old) try { away { tree.replace(NAME, written(now.value).toByteArray()) } } catch (_: Trouble) {
            // 存不下也已经停了，下次读回来还是这样。
        }
    }

    private suspend fun change(work: (Choice) -> Choice) = turn.withLock {
        recall()
        val next = work(now.value)
        if (next == now.value) return@withLock
        away { tree.replace(NAME, written(next).toByteArray()) }
        now.value = next
    }

    /** 换一家说话。原来那一家不再收整个库的字，要用得重新答应；算好的留着。 */
    suspend fun choose(provider: Provider) = change { it.copy(provider = provider.id).settled }

    /** 不用模型。后台换算意思的也一起停，要用得重新答应；填过的都留着。 */
    suspend fun rest() = change { it.copy(provider = null, near = null) }

    /** 改地址。空的、写得不对的抛出来。返回收拾好的样子。密钥跟着地址走，换了要重新填，换回来还认得。 */
    suspend fun setBase(provider: Provider, base: String): String {
        begin()
        val clean = address(base) ?: throw Trouble(Trouble.Code.BadServer, "地址不对")
        change { it.copy(bases = it.bases + (provider.id to clean)) }
        return clean
    }

    suspend fun setModel(provider: Provider, model: Model) = change { it.copy(models = it.models + (provider.id to model)) }
    suspend fun setLanguage(language: String) = change { it.copy(language = language) }

    /** 点了“发”，这个地址以后不再问。 */
    suspend fun allow(route: Route) = change { it.copy(allowed = it.allowed + route.address) }
    fun isAllowed(route: Route) = route.address in now.value.allowed

    /** 存密钥，空的就是删掉。只管现在这个地址的。 */
    suspend fun setKey(provider: Provider, key: String?) {
        begin()
        val clean = key?.filter { it in '!'..'~' }?.ifEmpty { null }
        val name = name(provider, now.value)
        away { secrets.set(clean, name) }
        change { it.copy(keyed = if (clean == null) it.keyed - name else it.keyed + name) }
    }

    /** 密钥存在哪个名字下面。协议、主机、端口哪样换了都是另一把，不会送到别处去。 */
    private fun name(provider: Provider, choice: Choice) = "ai:${provider.id} ${Route.address(base(provider, choice))}"
    fun isKeyed(provider: Provider, choice: Choice = now.value) = name(provider, choice) in choice.keyed

    /** 该有的密钥有没有。 */
    fun isOpen(provider: Provider, choice: Choice = now.value) = provider.isKeyless || isKeyed(provider, choice)

    /** 这一家的地址：不能改的照它自己的，能改的照填的。 */
    fun base(provider: Provider, choice: Choice = now.value): String = (if (provider.isLocal) choice.bases[provider.id] else null) ?: provider.base

    /** 给人看的主机名，问的时候用。 */
    fun host(provider: Provider): String = base(provider).let { it.toHttpUrlOrNull()?.host ?: it }

    /** 能不能发了：地址、密钥、模型都有了。界面照它决定露不露面。 */
    fun isReady(choice: Choice = now.value): Boolean = Shared.provider(choice.provider)?.let { base(it, choice).isNotEmpty() && isOpen(it, choice) && it.id in choice.models } ?: false

    /** 现在选的那一个。还没选好是空的。密钥打不开的抛出来，要人重新填。 */
    suspend fun route(): Route? {
        begin()
        val choice = now.value
        val provider = Shared.provider(choice.provider)?.takeIf { isReady(choice) } ?: return null
        return Route(provider, base(provider, choice), choice.models.getValue(provider.id), key(provider, choice))
    }

    private suspend fun key(provider: Provider, choice: Choice) = if (isKeyed(provider, choice)) away { secrets.secret(name(provider, choice)) } else null

    /** 这一家有哪些模型。 */
    suspend fun models(provider: Provider): List<Model> {
        begin()
        return sender.models(provider, base(provider), key(provider, now.value))
    }

    /** 这一家有哪些会换算意思的模型。 */
    suspend fun measurers(provider: Provider): List<Model> {
        begin()
        return sender.models(provider, base(provider), key(provider, now.value), isTalking = false)
    }

    /** 开“意思相近的也找”。人已经答应把整个库发过去了，答应的是现在这个地址。和问话的点头是两回事，谁也不替谁。 */
    suspend fun setNear(provider: Provider, model: Model) = change { it.copy(near = Near(provider.id, Route.address(base(provider, it)), model)) }

    /** 人按了停，或者又叫它接着算。记下来，应用被收走了也还是停着的。 */
    suspend fun holdNear(isPaused: Boolean) = change { it.copy(near = it.near?.copy(isPaused = isPaused)) }

    /** 关掉，算好的也都删掉。 */
    suspend fun dropNear() {
        change { it.copy(near = null) }
        nearness.clear()
    }

    /** 换算意思发到哪里。没开、密钥去掉了、地址和答应的不是同一处的，说为什么，一个字也不发。 */
    internal suspend fun nearRoute(): Route {
        begin()
        val choice = now.value
        val near = choice.near
        val provider = Shared.provider(near?.provider)
        if (near == null || provider == null) throw Trouble(Trouble.Code.Other, "没有打开")
        if (Route.address(base(provider, choice)) != near.address) throw Trouble(Trouble.Code.Other, "地址换过了，要重新打开一次")
        if (!isOpen(provider, choice)) throw Trouble(Trouble.Code.BadCredentials, "还没有填密钥")
        return Route(provider, base(provider, choice), near.model, key(provider, choice))
    }

    /** 试一下通不通，不带任何笔记。通了是空的。 */
    suspend fun tryOut(route: Route): Failure? {
        val end = sender.send(route, Ask(route.model.id, listOf(Turn.Asked(Cleaned.of("只回答一个字：好"))), most = 256)).last() as Heard.End
        return when (end.how) {
            How.FAILED -> end.failure
            How.CUT -> Failure("连接断了")
            else -> null
        }
    }

    /** 去这个地址要不要先问系统：在本地网络里的，安卓 17 起要人点头。 */
    suspend fun leadsHome(route: Route) = LocalNetwork.leads(route.base)
    fun send(route: Route, ask: Ask): Flow<Heard> = sender.send(route, ask)

    companion object {
        private const val NAME = "ai.json"

        /** 人填的地址收拾好：没写协议的，家里的用 http，别处用 https；多贴了后面几节的去掉。不对的是空的。 */
        fun address(text: String): String? {
            val clean = text.trim().trimEnd('/').removeSuffix("/chat/completions").removeSuffix("/models").trimEnd('/')
            if (clean.isEmpty() || clean.endsWith(':')) return null
            val url = if ("://" in clean) clean else ("http://$clean".toHttpUrlOrNull()?.host ?: return null).let { host -> (if (LocalNetwork.isLocal(host) || host == "localhost" || host.startsWith("127.")) "http://" else "https://") + clean }
            return url.takeIf { it.toHttpUrlOrNull()?.query == null && it.toHttpUrlOrNull() != null }
        }

        /** 明文走出家门的，要提醒一句。 */
        fun isBare(base: String): Boolean = base.toHttpUrlOrNull()?.let { !it.isHttps && it.host != "localhost" && !it.host.startsWith("127.") } ?: false

        private fun written(it: Choice) = Json.write(
            mapOf(
                "provider" to it.provider, "bases" to it.bases, "models" to it.models.mapValues { (_, model) -> written(model) },
                "keyed" to it.keyed.toList(), "allowed" to it.allowed.toList(), "language" to it.language,
                "near" to it.near?.let { near -> mapOf("provider" to near.provider, "address" to near.address, "model" to written(near.model), "paused" to near.isPaused) },
            ),
        )

        private fun written(model: Model) = mapOf("id" to model.id, "name" to model.name, "room" to model.room)
        private fun model(one: Map<String, Any?>) = if (one.words("id").isEmpty()) null else Model(one.words("id"), one.words("name").ifEmpty { one.words("id") }, (one["room"] as? Double)?.toInt())

        private fun read(text: String): Choice? {
            val all = Json.read(text) as? Map<*, *> ?: return null
            fun words(value: Any?) = list(value).filterIsInstance<String>().toSet()
            return Choice(
                all["provider"] as? String, map(all["bases"]).mapNotNull { (id, base) -> (base as? String)?.let { id to it } }.toMap(),
                map(all["models"]).mapNotNull { (id, one) -> model(map(one))?.let { id to it } }.toMap(),
                words(all["keyed"]), words(all["allowed"]), all["language"] as? String ?: "",
                map(all["near"]).let { near -> model(map(near["model"]))?.let { Near(near.words("provider"), near.words("address"), it, near["paused"] == true) } },
            )
        }
    }
}
