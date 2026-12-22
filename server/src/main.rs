use std::net::SocketAddr;
use std::path::PathBuf;
use std::process::ExitCode;
use std::time::Duration;

use axum::Router;
use clap::{Args, Parser, Subcommand};
use markio_base::{Error, Result};
use markio_server::{Attached, Config, Inside, Outside};
use tokio::net::TcpListener;

/// 停下来之前，给正在处理的请求这么久做完。
const PATIENCE: Duration = Duration::from_secs(5);

/// Markio 的服务端。
#[derive(Parser)]
#[command(name = "markio-server", version, about, disable_help_subcommand = true)]
struct Cli {
    #[command(subcommand)]
    command: Command,
}

#[derive(Subcommand)]
enum Command {
    /// 启动。
    Serve {
        /// 数据放在哪里。
        #[arg(long, env = "MARKIO_DATA", default_value = "markio-data")]
        data: PathBuf,
        /// 监听的地址。对外开放前，先在前面放一个带 HTTPS 的反向代理。
        #[arg(long, env = "MARKIO_LISTEN", default_value = "127.0.0.1:8750")]
        listen: SocketAddr,
        /// 前面有反向代理，相信它报的访客地址。
        #[arg(long, env = "MARKIO_TRUST_PROXY")]
        trust_proxy: bool,
        /// 隔多少秒去磁盘上看一次有没有直接改过的文件。
        #[arg(long, env = "MARKIO_SCAN_SECONDS", default_value_t = 300, value_parser = clap::value_parser!(u64).range(5..))]
        scan_seconds: u64,
        /// 同时在这个地址对外：帮助中心和访客的会话。另起一个进程，手里没有内部文档。
        #[arg(long, env = "MARKIO_OUTSIDE")]
        outside: Option<SocketAddr>,
    },
    /// 只启动对外的那一半，放在另一台有公网的机器上。第一次会给出连接码，在里面那一半的
    /// 设置里填上。
    Outside(OutsideForm),
    /// 把服务器上的一个文件夹加进来，大家都能看。服务端下次启动时生效。
    AddLibrary {
        name: String,
        folder: PathBuf,
        #[arg(long, env = "MARKIO_DATA", default_value = "markio-data")]
        data: PathBuf,
    },
    /// 给某位成员换密码，从标准输入读。他的所有设备都要重新登录。
    ResetPassword {
        #[arg(long, env = "MARKIO_DATA", default_value = "markio-data")]
        data: PathBuf,
        name: String,
    },
}

#[derive(Args)]
struct OutsideForm {
    #[arg(long, env = "MARKIO_OUTSIDE_DATA", default_value = "markio-outside")]
    data: PathBuf,
    #[arg(long, env = "MARKIO_OUTSIDE_LISTEN", default_value = "127.0.0.1:8751")]
    listen: SocketAddr,
    #[arg(long, env = "MARKIO_TRUST_PROXY")]
    trust_proxy: bool,
    /// 换一个连接码，旧的马上失效。
    #[arg(long)]
    new_code: bool,
    /// 由里面那一半带起来的。
    #[arg(long, hide = true)]
    attached: bool,
}

fn main() -> ExitCode {
    let filter = tracing_subscriber::EnvFilter::try_from_env("MARKIO_LOG").unwrap_or_else(|_| "info".into());
    // 标准输出留给要让人或脚本读的东西，日志走标准错误。
    tracing_subscriber::fmt().with_env_filter(filter).with_target(false).with_writer(std::io::stderr).init();
    match run(Cli::parse().command) {
        Ok(()) => ExitCode::SUCCESS,
        Err(e) => {
            tracing::error!("{e}");
            ExitCode::FAILURE
        }
    }
}

fn run(command: Command) -> Result<()> {
    match command {
        // 要在起任何线程之前把自己关起来，所以这里还没有异步。
        Command::Outside(form) => outside(form),
        command => runtime()?.block_on(run_inside(command)),
    }
}

fn runtime() -> Result<tokio::runtime::Runtime> {
    Ok(tokio::runtime::Builder::new_multi_thread().enable_all().build()?)
}

async fn run_inside(command: Command) -> Result<()> {
    match command {
        Command::Serve { data, listen, trust_proxy, scan_seconds, outside } => {
            let every = Duration::from_secs(scan_seconds);
            serve(Config { trust_proxy, scan_every: every, ..Config::new(data) }, listen, outside).await
        }
        Command::AddLibrary { name, folder, data } => {
            let card = Inside::open(Config::new(data)).await?.libraries.add(&name, &folder, None).await?;
            println!("加好了：{}", card.name);
            Ok(())
        }
        Command::ResetPassword { data, name } => {
            let mut password = String::new();
            std::io::stdin().read_line(&mut password)?;
            let inside = Inside::open(Config::new(data)).await?;
            inside.members.reset_password(&name, password.trim_end_matches(['\r', '\n'])).await?;
            println!("换好了");
            Ok(())
        }
        Command::Outside(form) => outside(form),
    }
}

fn outside(form: OutsideForm) -> Result<()> {
    std::fs::create_dir_all(&form.data)?;
    let listener = std::net::TcpListener::bind(form.listen).map_err(|e| Error::from(e).context(form.listen))?;
    listener.set_nonblocking(true)?;
    let mut given = String::new();
    if form.attached {
        std::io::stdin().read_line(&mut given)?;
    }
    match markio_server::confine(&form.data) {
        Ok(true) => tracing::info!("已经关在 {} 里，连不出去", form.data.display()),
        Ok(false) => tracing::warn!("这个系统不能把进程完全关起来。要和内部文档隔开，请放在另一台机器上"),
        Err(e) => tracing::warn!("{e}"),
    }
    runtime()?.block_on(serve_outside(form, listener, given))
}

async fn serve_outside(form: OutsideForm, listener: std::net::TcpListener, given: String) -> Result<()> {
    let outside = Outside::open(&form.data, form.trust_proxy).await?;
    let at = listener.local_addr()?;
    if form.attached {
        outside.use_code(&given).await?;
        println!("{at}");
    } else {
        println!("对外的那一半在 http://{at}");
        let code = if form.new_code { Some(outside.new_code().await?) } else { outside.first_code().await? };
        if let Some(code) = code {
            println!("连接码：{code}");
        }
    }
    tokio::spawn(outside.clone().keep_tidy());
    let listener = TcpListener::from_std(listener)?;
    let stop = async move {
        if form.attached {
            // 带起它的那一半停了，管道就断了，这里也跟着停。
            tokio::select! { () = asked_to_stop() => {}, () = left_alone() => {} }
        } else {
            asked_to_stop().await;
        }
    };
    answer_until(stop, listener, outside.router()).await
}

/// 一直应答，到让停的时候为止。
async fn answer_until(
    stop: impl Future<Output = ()> + Send + 'static,
    listener: TcpListener,
    router: Router,
) -> Result<()> {
    let (told, stopping) = tokio::sync::oneshot::channel();
    let stop = async move {
        stop.await;
        let _ = told.send(());
    };
    let app = router.into_make_service_with_connect_info::<SocketAddr>();
    // 有的请求会一直连着，不会自己结束，不能等它们。
    let too_long = async {
        let _ = stopping.await;
        tokio::time::sleep(PATIENCE).await;
    };
    tokio::select! {
        done = axum::serve(listener, app).with_graceful_shutdown(stop).into_future() => Ok(done?),
        () = too_long => Ok(()),
    }
}

/// 等到标准输入被关上。
async fn left_alone() {
    let (gone, wait) = tokio::sync::oneshot::channel();
    // 读标准输入没法取消，放在自己的线程里，不拖住退出。
    std::thread::spawn(move || {
        let _ = std::io::copy(&mut std::io::stdin(), &mut std::io::sink());
        let _ = gone.send(());
    });
    let _ = wait.await;
}

async fn serve(config: Config, listen: SocketAddr, outside: Option<SocketAddr>) -> Result<()> {
    let every = config.scan_every;
    let attached = match outside {
        Some(listen) => Some(Attached {
            program: std::env::current_exe()?,
            data: config.data.join("outside"),
            listen,
            trust_proxy: config.trust_proxy,
        }),
        None => None,
    };
    let inside = Inside::open(config).await?;
    let listener = TcpListener::bind(listen).await.map_err(|e| Error::from(e).context(listen))?;
    // 端口占上了再打印，脚本可以拿这一行当“已经起来”的信号。
    println!("Markio 服务端在 http://{}", listener.local_addr()?);
    if let Some(code) = inside.members.first_invite().await? {
        println!("第一位管理员的邀请码：{code}");
    }
    tokio::spawn(inside.libraries.clone().keep_scanning(every));
    tokio::spawn(inside.courier.clone().run());
    tokio::spawn(inside.publisher.clone().run());
    if let Some(attached) = attached {
        tokio::spawn(attached.keep(inside.courier.clone()));
    }
    answer_until(asked_to_stop(), listener, inside.router()).await
}

async fn asked_to_stop() {
    let interrupted = tokio::signal::ctrl_c();
    #[cfg(unix)]
    {
        use tokio::signal::unix::{SignalKind, signal};
        match signal(SignalKind::terminate()) {
            Ok(mut terminated) => {
                tokio::select! { _ = interrupted => {}, _ = terminated.recv() => {} }
            }
            Err(_) => drop(interrupted.await),
        }
    }
    #[cfg(not(unix))]
    drop(interrupted.await);
}
