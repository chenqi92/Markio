package com.welape.markio.platform

import android.content.Context
import android.net.ConnectivityManager
import android.net.Network
import android.os.Handler
import android.os.Looper

/** 网断了又通、换了一个网的时候叫一声。 */
fun Context.watchNetwork(online: () -> Unit) {
    val net = getSystemService(ConnectivityManager::class.java) ?: return
    // 一登记系统就先报一次现在的网，那不算。
    var isKnown = net.activeNetwork == null
    net.registerDefaultNetworkCallback(object : ConnectivityManager.NetworkCallback() {
        override fun onAvailable(network: Network) {
            if (isKnown) online()
            isKnown = true
        }
    }, Handler(Looper.getMainLooper()))
}
