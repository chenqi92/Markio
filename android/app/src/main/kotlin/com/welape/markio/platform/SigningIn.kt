package com.welape.markio.platform

import android.content.ActivityNotFoundException
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.content.pm.Signature
import android.net.Uri
import android.os.Build
import android.util.Base64
import com.welape.markio.library.ConnectLink
import com.welape.markio.library.Trouble
import com.welape.markio.library.signin.Service
import com.welape.markio.model.AppModel
import java.security.MessageDigest

/** 扫码或点开连接码进来的 `com.welape.markio://connect?…`。 */
fun Intent.toConnectLink(): ConnectLink? = data?.takeIf {
    action == Intent.ACTION_VIEW && flags and Intent.FLAG_ACTIVITY_LAUNCHED_FROM_HISTORY == 0
}?.toString()?.let(ConnectLink::parse)

/** 从登录的网页上回来带着的地址，不是的是空的。是不是我们发起的那一次，由资料库去认。 */
fun Intent.toSignIn(): String? = data?.takeIf {
    action == Intent.ACTION_VIEW &&
        !(it.scheme == "com.welape.markio" && it.host.equals("connect", ignoreCase = true)) &&
        (it.scheme == "com.welape.markio" || it.scheme == "msauth" || it.scheme?.startsWith("db-") == true) &&
        flags and Intent.FLAG_ACTIVITY_LAUNCHED_FROM_HISTORY == 0
}?.toString()

/** 换令牌。应用被系统收走过，回来也接得上。不是这一次发起的就当没有来过。 */
fun AppModel.signedIn(address: String) = act { library.signedIn(address)?.let { grant = it } }

/** 用系统浏览器去登录。`app` 是人自己填的应用编号，名单里有的不用给。 */
suspend fun AppModel.signIn(service: Service, app: String, context: Context) {
    val page = library.signIn(service, app, service.redirect?.takeIf { it.startsWith("msauth://") }?.let { it + Uri.encode(context.signature()) })
    try {
        context.startActivity(Intent(Intent.ACTION_VIEW, Uri.parse(page)))
    } catch (_: ActivityNotFoundException) {
        // 没有人会从那里回来，不留着等。
        library.forgetSignIn()
        throw Trouble(Trouble.Code.Other, "这台设备上没有能打开网页的浏览器")
    }
}

/** 微软认的签名散列：打包的那张证书的 SHA-1。换一种方式打包，这个就不一样，都要登记。 */
private fun Context.signature(): String {
    val all: Array<out Signature>? = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.P) {
        packageManager.getPackageInfo(packageName, PackageManager.GET_SIGNING_CERTIFICATES).signingInfo?.run { if (hasMultipleSigners()) apkContentsSigners else signingCertificateHistory.takeLast(1).toTypedArray() }
    } else {
        @Suppress("DEPRECATION") packageManager.getPackageInfo(packageName, PackageManager.GET_SIGNATURES).signatures
    }
    return Base64.encodeToString(MessageDigest.getInstance("SHA-1").digest(all!!.first().toByteArray()), Base64.NO_WRAP)
}
