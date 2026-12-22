use std::path::PathBuf;
use std::time::Duration;

#[derive(Debug, Clone)]
pub struct Config {
    /// 数据库、回收站放在这里。库本身可以在别处。
    pub data: PathBuf,
    /// 单个文件的上限。
    pub max_file: u64,
    /// 隔多久去磁盘上看一次有没有人绕过服务端改了文件。
    pub scan_every: Duration,
    /// 一直连着的事件流，没有事的时候隔多久出一声，免得中间的代理以为断了。
    pub heartbeat: Duration,
    /// 前面有反向代理时才相信它报的访客地址，否则谁都能伪造。
    pub trust_proxy: bool,
}

impl Config {
    pub fn new(data: impl Into<PathBuf>) -> Self {
        Self {
            data: data.into(),
            max_file: 100 * 1024 * 1024,
            scan_every: Duration::from_secs(300),
            heartbeat: Duration::from_secs(20),
            trust_proxy: false,
        }
    }
}
