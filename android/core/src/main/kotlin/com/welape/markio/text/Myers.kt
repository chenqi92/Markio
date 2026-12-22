package com.welape.markio.text

/**
 * Myers 的算法，省内存的那种：找出最短改法正中间的一处，两头剩下的各自再找，直到找完。
 *
 * 一样短的改法有好几种，挑哪一种会影响合并的结果。别的平台用的是 Swift 标准库 6.3 起的挑法，
 * 这里的次序和比较（先走大的 `k`，一样远就算删）都跟着它，不能随手改。
 */
internal class Myers(private val a: IntArray, private val b: IntArray) {
    val isGone = BooleanArray(a.size)
    val isNew = BooleanArray(b.size)

    private val middle = a.size + b.size + 1

    /** 从左上往右下，斜线 `k` 上最远走到了 `a` 的第几项。 */
    private val ahead = IntArray(middle * 2 + 1)

    /** 从右下往左上，斜线 `c` 上最远退到了 `b` 的第几项。 */
    private val back = IntArray(middle * 2 + 1)

    /** 还没比的一块：`a` 的 left..<right 对 `b` 的 top..<bottom。 */
    private class Box(val left: Int, val top: Int, val right: Int, val bottom: Int) {
        val size: Int get() = right - left + bottom - top
        val delta: Int get() = right - left - bottom + top
    }

    fun run(): Myers {
        val boxes = arrayListOf(Box(0, 0, a.size, b.size))
        while (boxes.isNotEmpty()) {
            val box = trimmed(boxes.removeAt(boxes.lastIndex))
            if (box.left == box.right || box.top == box.bottom) {
                isGone.fill(true, box.left, box.right)
                isNew.fill(true, box.top, box.bottom)
                continue
            }
            val found = search(box)
            boxes.add(Box(found.right, found.bottom, box.right, box.bottom))
            boxes.add(Box(box.left, box.top, found.left, found.top))
        }
        return this
    }

    private fun trimmed(box: Box): Box {
        var left = box.left
        var top = box.top
        var right = box.right
        var bottom = box.bottom
        while (left < right && top < bottom && a[left] == b[top]) {
            left++
            top++
        }
        while (left < right && top < bottom && a[right - 1] == b[bottom - 1]) {
            right--
            bottom--
        }
        return Box(left, top, right, bottom)
    }

    /** 两头一起走，碰上的那一步记下来，返回这一步连同它后面一样的那些。 */
    private fun search(box: Box): Box {
        ahead[middle + 1] = box.left
        back[middle + 1] = box.bottom
        val isOdd = box.delta % 2 != 0
        var depth = 0
        while (true) {
            forward(box, depth, isOdd)?.let { return it }
            backward(box, depth, !isOdd)?.let { return it }
            depth++
        }
    }

    private fun forward(box: Box, depth: Int, canMeet: Boolean): Box? {
        for (k in depth downTo -depth step 2) {
            val low = ahead[middle + k - 1]
            val high = ahead[middle + k + 1]
            val isInsertion = k == -depth || k != depth && low < high
            val left = if (isInsertion) high else low
            var x = if (isInsertion) left else left + 1
            var y = box.top + x - box.left - k
            val top = if (isInsertion) y - 1 else y
            while (x < box.right && y < box.bottom && a[x] == b[y]) {
                x++
                y++
            }
            ahead[middle + k] = x
            val c = k - box.delta
            if (!canMeet || c <= -depth || c >= depth || y < back[middle + c]) continue
            if (isInsertion) isNew[top] = true else isGone[left] = true
            return Box(left, top, x, y)
        }
        return null
    }

    private fun backward(box: Box, depth: Int, canMeet: Boolean): Box? {
        for (c in depth downTo -depth step 2) {
            val low = back[middle + c - 1]
            val high = back[middle + c + 1]
            val isInsertion = !(c == -depth || c != depth && low > high)
            val bottom = if (isInsertion) low else high
            val k = c + box.delta
            var y = if (isInsertion) bottom - 1 else bottom
            var x = box.left + y - box.top + k
            val right = if (isInsertion) x else x + 1
            val row = y
            val column = x
            while (x > box.left && y > box.top && a[x - 1] == b[y - 1]) {
                x--
                y--
            }
            back[middle + c] = y
            if (!canMeet || k < -depth || k > depth || x > ahead[middle + k]) continue
            if (isInsertion) isNew[row] = true else isGone[column] = true
            return Box(x, y, right, bottom)
        }
        return null
    }
}
