// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.
package com.aegis.node

import androidx.core.content.FileProvider

/**
 * Where the camera app writes the photo. It needs a class of its own: Android tells providers apart by class, not by
 * authority, so with two plain FileProvider entries the camera reached the one of the updates and could not write.
 */
class NodePhotoFileProvider : FileProvider()
