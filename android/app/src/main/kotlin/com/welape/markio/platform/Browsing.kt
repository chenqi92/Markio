package com.welape.markio.platform

import android.content.ActivityNotFoundException
import android.content.Context
import android.content.Intent
import android.net.Uri
import com.welape.markio.library.Trouble

/** 交给浏览器打开。墨水屏、公司管着的手机上也许一个都没有，把地址说出来，好在别处打开。 */
fun Context.browse(address: String) = try {
    startActivity(Intent(Intent.ACTION_VIEW, Uri.parse(address)))
} catch (missing: ActivityNotFoundException) {
    throw Trouble(Trouble.Code.Other, "没有能打开它的应用，地址是 $address", missing)
}
