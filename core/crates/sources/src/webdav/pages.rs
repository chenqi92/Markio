//! 翻页翻到什么时候算没完没了。
//!
//! 只看下一页的地址重没重复不够：有的服务器每次都给一个新地址、新令牌，内容却总是那
//! 几个，照着翻能翻到内存用光。

use std::collections::HashSet;
use std::collections::hash_map::RandomState;
use std::hash::BuildHasher;

use markio_base::{Error, Result};

/// 一次最多列这么多个。正常人的文档库到不了这个数的零头。
pub(crate) const MOST_ENTRIES: usize = 500_000;
/// 连着这么多页都是空的，后面多半也是。对象存储里删掉的旧东西太多时会有几页空的。
const MOST_IDLE: usize = 200;

/// 一页一页翻下来有没有进展。
#[derive(Default)]
pub(crate) struct Progress {
    /// 见过的名字，只记摘要，免得再占一份内存。
    seen: HashSet<u64>,
    hasher: RandomState,
    idle: usize,
}

impl Progress {
    /// 翻完一页，还要接着翻。报错就是不值得再翻了。
    pub fn turn<'a>(&mut self, names: impl Iterator<Item = &'a str>) -> Result<()> {
        let (mut any, mut fresh) = (false, false);
        for name in names {
            any = true;
            fresh |= self.seen.insert(self.hasher.hash_one(name));
        }
        self.idle = if any { 0 } else { self.idle + 1 };
        if any && !fresh {
            return Err(Error::corrupt("翻页翻出来的都是前面有过的，没有再翻"));
        }
        if self.idle > MOST_IDLE || self.seen.len() > MOST_ENTRIES {
            return Err(Error::corrupt("翻页没有尽头"));
        }
        Ok(())
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn 有新的就接着翻没新的就停() {
        let mut pages = Progress::default();
        assert!(pages.turn(["a", "b"].into_iter()).is_ok());
        assert!(pages.turn(["b", "c"].into_iter()).is_ok(), "翻页时正好有人在改，会有个别重复");
        assert!(pages.turn(["c", "a"].into_iter()).is_err());
    }

    #[test]
    fn 空的可以有几页但不能一直空() {
        let mut pages = Progress::default();
        for _ in 0..MOST_IDLE {
            pages.turn(std::iter::empty()).unwrap();
        }
        pages.turn(["a"].into_iter()).unwrap();
        for _ in 0..MOST_IDLE {
            pages.turn(std::iter::empty()).unwrap();
        }
        assert!(pages.turn(std::iter::empty()).is_err());
    }
}
