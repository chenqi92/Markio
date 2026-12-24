package com.welape.markio.platform

import android.Manifest
import android.app.Activity
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.net.Uri
import android.os.Build
import android.provider.Settings
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts.RequestPermission
import androidx.compose.runtime.Composable
import androidx.compose.runtime.remember
import androidx.compose.ui.platform.LocalContext
import com.welape.markio.library.LocalNetwork
import kotlinx.coroutines.CompletableDeferred

/** 连家里的 NAS 要的那个权限。安卓 17 才有，老的系统都让连。 */
object LocalAccess {
    fun isAllowed(context: Context) =
        Build.VERSION.SDK_INT < Build.VERSION_CODES.CINNAMON_BUN || context.checkSelfPermission(Manifest.permission.ACCESS_LOCAL_NETWORK) == PackageManager.PERMISSION_GRANTED

    /** 用户点过一次不让。 */
    fun isRefused(activity: Activity) = activity.shouldShowRequestPermissionRationale(Manifest.permission.ACCESS_LOCAL_NETWORK)
}

/** 去连这个地址之前叫一下：在本地网络里、还没点过头的，先问用户。返回能不能去连。 */
@Composable
fun rememberLocalAccess(): suspend (address: String) -> Boolean {
    val context = LocalContext.current
    val asking = remember { arrayOfNulls<CompletableDeferred<Boolean>>(1) }
    val launcher = rememberLauncherForActivityResult(RequestPermission()) { asking[0]?.complete(it) }
    return { address ->
        if (LocalAccess.isAllowed(context) || !LocalNetwork.leads(address)) true else CompletableDeferred<Boolean>().let {
            asking[0] = it
            launcher.launch(Manifest.permission.ACCESS_LOCAL_NETWORK)
            it.await()
        }
    }
}

/** 系统设置里这个应用的那一页，权限在那里改。 */
fun Context.openAppSettings() = startActivity(Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, Uri.fromParts("package", packageName, null)))
