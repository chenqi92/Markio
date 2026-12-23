package com.welape.markio.platform

import android.content.Context
import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import android.util.Base64
import androidx.core.content.edit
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
        if (secret == null) return box.edit(commit = true) { remove(name) }
        val cipher = Cipher.getInstance(WAY)
        cipher.init(Cipher.ENCRYPT_MODE, key())
        cipher.updateAAD(name.toByteArray())
        val sealed = cipher.iv + cipher.doFinal(secret.toByteArray())
        box.edit(commit = true) { putString(name, Base64.encodeToString(sealed, Base64.NO_WRAP)) }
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
