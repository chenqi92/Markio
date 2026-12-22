//! `markio`：在没有图形界面的机器上，让一个文件夹和服务端、NAS、对象存储保持一致。

mod say;

use std::fs;
use std::io::{ErrorKind, IsTerminal, stdin};
use std::path::{Path, PathBuf};
use std::process::ExitCode;
use std::sync::Arc;

use clap::{ArgGroup, Args, Parser, Subcommand};
use markio_app::{App, Bucket, Event, Folder, Origin, Place, SecretFile, SignedIn};
use markio_base::{Code, Error, Result};
use markio_sync::Report;

/// 让一个文件夹和服务端、NAS、对象存储保持一致。
#[derive(Parser)]
#[command(name = "markio", version, about, disable_help_subcommand = true)]
struct Cli {
    /// 连接、登录和同步记录放在哪里。
    #[arg(long, global = true, env = "MARKIO_HOME")]
    home: Option<PathBuf>,
    #[command(subcommand)]
    command: Command,
}

#[derive(Subcommand)]
enum Command {
    /// 把一个文件夹和别处的一份连起来。密码从标准输入读。
    Connect(Box<Connect>),
    /// 同步一次，或者一直开着。
    Sync {
        folder: Option<PathBuf>,
        /// 一直开着，有变化就同步。
        #[arg(long)]
        watch: bool,
    },
    /// 看看有没有合不上、等你来选的。
    Status { folder: Option<PathBuf> },
    /// 确认那一大批确实是删掉的。
    Approve { folder: Option<PathBuf> },
    /// 不是有意删的，从还有的那一边补回来。
    PutBack { folder: Option<PathBuf> },
}

#[derive(Args)]
#[command(group = ArgGroup::new("where").required(true).args(["server", "webdav", "s3"]))]
struct Connect {
    folder: PathBuf,
    /// Markio 服务端的地址。
    #[arg(long)]
    server: Option<String>,
    /// WebDAV 上那个文件夹的地址。
    #[arg(long)]
    webdav: Option<String>,
    /// 对象存储的端点，例如 https://s3.us-east-1.amazonaws.com。
    #[arg(long, requires = "bucket")]
    s3: Option<String>,
    /// 账号。对象存储填访问密钥的编号，密码处填私钥。
    #[arg(long, default_value = "")]
    name: String,
    /// 第一次加入服务端时用邀请码。
    #[arg(long, requires = "server")]
    code: Option<String>,
    /// 服务端上库的名字。只有一个库时可以不写。
    #[arg(long, requires = "server")]
    library: Option<String>,
    #[arg(long, requires = "s3")]
    bucket: Option<String>,
    #[arg(long, requires = "s3", default_value = "us-east-1")]
    region: String,
    /// 只同步桶里的这个文件夹。
    #[arg(long, requires = "s3", default_value = "")]
    inside: String,
    /// 桶名放在域名里。
    #[arg(long, requires = "s3")]
    virtual_host: bool,
    /// 那边还没有这个文件夹时建一个。
    #[arg(long, requires = "webdav")]
    create: bool,
    /// 地址是 http:// 也连。密码和文档会明文传输。
    #[arg(long, conflicts_with = "server")]
    insecure: bool,
    /// 这台设备叫什么，会写进冲突副本的名字里。
    #[arg(long)]
    device: Option<String>,
}

/// 有事要人处理时的退出码，脚本可以据此提醒。
const NEEDS_YOU: u8 = 2;

#[tokio::main]
async fn main() -> ExitCode {
    match run(Cli::parse()).await {
        Ok(true) => ExitCode::SUCCESS,
        Ok(false) => ExitCode::from(NEEDS_YOU),
        Err(e) => {
            eprintln!("{e}");
            ExitCode::FAILURE
        }
    }
}

async fn run(cli: Cli) -> Result<bool> {
    let home = cli.home.or_else(default_home);
    let home = home.ok_or_else(|| Error::invalid("找不到放数据的地方，用 --home 指定一个"))?;
    fs::create_dir_all(&home)?;
    if let Command::Connect(form) = &cli.command
        && let Some(device) = &form.device
    {
        fs::write(home.join("device"), device)?;
    }
    let device = match fs::read_to_string(home.join("device")) {
        Err(e) if e.kind() == ErrorKind::NotFound => "命令行".to_owned(),
        other => other?,
    };
    let app = App::open(&home, device.trim(), Arc::new(SecretFile::open(&home)?))?;
    match cli.command {
        Command::Connect(form) => connect(&app, *form).await,
        Command::Sync { folder, watch: true } => watch(&app, folder.as_deref()).await,
        Command::Sync { folder, watch: false } => once(&app, &find(&app, folder.as_deref())?).await,
        Command::Status { folder } => {
            let place = find(&app, folder.as_deref())?;
            app.refresh(&place.id).await?;
            let clashes = app.clashes(Some(&place.id))?;
            say::clashes(&clashes);
            Ok(clashes.is_empty())
        }
        Command::Approve { folder } => answer(&app, folder.as_deref(), true).await,
        Command::PutBack { folder } => answer(&app, folder.as_deref(), false).await,
    }
}

fn default_home() -> Option<PathBuf> {
    let from = |name: &str| std::env::var_os(name).filter(|v| !v.is_empty()).map(PathBuf::from);
    if cfg!(windows) {
        return from("LOCALAPPDATA").map(|dir| dir.join("Markio"));
    }
    if cfg!(target_os = "macos") {
        return from("HOME").map(|dir| dir.join("Library/Application Support/Markio"));
    }
    from("XDG_DATA_HOME").or_else(|| from("HOME").map(|dir| dir.join(".local/share"))).map(|dir| dir.join("markio"))
}

async fn connect(app: &App, form: Connect) -> Result<bool> {
    fs::create_dir_all(&form.folder)?;
    let folder = form.folder.canonicalize()?;
    let before = app.places().into_iter().map(|(place, _)| place).find(|place| is_at(place, &folder));
    let place = match &form.server {
        Some(server) => to_server(app, &form, server, &folder, before).await?,
        None => to_storage(app, &form, &folder, before).await?,
    };
    println!("{} 已连到“{}”", folder.display(), place.name);
    Ok(true)
}

async fn to_server(app: &App, form: &Connect, server: &str, folder: &Path, before: Option<Place>) -> Result<Place> {
    let signed = app.sign_in(server, &form.name, &ask_password()?, form.code.as_deref()).await?;
    let library = pick(&signed, form.library.as_deref())?;
    let origin = Origin::Server { address: server.trim().to_owned(), library: library.clone() };
    match before {
        // 只是重新登录，之前同步到哪里都还记得。
        Some(place) if place.origin == origin => {
            app.renew(&place.id, &signed).await?;
            return Ok(place);
        }
        Some(other) => app.remove_place(&other.id)?,
        None => {}
    }
    app.add_library(&signed, &library, Some(folder)).await
}

async fn to_storage(app: &App, form: &Connect, folder: &Path, before: Option<Place>) -> Result<Place> {
    let origin = match (&form.webdav, &form.s3) {
        (Some(address), _) => {
            Origin::Webdav { address: address.clone(), user: form.name.clone(), insecure: form.insecure }
        }
        (None, Some(endpoint)) => Origin::S3(Bucket {
            endpoint: endpoint.clone(),
            region: form.region.clone(),
            bucket: form.bucket.clone().unwrap_or_default(),
            folder: form.inside.clone(),
            virtual_host: form.virtual_host,
            access_key: form.name.clone(),
            insecure: form.insecure,
        }),
        (None, None) => return Err(Error::invalid("用 --server、--webdav 或 --s3 说明连到哪里")),
    };
    // 不用登录的共享没有密码可填。
    let secret = if form.name.is_empty() { String::new() } else { ask_password()? };
    if form.create {
        app.make_remote(&origin, &secret).await?;
    }
    match before {
        Some(place) if place.origin == origin => {
            app.change_secret(&place.id, &secret).await?;
            return Ok(place);
        }
        Some(other) => app.remove_place(&other.id)?,
        None => {}
    }
    let name = folder.file_name().map_or_else(|| "笔记".into(), |name| name.to_string_lossy());
    app.add_remote(&name, origin, &secret, Some(folder)).await
}

fn ask_password() -> Result<String> {
    if stdin().is_terminal() {
        eprint!("密码：");
    }
    let mut line = String::new();
    stdin().read_line(&mut line)?;
    let password = line.trim_end_matches(['\r', '\n']);
    if password.is_empty() { Err(Error::invalid("没有收到密码")) } else { Ok(password.to_owned()) }
}

fn pick(signed: &SignedIn, wanted: Option<&str>) -> Result<String> {
    let names = signed.libraries.iter().map(|c| c.name.clone()).collect::<Vec<_>>().join("、");
    let mut fits = signed.libraries.iter().filter(|c| wanted.is_none_or(|w| w == c.name || w == c.id));
    match (fits.next(), fits.next()) {
        (Some(card), None) => Ok(card.id.clone()),
        (None, _) if names.is_empty() => Err(Error::not_found("服务端上还没有你能看的库")),
        (None, _) => Err(Error::not_found(format!("没有这个库，现有：{names}"))),
        (Some(_), Some(_)) => Err(Error::invalid(format!("用 --library 说明是哪一个：{names}"))),
    }
}

fn is_at(place: &Place, folder: &Path) -> bool {
    matches!(&place.folder, Folder::Chosen(at) if at == folder)
}

/// 不说是哪个文件夹时，只连了一个才算数。
fn find(app: &App, folder: Option<&Path>) -> Result<Place> {
    let mut places: Vec<Place> = app.places().into_iter().map(|(place, _)| place).collect();
    if let Some(folder) = folder {
        let folder = folder.canonicalize()?;
        let found = places.into_iter().find(|place| is_at(place, &folder));
        return found.ok_or_else(|| Error::not_found(format!("{} 还没有连接，先用 markio connect", folder.display())));
    }
    match places.len() {
        0 => Err(Error::not_found("还没有连接任何文件夹，先用 markio connect")),
        1 => Ok(places.remove(0)),
        _ => Err(Error::invalid("连接了好几个文件夹，说明一下是哪一个")),
    }
}

async fn once(app: &App, place: &Place) -> Result<bool> {
    let run = app.sync(&place.id);
    tokio::pin!(run);
    let report = tokio::select! {
        report = &mut run => report?,
        // 收到停止时不丢下写了一半的那篇，等它收尾。
        _ = tokio::signal::ctrl_c() => { app.stop(); run.await? }
    };
    finish(report)
}

fn finish(report: Option<Report>) -> Result<bool> {
    let report = report.unwrap_or_default();
    say::report(&report);
    match &report.stopped {
        Some(e) => Err(e.clone()),
        None => Ok(report.is_clean()),
    }
}

/// 一直开着。不说是哪个文件夹就全部一起。
async fn watch(app: &App, folder: Option<&Path>) -> Result<bool> {
    let mut events = app.events();
    let only = folder.map(|folder| find(app, Some(folder))).transpose()?;
    if app.places().is_empty() {
        find(app, None)?;
    }
    let keep_going = async {
        match &only {
            Some(place) => app.tend(&place.id).await,
            None => {
                app.run().await;
                Ok(())
            }
        }
    };
    let talk = async {
        let mut trouble = None;
        while let Ok(event) = events.recv().await {
            match event {
                Event::Synced { actions, .. } => say::actions(&actions),
                Event::Status { place } => {
                    let found = app.places().into_iter().find(|(at, _)| at.id == place);
                    let Some((place, status)) = found.filter(|(_, status)| !status.syncing) else { continue };
                    if status.trouble != trouble {
                        trouble.clone_from(&status.trouble);
                        match status.trouble {
                            // 再试也没用，要重新登录。
                            Some(e) if e.is(Code::Unauthorized) || e.is(Code::Forbidden) => return Err(e),
                            Some(e) => eprintln!("“{}”{e}，过一会儿再试", place.name),
                            None => println!("“{}”又连上了", place.name),
                        }
                    }
                }
                _ => {}
            }
        }
        Ok(true)
    };
    tokio::select! {
        result = keep_going => result.map(|()| true),
        result = talk => result,
        _ = tokio::signal::ctrl_c() => Ok(true),
    }
}

async fn answer(app: &App, folder: Option<&Path>, really: bool) -> Result<bool> {
    let place = find(app, folder)?;
    let report = app.sync(&place.id).await?.unwrap_or_default();
    if report.held.is_empty() {
        println!("没有等你确认的事");
        return finish(Some(report));
    }
    finish(if really { app.approve(&place.id).await? } else { app.put_back(&place.id).await? })
}
