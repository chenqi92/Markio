package com.welape.markio.platform

import android.content.Context
import android.util.Base64
import com.welape.markio.library.Trouble
import java.io.InputStream
import java.io.OutputStream
import java.security.Key
import java.security.KeyStoreSpi
import java.security.Provider
import java.security.ProviderException
import java.security.SecureRandom
import java.security.Security
import java.security.cert.Certificate
import java.security.spec.AlgorithmParameterSpec
import java.util.Collections
import java.util.Date
import java.util.Enumeration
import javax.crypto.KeyGeneratorSpi
import javax.crypto.SecretKey
import kotlin.test.Test
import kotlin.test.assertFailsWith
import kotlin.test.assertNull
import org.junit.After
import org.junit.Before
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.RuntimeEnvironment
import org.robolectric.annotation.Config

/** 有的手机密钥库是坏的，抛的是运行时的错。要说成一句话，不能让应用崩掉。 */
@RunWith(RobolectricTestRunner::class)
@Config(sdk = [37])
class KeystoreSecretsTest {
    /** 一把钥匙都没有，要新做又做不出来。 */
    class Broken : KeyGeneratorSpi() {
        override fun engineInit(random: SecureRandom?) = Unit
        override fun engineInit(spec: AlgorithmParameterSpec?, random: SecureRandom?) = Unit
        override fun engineInit(size: Int, random: SecureRandom?) = Unit
        override fun engineGenerateKey(): SecretKey = throw ProviderException("Keystore key generation failed")
    }

    class Empty : KeyStoreSpi() {
        override fun engineGetKey(alias: String?, password: CharArray?): Key? = null
        override fun engineGetCertificateChain(alias: String?): Array<Certificate>? = null
        override fun engineGetCertificate(alias: String?): Certificate? = null
        override fun engineGetCreationDate(alias: String?): Date? = null
        override fun engineSetKeyEntry(alias: String?, key: Key?, password: CharArray?, chain: Array<out Certificate>?) = Unit
        override fun engineSetKeyEntry(alias: String?, key: ByteArray?, chain: Array<out Certificate>?) = Unit
        override fun engineSetCertificateEntry(alias: String?, cert: Certificate?) = Unit
        override fun engineDeleteEntry(alias: String?) = Unit
        override fun engineAliases(): Enumeration<String> = Collections.emptyEnumeration()
        override fun engineContainsAlias(alias: String?) = false
        override fun engineSize() = 0
        override fun engineIsKeyEntry(alias: String?) = false
        override fun engineIsCertificateEntry(alias: String?) = false
        override fun engineGetCertificateAlias(cert: Certificate?): String? = null
        override fun engineStore(stream: OutputStream?, password: CharArray?) = Unit
        override fun engineLoad(stream: InputStream?, password: CharArray?) = Unit
    }

    @Suppress("DEPRECATION")
    private class Fake : Provider(NAME, 1.0, "") { init { put("KeyStore.$NAME", Empty::class.java.name); put("KeyGenerator.AES", Broken::class.java.name) } }

    @Before fun put() { Security.addProvider(Fake()) }
    @After fun take() = Security.removeProvider(NAME)

    @Test fun saysSoWhenTheKeystoreIsBroken() {
        val context = RuntimeEnvironment.getApplication()
        val box = context.getSharedPreferences("secrets", Context.MODE_PRIVATE)
        box.edit().putString("甲", Base64.encodeToString(ByteArray(40), Base64.NO_WRAP)).putString("乙", "不是一串编码").commit()
        val secrets = KeystoreSecrets(context)
        assertFailsWith<Trouble> { secrets.secret("甲") }
        assertFailsWith<Trouble> { secrets.secret("乙") }
        assertFailsWith<Trouble> { secrets.set("新的", "甲") }
        assertNull(secrets.secret("没有存过"))
        // 去掉用不着钥匙。
        secrets.set(null, "甲")
        assertNull(secrets.secret("甲"))
    }

    private companion object { const val NAME = "AndroidKeyStore" }
}
