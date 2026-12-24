package com.welape.markio.math

/** 一条路径。`steps` 是一步步怎么走，`dots` 是经过的点，横竖挨着放：[MOVE]、[LINE] 一个点，[QUAD] 先控制点再终点，[CLOSE] 没有。 */
class Outline(val steps: ByteArray, val dots: FloatArray) {
    companion object {
        const val MOVE: Byte = 0
        const val LINE: Byte = 1
        const val QUAD: Byte = 2
        const val CLOSE: Byte = 3
    }

    /** 一步步画出来。 */
    class Maker {
        private var steps = ByteArray(32)
        private var dots = FloatArray(64)
        private var count = 0
        private var used = 0

        private fun step(kind: Byte) {
            if (count == steps.size) steps = steps.copyOf(count * 2)
            steps[count++] = kind
        }

        private fun dot(x: Double, y: Double) {
            if (used + 2 > dots.size) dots = dots.copyOf(dots.size * 2)
            dots[used++] = x.toFloat()
            dots[used++] = y.toFloat()
        }

        fun move(x: Double, y: Double) { step(MOVE); dot(x, y) }
        fun line(x: Double, y: Double) { step(LINE); dot(x, y) }
        fun quad(x: Double, y: Double, toX: Double, toY: Double) { step(QUAD); dot(x, y); dot(toX, toY) }
        fun close() = step(CLOSE)

        /** 把 [shape] 整个搬过来，每个点换个地方。 */
        inline fun add(shape: Outline, x: (Float) -> Double, y: (Float) -> Double) {
            shape.steps.forEach(::put)
            for (at in shape.dots.indices step 2) set(x(shape.dots[at]), y(shape.dots[at + 1]))
        }

        @PublishedApi internal fun put(kind: Byte) = step(kind)
        @PublishedApi internal fun set(x: Double, y: Double) = dot(x, y)
        fun make() = Outline(steps.copyOf(count), dots.copyOf(used))
    }
}
