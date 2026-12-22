/// 一下子少了这么多文件，更像是盘没挂上、换了服务器或者误操作，而不是有意删除。
///
/// 整个产品只有这一条标准：客户端删另一边之前、服务端把磁盘上的消失记成删除之前，
/// 都先问它。答案为真就停下来等人确认。
pub fn looks_accidental(missing: usize, total: usize) -> bool {
    (missing >= 10 && missing * 4 >= total) || (missing >= 3 && missing * 5 >= total * 3)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn 少几篇不打扰少一大批才问() {
        for (missing, total) in [(1, 1), (2, 2), (2, 10), (5, 100), (9, 40), (30, 1000)] {
            assert!(!looks_accidental(missing, total), "{missing}/{total}");
        }
        for (missing, total) in [(3, 4), (6, 10), (10, 40), (12, 20), (500, 1000)] {
            assert!(looks_accidental(missing, total), "{missing}/{total}");
        }
    }
}
