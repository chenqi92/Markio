package com.welape.markio.platform

import android.content.Context
import android.content.SharedPreferences
import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import android.util.Base64
import com.welape.markio.library.SecretStore
import com.welape.markio.library.Trouble
import java.security.GeneralSecurityException
import java.security.KeyStore
import javax.crypto.Cipher
import javax.crypto.KeyGenerator
import javax.crypto.SecretKey
import javax.crypto.spec.GCMParameterSpec

/** 密码用系统密钥库里的一把钥匙锁上，钥匙拿不出这台设备。存的是锁上以后的样子。 */
class KeystoreSecrets(context: Context) : SecretStore {
    private val box = context.getSharedPreferences("secrets", Context.MODE_PRIVATE)

    override fun secret(name: String): String? {
        val sealed = box.getString(name, null)?.let { Base64.decode(it, Base64.NO_WRAP) } ?: return null
        try {
            val cipher = Cipher.getInstance(WAY)
            cipher.init(Cipher.DECRYPT_MODE, key(), GCMParameterSpec(128, sealed, 0, IV))
            cipher.updateAAD(name.toByteArray())
            return String(cipher.doFinal(sealed, IV, sealed.size - IV))
        } catch (lost: GeneralSecurityException) {
            // 换了手机、清了锁屏密码，钥匙会没有。重新填一次就好。
            throw Trouble(Trouble.Code.BadCredentials, "存着的密码打不开了，请重新填一次", lost)
        }
    }

    override fun set(secret: String?, name: String) {
        if (secret == null) return write { it.remove(name) }
        val sealed = try {
            val cipher = Cipher.getInstance(WAY)
            cipher.init(Cipher.ENCRYPT_MODE, key())
            cipher.updateAAD(name.toByteArray())
            cipher.iv + cipher.doFinal(secret.toByteArray())
        } catch (lost: GeneralSecurityException) {
            throw Trouble(Trouble.Code.Other, "系统的密钥库这会儿用不了", lost)
        }
        write { it.putString(name, Base64.encodeToString(sealed, Base64.NO_WRAP)) }
    }

    /** 没写进磁盘的要说出来：换来的新令牌以为存好了，旧的又作废了，就再也登不上。 */
    private fun write(change: (SharedPreferences.Editor) -> Unit) {
        if (!box.edit().also(change).commit()) throw Trouble(Trouble.Code.Other, "密码没存下来，看看这台设备还有没有空间")
    }

    private fun key(): SecretKey {
        val store = KeyStore.getInstance(STORE).apply { load(null) }
        (store.getKey(ALIAS, null) as? SecretKey)?.let { return it }
        val spec = KeyGenParameterSpec.Builder(ALIAS, KeyProperties.PURPOSE_ENCRYPT or KeyProperties.PURPOSE_DECRYPT)
            .setBlockModes(KeyProperties.BLOCK_MODE_GCM).setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE).setKeySize(256).build()
        return KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, STORE).apply { init(spec) }.generateKey()
    }

    private companion object {
        const val STORE = "AndroidKeyStore"
        const val ALIAS = "markio"
        const val WAY = "AES/GCM/NoPadding"
        const val IV = 12
    }
}
