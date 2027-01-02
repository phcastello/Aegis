package com.aegis.node

import android.net.Uri
import android.os.ParcelFileDescriptor
import androidx.core.content.FileProvider

/** The provider of the update file; it only notes that the system installer opened it. */
class NodeUpdateFileProvider : FileProvider() {
 override fun openFile(uri:Uri,mode:String):ParcelFileDescriptor? {
  context?.let{NodeUpdates.background{runCatching{NodeUpdateTrace.apkOpened(it)}}}
  return super.openFile(uri,mode)
 }
}
