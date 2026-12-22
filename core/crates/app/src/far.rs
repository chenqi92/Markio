//! 原件所在的那一头：Markio 服务端、WebDAV、对象存储。

use std::sync::Arc;
use std::time::Duration;

use markio_base::{Error, Result};
use markio_sources::Source;
use markio_sources::s3::{self, Addressing, Keys, S3, S3Options};
use markio_sources::server::{Server, ServerSource};
use markio_sources::webdav::{self, Auth, Limits, Secret, WebDav, WebDavOptions};
use serde::{Deserialize, Serialize};

use crate::place::Origin;

/// 那一头的脾气。测一次记下来，不用每次打开都往人家那里写几个试探的文件。
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default, Serialize, Deserialize)]
#[serde(rename_all = "snake_case")]
pub(crate) enum Traits {
    #[default]
    Unknown,
    Webdav(webdav::Findings),
    S3(s3::Findings),
}

pub(crate) enum Far {
    Server(ServerSource),
    Webdav(WebDav),
    S3(S3),
}

impl Far {
    /// `secret` 对服务端是登录令牌，对 WebDAV 是密码，对对象存储是私钥。
    pub async fn open(origin: &Origin, secret: &str, known: Traits, look_only: bool) -> Result<Self> {
        match origin {
            Origin::Here => Err(Error::internal("这个来源没有另一头")),
            Origin::Server { address, library } => {
                Ok(Self::Server(Server::resume(address, secret).await?.library(library)))
            }
            Origin::Webdav { address, user, insecure } => {
                let auth = match user.trim() {
                    "" => Auth::Anonymous,
                    user => Auth::Password { user: user.to_owned(), password: Secret::new(secret) },
                };
                let options = WebDavOptions {
                    limits: limits(address),
                    allow_insecure_http: *insecure,
                    read_only: look_only,
                    findings: if let Traits::Webdav(findings) = known { Some(findings) } else { None },
                };
                WebDav::open(address, auth, options).map(Self::Webdav)
            }
            Origin::S3(at) => {
                let place = s3::Place {
                    endpoint: at.endpoint.clone(),
                    region: at.region.clone(),
                    bucket: at.bucket.clone(),
                    prefix: at.folder.clone(),
                    addressing: if at.virtual_host { Addressing::VirtualHost } else { Addressing::Path },
                };
                let keys =
                    Keys { access_key: at.access_key.clone(), secret_key: Secret::new(secret), session_token: None };
                let options = S3Options {
                    limits: Limits::default(),
                    allow_insecure_http: at.insecure,
                    read_only: look_only,
                    findings: if let Traits::S3(findings) = known { Some(findings) } else { None },
                };
                S3::open(place, keys, options).map(Self::S3)
            }
        }
    }

    pub fn source(&self) -> Arc<dyn Source> {
        match self {
            Self::Server(server) => Arc::new(server.clone()),
            Self::Webdav(dav) => Arc::new(dav.clone()),
            Self::S3(bucket) => Arc::new(bucket.clone()),
        }
    }

    pub fn traits(&self) -> Traits {
        match self {
            Self::Server(_) => Traits::Unknown,
            Self::Webdav(dav) => dav.findings().map_or(Traits::Unknown, Traits::Webdav),
            Self::S3(bucket) => bucket.findings().map_or(Traits::Unknown, Traits::S3),
        }
    }

    /// 那边还没有这个文件夹，建一个。
    pub async fn make_root(&self) -> Result<()> {
        match self {
            Self::Server(_) => Err(Error::unsupported("库要到服务端上去建")),
            Self::Webdav(dav) => dav.create_root().await,
            // 对象存储里没有文件夹，写进去第一篇就有了。
            Self::S3(_) => Ok(()),
        }
    }

    /// 有变化会自己说的。别的只能隔一阵去看。
    pub fn tells(&self) -> bool {
        matches!(self, Self::Server(_))
    }

    /// 等到那边有变化，或者等够了时间。
    pub async fn wait(&self, longest: Duration) {
        match self {
            // 出错也算有动静，让下一轮同步去看是怎么回事。
            Self::Server(server) => drop(server.wait(longest).await),
            Self::Webdav(_) | Self::S3(_) => std::future::pending().await,
        }
    }
}

fn limits(address: &str) -> Limits {
    // 坚果云按次数限流，几个一起问很快就被拦下。
    if address.contains("jianguoyun.com") { Limits { concurrency: 1, ..Limits::default() } } else { Limits::default() }
}
