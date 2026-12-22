//! 把对外的进程关起来。
//!
//! 它要面对所有人。就算有一天被攻破，也只碰得到自己的数据目录，看不到同一台机器上的
//! 内部文档，也连不到别的地方去。用的是 Linux 自带的 Landlock，不需要管理员权限；别的
//! 系统没有对应的东西，那时想真正隔开就放两台机器。

use std::path::Path;

use markio_base::{Error, Result};

/// 从这一刻起，当前线程和之后由它起的线程都只能碰 `data`，不能再监听也不能往外连。
/// 已经打开的端口不受影响。返回系统是不是真的照做了。
///
/// 只对调用它的线程生效，所以要在起其他线程之前调用。
#[cfg(target_os = "linux")]
pub fn confine(data: &Path) -> Result<bool> {
    use landlock::{
        ABI, Access, AccessFs, AccessNet, PathBeneath, PathFd, Ruleset, RulesetAttr, RulesetCreatedAttr, RulesetStatus,
    };
    let every = AccessFs::from_all(ABI::V5);
    let confined = || -> std::result::Result<RulesetStatus, Box<dyn std::error::Error>> {
        let rules = Ruleset::default()
            .handle_access(every)?
            .handle_access(AccessNet::BindTcp | AccessNet::ConnectTcp)?
            .create()?
            .add_rule(PathBeneath::new(PathFd::new(data)?, every))?;
        Ok(rules.restrict_self()?.ruleset)
    };
    let status = confined().map_err(|e| Error::internal(format!("关不起来：{e}")))?;
    // 老一点的内核只认得其中一部分规则，照样有用，但不算“真的连不出去”。
    Ok(status == RulesetStatus::FullyEnforced)
}

#[cfg(not(target_os = "linux"))]
pub fn confine(_: &Path) -> Result<bool> {
    Ok(false)
}
