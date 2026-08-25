package com.boray.lanscreen.player

import android.content.Context
import android.util.AttributeSet
import android.view.SurfaceView

class AspectRatioSurfaceView @JvmOverloads constructor(
    context: Context,
    attrs: AttributeSet? = null,
) : SurfaceView(context, attrs) {
    private var videoWidth = 0
    private var videoHeight = 0

    fun setVideoSize(width: Int, height: Int) {
        if (width <= 0 || height <= 0) return
        videoWidth = width
        videoHeight = height
        holder.setFixedSize(width, height)
        requestLayout()
    }

    override fun onMeasure(widthMeasureSpec: Int, heightMeasureSpec: Int) {
        var measuredWidth = MeasureSpec.getSize(widthMeasureSpec)
        var measuredHeight = MeasureSpec.getSize(heightMeasureSpec)
        if (videoWidth > 0 && videoHeight > 0 && measuredWidth > 0 && measuredHeight > 0) {
            val videoRatio = videoWidth.toDouble() / videoHeight
            val viewRatio = measuredWidth.toDouble() / measuredHeight
            if (videoRatio > viewRatio) {
                measuredHeight = (measuredWidth / videoRatio).toInt()
            } else {
                measuredWidth = (measuredHeight * videoRatio).toInt()
            }
        }
        setMeasuredDimension(measuredWidth, measuredHeight)
    }
}
