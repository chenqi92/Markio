//! 脾气各不相同的对象存储，都要守同一份契约。

use markio_sources::s3::{Addressing, Keys, Place, S3, S3Options, Secret};
use markio_sources::testing::contract;
use markio_sources::{Source, WriteSafety};

use crate::server::{Bucket, Conditions, Manner};

async fn all_keep(manners: impl IntoIterator<Item = Manner>, safety: WriteSafety) {
    for manner in manners {
        eprintln!("{manner:?}");
        let bucket = Bucket::start(manner).await;
        let source = bucket.open();
        let found = source.capabilities().await.unwrap();
        assert_eq!((found.write, found.rename), (safety, false));
        assert!(bucket.state.keys().is_empty(), "探测用的临时对象没有收走");
        contract::run(&source).await;
    }
}

#[tokio::test]
async fn 严格检查条件的服务() {
    let manners = [
        Manner::default(),
        Manner { delete_conditions: Conditions::Honor, ..Manner::default() },
        Manner { delete_conditions: Conditions::Unsupported, ..Manner::default() },
        Manner { put_tag: false, ..Manner::default() },
        Manner { page: 3, prefix: "我的 笔记/a+b", ..Manner::default() },
        Manner { encodes: false, session_token: Some("tok/en+1=="), ..Manner::default() },
    ];
    all_keep(manners, WriteSafety::Atomic).await;
}

#[tokio::test]
async fn 不看条件就覆盖的服务() {
    let blind = Manner { conditions: Conditions::Ignore, ..Manner::default() };
    let manners = [
        blind.clone(),
        Manner { put_tag: false, page: 3, ..blind.clone() },
        Manner { conditions: Conditions::Unsupported, delete_conditions: Conditions::Unsupported, ..blind },
    ];
    all_keep(manners, WriteSafety::CompareThenWrite).await;
}

/// 对着真的服务跑同一份契约，平时不跑。前缀下面要是空的、可以随便写，跑完留下的对象不
/// 收拾。
#[tokio::test]
#[ignore = "要先设好 MARKIO_S3_ENDPOINT、REGION、BUCKET、PREFIX、ACCESS_KEY、SECRET_KEY"]
async fn 真的服务() {
    let var = |name: &str| std::env::var(format!("MARKIO_S3_{name}")).unwrap_or_else(|_| panic!("没有设置 {name}"));
    let place = Place {
        endpoint: var("ENDPOINT"),
        region: var("REGION"),
        bucket: var("BUCKET"),
        prefix: var("PREFIX"),
        // 云厂商大多要 `virtual`，自己架的大多用不着。
        addressing: match std::env::var("MARKIO_S3_ADDRESSING").as_deref() {
            Ok("virtual") => Addressing::VirtualHost,
            _ => Addressing::Path,
        },
    };
    let keys = Keys { access_key: var("ACCESS_KEY"), secret_key: Secret::new(var("SECRET_KEY")), session_token: None };
    let options = S3Options { allow_insecure_http: true, ..S3Options::default() };
    let source = S3::open(place, keys, options).unwrap();
    eprintln!("{:?}", source.probe().await.unwrap());
    contract::run(&source).await;
}
