package com.welape.markio.library

import kotlin.math.abs

/** 纯原生二维码编码器（ISO/IEC 18004 Byte 模式，纠错等级 M，版本 1 至 10，最多 213 UTF-8 字节）。 */
class QrCode private constructor(
    val version: Int,
    val size: Int,
    val modules: List<BooleanArray>,
) {
    val lines: List<String>
        get() = modules.map { row ->
            val sb = StringBuilder(row.size)
            for (cell in row) sb.append(if (cell) '#' else '.')
            sb.toString()
        }

    private data class Spec(val ecPerBlock: Int, val b1: Int, val d1: Int, val b2: Int, val d2: Int) {
        val totalData: Int get() = b1 * d1 + b2 * d2
    }

    companion object {
        private val specs = listOf(
            Spec(10, 1, 16, 0, 0),
            Spec(16, 1, 28, 0, 0),
            Spec(26, 1, 44, 0, 0),
            Spec(18, 2, 32, 0, 0),
            Spec(24, 2, 43, 0, 0),
            Spec(16, 4, 27, 0, 0),
            Spec(18, 4, 31, 0, 0),
            Spec(22, 2, 38, 2, 39),
            Spec(22, 3, 36, 2, 37),
            Spec(26, 4, 43, 1, 44),
        )

        private val aligns = listOf(
            emptyList(),
            listOf(6, 18),
            listOf(6, 22),
            listOf(6, 26),
            listOf(6, 30),
            listOf(6, 34),
            listOf(6, 22, 38),
            listOf(6, 24, 42),
            listOf(6, 26, 46),
            listOf(6, 28, 50),
        )

        fun encode(text: String): QrCode {
            val raw = text.toByteArray(Charsets.UTF_8)
            val idx = specs.indices.firstOrNull { i ->
                val ver = i + 1
                val ccBits = if (ver <= 9) 8 else 16
                4 + ccBits + raw.size * 8 <= specs[i].totalData * 8
            } ?: throw Trouble(Trouble.Code.TooLarge, "二维码装不下这么长的地址")

            val ver = idx + 1
            val spec = specs[idx]
            val ccBits = if (ver <= 9) 8 else 16
            val bits = IntArray(spec.totalData * 8)
            var bitLen = 0
            fun put(value: Int, count: Int) {
                for (shift in count - 1 downTo 0) {
                    bits[bitLen++] = (value ushr shift) and 1
                }
            }
            put(0b0100, 4)
            put(raw.size, ccBits)
            for (b in raw) put(b.toInt() and 0xff, 8)
            put(0, minOf(4, spec.totalData * 8 - bitLen))
            while (bitLen % 8 != 0) bits[bitLen++] = 0

            val data = IntArray(spec.totalData)
            var dataLen = 0
            var start = 0
            while (start < bitLen) {
                var byteVal = 0
                for (j in 0 until 8) byteVal = byteVal or (bits[start + j] shl (7 - j))
                data[dataLen++] = byteVal
                start += 8
            }
            val pads = intArrayOf(0xEC, 0x11)
            val baseLen = dataLen
            while (dataLen < spec.totalData) {
                data[dataLen] = pads[(dataLen - baseLen) % 2]
                dataLen++
            }

            val gen = rsGenerator(spec.ecPerBlock)
            val blocksD = ArrayList<IntArray>()
            val blocksE = ArrayList<IntArray>()
            var pos = 0
            for ((cnt, dlen) in listOf(spec.b1 to spec.d1, spec.b2 to spec.d2)) {
                if (cnt <= 0) continue
                repeat(cnt) {
                    val blk = data.copyOfRange(pos, pos + dlen)
                    pos += dlen
                    blocksD += blk
                    blocksE += rsRemainder(blk, gen)
                }
            }
            val codewords = ArrayList<Int>(spec.totalData + blocksD.size * spec.ecPerBlock)
            val maxD = maxOf(spec.d1, spec.d2)
            for (i in 0 until maxD) {
                for (blk in blocksD) if (i < blk.size) codewords += blk[i]
            }
            for (i in 0 until spec.ecPerBlock) {
                for (blk in blocksE) codewords += blk[i]
            }

            val size = ver * 4 + 17
            val mod = Array(size) { BooleanArray(size) }
            val isFunc = Array(size) { BooleanArray(size) }
            fun setF(x: Int, y: Int, dark: Boolean) {
                mod[y][x] = dark
                isFunc[y][x] = true
            }
            fun finder(cx: Int, cy: Int) {
                for (dy in -4..4) {
                    for (dx in -4..4) {
                        val x = cx + dx
                        val y = cy + dy
                        if (x in 0 until size && y in 0 until size) {
                            val dist = maxOf(abs(dx), abs(dy))
                            setF(x, y, dist != 2 && dist != 4)
                        }
                    }
                }
            }
            finder(3, 3)
            finder(size - 4, 3)
            finder(3, size - 4)
            for (i in 0 until size) {
                if (!isFunc[6][i]) setF(i, 6, i % 2 == 0)
                if (!isFunc[i][6]) setF(6, i, i % 2 == 0)
            }
            val coords = aligns[idx]
            for (cy in coords) {
                for (cx in coords) {
                    if ((cx == 6 && cy == 6) || (cx == 6 && cy == size - 7) || (cx == size - 7 && cy == 6)) continue
                    for (dy in -2..2) {
                        for (dx in -2..2) {
                            setF(cx + dx, cy + dy, maxOf(abs(dx), abs(dy)) != 1)
                        }
                    }
                }
            }
            for (i in 0 until 9) {
                if (i == 6) continue
                setF(8, i, false)
                setF(i, 8, false)
            }
            for (i in 0 until 8) {
                setF(size - 1 - i, 8, false)
                setF(8, size - 1 - i, false)
            }
            setF(8, size - 8, true)
            if (ver >= 7) {
                var rem = ver
                repeat(12) { rem = (rem shl 1) xor ((rem ushr 11) * 0x1F25) }
                val vbits = (ver shl 12) or rem
                for (i in 0 until 18) {
                    val bit = ((vbits ushr i) and 1) != 0
                    val a = size - 11 + (i % 3)
                    val b = i / 3
                    setF(a, b, bit)
                    setF(b, a, bit)
                }
            }

            val stream = BooleanArray(codewords.size * 8)
            var sIdx = 0
            for (cw in codewords) {
                for (shift in 7 downTo 0) {
                    stream[sIdx++] = ((cw ushr shift) and 1) != 0
                }
            }
            var bitIdx = 0
            var x = size - 1
            var upward = true
            while (x >= 1) {
                if (x == 6) x -= 1
                val ys = if (upward) (size - 1 downTo 0) else (0 until size)
                for (y in ys) {
                    for (dx in intArrayOf(0, -1)) {
                        val xx = x + dx
                        if (!isFunc[y][xx]) {
                            mod[y][xx] = if (bitIdx < stream.size) stream[bitIdx] else false
                            bitIdx += 1
                        }
                    }
                }
                upward = !upward
                x -= 2
            }

            var bestGrid = mod
            var bestPenalty = Int.MAX_VALUE
            for (mask in 0 until 8) {
                val g = Array(size) { r -> mod[r].copyOf() }
                for (y in 0 until size) {
                    for (xx in 0 until size) {
                        if (!isFunc[y][xx] && maskBit(mask, xx, y)) {
                            g[y][xx] = !g[y][xx]
                        }
                    }
                }
                drawFormat(g, size, mask)
                val p = penalty(g, size)
                if (p < bestPenalty) {
                    bestPenalty = p
                    bestGrid = g
                }
            }
            return QrCode(ver, size, bestGrid.toList())
        }

        private fun gfMul(aIn: Int, bIn: Int): Int {
            var a = aIn and 0xff
            var b = bIn and 0xff
            var p = 0
            repeat(8) {
                if ((b and 1) != 0) p = p xor a
                val hi = a and 0x80
                a = (a shl 1) and 0xff
                if (hi != 0) a = a xor 0x1D
                b = b ushr 1
            }
            return p
        }

        private fun rsGenerator(degree: Int): IntArray {
            var g = intArrayOf(1)
            var root = 1
            repeat(degree) {
                val ng = IntArray(g.size + 1)
                for (i in g.indices) {
                    ng[i] = ng[i] xor g[i]
                    ng[i + 1] = ng[i + 1] xor gfMul(g[i], root)
                }
                g = ng
                root = gfMul(root, 2)
            }
            return g.copyOfRange(1, g.size)
        }

        private fun rsRemainder(data: IntArray, gen: IntArray): IntArray {
            val rem = IntArray(gen.size)
            for (b in data) {
                val factor = b xor rem[0]
                System.arraycopy(rem, 1, rem, 0, rem.size - 1)
                rem[rem.size - 1] = 0
                for (i in gen.indices) {
                    rem[i] = rem[i] xor gfMul(gen[i], factor)
                }
            }
            return rem
        }

        private fun drawFormat(grid: Array<BooleanArray>, size: Int, mask: Int) {
            var rem = mask
            repeat(10) { rem = (rem shl 1) xor ((rem ushr 9) * 0x537) }
            val bits = ((mask shl 10) or rem) xor 0x5412
            for (i in 0 until 6) grid[i][8] = ((bits ushr i) and 1) != 0
            grid[7][8] = ((bits ushr 6) and 1) != 0
            grid[8][8] = ((bits ushr 7) and 1) != 0
            grid[8][7] = ((bits ushr 8) and 1) != 0
            for (i in 9 until 15) grid[8][14 - i] = ((bits ushr i) and 1) != 0
            for (i in 0 until 8) grid[8][size - 1 - i] = ((bits ushr i) and 1) != 0
            for (i in 8 until 15) grid[size - 15 + i][8] = ((bits ushr i) and 1) != 0
            grid[size - 8][8] = true
        }

        private fun maskBit(mask: Int, x: Int, y: Int): Boolean = when (mask) {
            0 -> (x + y) % 2 == 0
            1 -> y % 2 == 0
            2 -> x % 3 == 0
            3 -> (x + y) % 3 == 0
            4 -> (y / 2 + x / 3) % 2 == 0
            5 -> (x * y) % 2 + (x * y) % 3 == 0
            6 -> ((x * y) % 2 + (x * y) % 3) % 2 == 0
            else -> ((x + y) % 2 + (x * y) % 3) % 2 == 0
        }

        private fun penalty(g: Array<BooleanArray>, size: Int): Int {
            var p = 0
            for (y in 0 until size) {
                var run = 1
                for (x in 1 until size) {
                    if (g[y][x] == g[y][x - 1]) {
                        run += 1
                        if (run == 5) p += 3 else if (run > 5) p += 1
                    } else {
                        run = 1
                    }
                }
            }
            for (x in 0 until size) {
                var run = 1
                for (y in 1 until size) {
                    if (g[y][x] == g[y - 1][x]) {
                        run += 1
                        if (run == 5) p += 3 else if (run > 5) p += 1
                    } else {
                        run = 1
                    }
                }
            }
            for (y in 0 until size - 1) {
                for (x in 0 until size - 1) {
                    val c = g[y][x]
                    if (c == g[y][x + 1] && c == g[y + 1][x] && c == g[y + 1][x + 1]) p += 3
                }
            }
            val pat1 = booleanArrayOf(true, false, true, true, true, false, true, false, false, false, false)
            val pat2 = booleanArrayOf(false, false, false, false, true, false, true, true, true, false, true)
            for (y in 0 until size) {
                for (x in 0..(size - 11)) {
                    var m1 = true
                    var m2 = true
                    for (k in 0 until 11) {
                        val v = g[y][x + k]
                        if (v != pat1[k]) m1 = false
                        if (v != pat2[k]) m2 = false
                    }
                    if (m1 || m2) p += 40
                }
            }
            for (x in 0 until size) {
                for (y in 0..(size - 11)) {
                    var m1 = true
                    var m2 = true
                    for (k in 0 until 11) {
                        val v = g[y + k][x]
                        if (v != pat1[k]) m1 = false
                        if (v != pat2[k]) m2 = false
                    }
                    if (m1 || m2) p += 40
                }
            }
            var darks = 0
            for (row in g) for (v in row) if (v) darks += 1
            val total = size * size
            p += (abs(darks * 20 - total * 10) / total) * 10
            return p
        }
    }
}
