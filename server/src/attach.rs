//! 在同一台机器上，由里面这一半把对外的那一半带起来：另一个进程，另一个数据库。

use std::net::{IpAddr, Ipv4Addr, Ipv6Addr, SocketAddr};
use std::path::PathBuf;
use std::process::Stdio;
use std::time::Duration;

use base64::Engine as _;
use base64::engine::general_purpose::URL_SAFE_NO_PAD;
use markio_base::{Error, Result};
use rand::RngExt;
use tokio::io::{AsyncBufReadExt, AsyncWriteExt, BufReader};
use tokio::process::{Child, ChildStdin, Command};

use crate::courier::Courier;

/// 怎么起它。
#[derive(Debug, Clone)]
pub struct Attached {
    pub program: PathBuf,
    pub data: PathBuf,
    pub listen: SocketAddr,
    pub trust_proxy: bool,
}

impl Attached {
    /// 起来，接上，倒了再扶起来，直到里面停下。
    pub async fn keep(self, courier: Courier) {
        let mut pause = Duration::from_secs(1);
        loop {
            match self.start().await {
                // `_pipe` 一断，它就知道该停了。
                Ok((mut child, _pipe, address, code)) => {
                    match courier.connect(&address, &code).await {
                        Ok(()) => pause = Duration::from_secs(1),
                        Err(e) => tracing::error!("对外的那一半起来了，但是接不上：{e}"),
                    }
                    match child.wait().await {
                        Ok(status) => tracing::error!("对外的那一半停了：{status}"),
                        Err(e) => tracing::error!("对外的那一半：{e}"),
                    }
                }
                Err(e) => tracing::error!("对外的那一半起不来：{e}"),
            }
            tokio::time::sleep(pause).await;
            pause = (pause * 2).min(Duration::from_secs(60));
        }
    }

    async fn start(&self) -> Result<(Child, ChildStdin, String, String)> {
        let mut command = Command::new(&self.program);
        command.arg("outside").arg("--attached").arg("--data").arg(&self.data);
        command.arg("--listen").arg(self.listen.to_string());
        if self.trust_proxy {
            command.arg("--trust-proxy");
        }
        // 里面的环境变量里可能有密钥，不带过去。
        command.env_clear();
        for keep in ["MARKIO_LOG", "SYSTEMROOT"] {
            if let Some(value) = std::env::var_os(keep) {
                command.env(keep, value);
            }
        }
        command.stdin(Stdio::piped()).stdout(Stdio::piped()).kill_on_drop(true);
        let mut child = command.spawn()?;
        let (Some(mut pipe), Some(out)) = (child.stdin.take(), child.stdout.take()) else {
            return Err(Error::internal("接不上它的输入输出"));
        };
        // 连接码每次起都换，从管道里递过去：写在命令行里，同一台机器上的人都看得见。
        let code = format!("ml_{}", URL_SAFE_NO_PAD.encode(rand::rng().random::<[u8; 24]>()));
        pipe.write_all(format!("{code}\n").as_bytes()).await?;
        let mut first = String::new();
        let mut out = BufReader::new(out);
        tokio::time::timeout(Duration::from_secs(20), out.read_line(&mut first))
            .await
            .map_err(|_| Error::offline("等了 20 秒还没起来"))??;
        let at: SocketAddr = first.trim().parse().map_err(|_| Error::offline("没有起来，原因在上面的日志里"))?;
        Ok((child, pipe, format!("http://{}", reachable(at)), code))
    }
}

/// 监听在“所有地址”上的，从本机连过去要写成回环地址。
fn reachable(at: SocketAddr) -> SocketAddr {
    let ip = match at.ip() {
        IpAddr::V4(ip) if ip.is_unspecified() => Ipv4Addr::LOCALHOST.into(),
        IpAddr::V6(ip) if ip.is_unspecified() => Ipv6Addr::LOCALHOST.into(),
        ip => ip,
    };
    SocketAddr::new(ip, at.port())
}
