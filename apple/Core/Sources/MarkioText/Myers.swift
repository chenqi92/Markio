/// Myers 的算法，省内存的那种：找出最短改法正中间的一处，两头剩下的各自再找，直到找完。
///
/// 一样短的改法有好几种，挑哪一种会影响合并的结果，每台设备必须挑得一样。
/// 这里的次序和比较（先走大的 `k`，一样远就算删）不能随手改，安卓那边是同一套。
struct Myers {
    private(set) var isGone: [Bool]
    private(set) var isNew: [Bool]

    private let a: [Int]
    private let b: [Int]
    private let middle: Int
    /// 从左上往右下，斜线 `k` 上最远走到了 `a` 的第几项。
    private var ahead: [Int]
    /// 从右下往左上，斜线 `c` 上最远退到了 `b` 的第几项。
    private var back: [Int]

    /// 还没比的一块：`a` 的 left..<right 对 `b` 的 top..<bottom。
    private struct Box {
        var left: Int, top: Int, right: Int, bottom: Int
        var delta: Int { right - left - bottom + top }
    }

    init(_ a: [Int], _ b: [Int]) {
        (self.a, self.b, middle) = (a, b, a.count + b.count + 1)
        (isGone, isNew) = (Array(repeating: false, count: a.count), Array(repeating: false, count: b.count))
        ahead = Array(repeating: 0, count: middle * 2 + 1)
        back = ahead
        run()
    }

    private mutating func run() {
        var boxes = [Box(left: 0, top: 0, right: a.count, bottom: b.count)]
        while let next = boxes.popLast() {
            let box = trimmed(next)
            if box.left == box.right || box.top == box.bottom {
                for at in box.left..<box.right { isGone[at] = true }
                for at in box.top..<box.bottom { isNew[at] = true }
                continue
            }
            let found = search(box)
            boxes.append(Box(left: found.right, top: found.bottom, right: box.right, bottom: box.bottom))
            boxes.append(Box(left: box.left, top: box.top, right: found.left, bottom: found.top))
        }
    }

    private func trimmed(_ box: Box) -> Box {
        var box = box
        while box.left < box.right, box.top < box.bottom, a[box.left] == b[box.top] { (box.left, box.top) = (box.left + 1, box.top + 1) }
        while box.left < box.right, box.top < box.bottom, a[box.right - 1] == b[box.bottom - 1] {
            (box.right, box.bottom) = (box.right - 1, box.bottom - 1)
        }
        return box
    }

    /// 两头一起走，碰上的那一步记下来，返回这一步连同它后面一样的那些。
    private mutating func search(_ box: Box) -> Box {
        ahead[middle + 1] = box.left
        back[middle + 1] = box.bottom
        let isOdd = box.delta % 2 != 0
        var depth = 0
        while true {
            if let found = forward(box, depth, canMeet: isOdd) ?? backward(box, depth, canMeet: !isOdd) { return found }
            depth += 1
        }
    }

    private mutating func forward(_ box: Box, _ depth: Int, canMeet: Bool) -> Box? {
        for k in stride(from: depth, through: -depth, by: -2) {
            let (low, high) = (ahead[middle + k - 1], ahead[middle + k + 1])
            let isInsertion = k == -depth || k != depth && low < high
            let left = isInsertion ? high : low
            var x = isInsertion ? left : left + 1
            var y = box.top + x - box.left - k
            let top = isInsertion ? y - 1 : y
            while x < box.right, y < box.bottom, a[x] == b[y] { (x, y) = (x + 1, y + 1) }
            ahead[middle + k] = x
            let c = k - box.delta
            guard canMeet, c > -depth, c < depth, y >= back[middle + c] else { continue }
            if isInsertion { isNew[top] = true } else { isGone[left] = true }
            return Box(left: left, top: top, right: x, bottom: y)
        }
        return nil
    }

    private mutating func backward(_ box: Box, _ depth: Int, canMeet: Bool) -> Box? {
        for c in stride(from: depth, through: -depth, by: -2) {
            let (low, high) = (back[middle + c - 1], back[middle + c + 1])
            let isInsertion = !(c == -depth || c != depth && low > high)
            let bottom = isInsertion ? low : high
            let k = c + box.delta
            var y = isInsertion ? bottom - 1 : bottom
            var x = box.left + y - box.top + k
            let right = isInsertion ? x : x + 1
            let (row, column) = (y, x)
            while x > box.left, y > box.top, a[x - 1] == b[y - 1] { (x, y) = (x - 1, y - 1) }
            back[middle + c] = y
            guard canMeet, k >= -depth, k <= depth, x <= ahead[middle + k] else { continue }
            if isInsertion { isNew[row] = true } else { isGone[column] = true }
            return Box(left: x, top: y, right: right, bottom: bottom)
        }
        return nil
    }
}
