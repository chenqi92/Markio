//! 把同步的结果说给人听。

use markio_app::Clash;
use markio_sync::{Action, Held, Report, Side};

pub fn report(report: &Report) {
    actions(&report.actions);
    for path in &report.waiting {
        println!("等着传  {path}（那边只能看，不能写）");
    }
    for blocked in &report.blocked {
        println!("没法同步 {}：{}", blocked.path, blocked.reason);
    }
    for held in &report.held {
        println!("{}", held_line(held));
    }
    for (path, e) in &report.errors {
        eprintln!("{path}：{e}");
    }
    if report.partial {
        println!("有的文件夹这次没能列全，所以没有删任何东西");
    }
}

pub fn actions(actions: &[Action]) {
    for action in actions {
        println!("{}", action_line(action));
    }
}

fn action_line(action: &Action) -> String {
    match action {
        Action::Pulled(p) => format!("取回    {p}"),
        Action::Pushed(p) => format!("上传    {p}"),
        Action::Merged(p) => format!("合并    {p}"),
        Action::Clashed { path, copy } => format!("冲突    {path}，你的那份在 {copy}"),
        Action::RenamedLocal { from, to } | Action::RenamedRemote { from, to } => format!("改名    {from} → {to}"),
        Action::TrashedLocal(p) => format!("进回收站 {p}"),
        Action::RemovedRemote(p) => format!("删除    {p}"),
        Action::Restored(p) => format!("留下    {p}（一边删了，另一边改过）"),
    }
}

fn held_line(held: &Held) -> String {
    let (gone, target) = match held.missing_on {
        Side::Local => ("这台电脑上", "那边"),
        Side::Remote => ("那边", "这台电脑"),
    };
    let few: Vec<_> = held.paths.iter().take(3).map(ToString::to_string).collect();
    format!(
        "{gone}少了 {} 篇（共 {} 篇），例如 {}。先没有动{target}上的。确实删了就运行 markio approve，不是就运行 markio put-back",
        held.paths.len(),
        held.total,
        few.join("、")
    )
}

pub fn clashes(clashes: &[Clash]) {
    if clashes.is_empty() {
        println!("没有合不上的");
    }
    for Clash { copy, original } in clashes {
        match original {
            Some(original) => {
                println!("{} 有合不上的地方，另一份在 {}。看完把多余的那份删掉就行", original.path, copy.path)
            }
            None => println!("{} 的原文已经不在了", copy.path),
        }
    }
}
