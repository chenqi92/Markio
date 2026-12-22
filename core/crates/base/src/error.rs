use std::fmt;
use std::time::Duration;

use serde::{Deserialize, Serialize};

pub type Result<T, E = Error> = std::result::Result<T, E>;

/// 稳定的错误码。界面、接口、重试逻辑都只认它，不认错误文字。
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash, Serialize, Deserialize)]
#[serde(rename_all = "snake_case")]
#[non_exhaustive]
pub enum Code {
    /// 要找的东西不存在。
    NotFound,
    /// 版本对不上：别人先改过，或者目标已经存在。
    Conflict,
    /// 没登录，或者登录已经失效。
    Unauthorized,
    /// 登录了，但没有这项权限。
    Forbidden,
    /// 对方要求慢一点。
    RateLimited,
    /// 连不上、超时、连接中断。写操作报这个错时，写没写成是不知道的。
    Offline,
    /// 这个来源做不到。
    Unsupported,
    /// 输入不合法。
    Invalid,
    /// 超过大小限制。
    TooLarge,
    /// 数据损坏，或者对方的回应看不懂。
    Corrupt,
    /// 用户取消。
    Cancelled,
    /// 本机读写失败。
    Io,
    /// 其他内部错误。
    Internal,
}

impl Code {
    pub fn as_str(self) -> &'static str {
        match self {
            Code::NotFound => "not_found",
            Code::Conflict => "conflict",
            Code::Unauthorized => "unauthorized",
            Code::Forbidden => "forbidden",
            Code::RateLimited => "rate_limited",
            Code::Offline => "offline",
            Code::Unsupported => "unsupported",
            Code::Invalid => "invalid",
            Code::TooLarge => "too_large",
            Code::Corrupt => "corrupt",
            Code::Cancelled => "cancelled",
            Code::Io => "io",
            Code::Internal => "internal",
        }
    }

    /// 原样再试一次有没有可能成功。
    pub fn is_retryable(self) -> bool {
        matches!(self, Code::RateLimited | Code::Offline)
    }
}

impl fmt::Display for Code {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        f.write_str(self.as_str())
    }
}

/// 全仓库只有这一种错误类型。
///
/// `message` 给人看和写日志，不放密码、令牌、文档正文。
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Error {
    code: Code,
    message: String,
    retry_after: Option<Duration>,
}

impl Error {
    pub fn new(code: Code, message: impl Into<String>) -> Self {
        Self { code, message: message.into(), retry_after: None }
    }

    pub fn with_retry_after(mut self, wait: Duration) -> Self {
        self.retry_after = Some(wait);
        self
    }

    /// 在原有说明前面加上正在做的事，例如“读取 笔记/茶.md：连接超时”。
    pub fn context(mut self, doing: impl fmt::Display) -> Self {
        self.message = format!("{doing}：{}", self.message);
        self
    }

    pub fn code(&self) -> Code {
        self.code
    }

    pub fn message(&self) -> &str {
        &self.message
    }

    pub fn retry_after(&self) -> Option<Duration> {
        self.retry_after
    }

    pub fn is(&self, code: Code) -> bool {
        self.code == code
    }

    pub fn not_found(message: impl Into<String>) -> Self {
        Self::new(Code::NotFound, message)
    }

    pub fn conflict(message: impl Into<String>) -> Self {
        Self::new(Code::Conflict, message)
    }

    pub fn offline(message: impl Into<String>) -> Self {
        Self::new(Code::Offline, message)
    }

    pub fn invalid(message: impl Into<String>) -> Self {
        Self::new(Code::Invalid, message)
    }

    pub fn unsupported(message: impl Into<String>) -> Self {
        Self::new(Code::Unsupported, message)
    }

    pub fn corrupt(message: impl Into<String>) -> Self {
        Self::new(Code::Corrupt, message)
    }

    pub fn internal(message: impl Into<String>) -> Self {
        Self::new(Code::Internal, message)
    }
}

impl fmt::Display for Error {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        write!(f, "{}（{}）", self.message, self.code)
    }
}

impl std::error::Error for Error {}

impl From<std::io::Error> for Error {
    fn from(e: std::io::Error) -> Self {
        use std::io::ErrorKind as K;
        let code = match e.kind() {
            K::NotFound => Code::NotFound,
            K::PermissionDenied | K::ReadOnlyFilesystem => Code::Forbidden,
            K::AlreadyExists => Code::Conflict,
            K::FileTooLarge | K::StorageFull | K::QuotaExceeded => Code::TooLarge,
            K::InvalidInput | K::InvalidFilename | K::IsADirectory | K::NotADirectory => Code::Invalid,
            _ => Code::Io,
        };
        Self::new(code, e.to_string())
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn 错误码的文字和序列化一致() {
        for code in [Code::NotFound, Code::RateLimited, Code::TooLarge, Code::Offline, Code::Io] {
            assert_eq!(serde_json::to_string(&code).unwrap(), format!("\"{code}\""));
        }
    }

    #[test]
    fn 只有断网和限流值得原样重试() {
        assert!(Code::Offline.is_retryable() && Code::RateLimited.is_retryable());
        assert!(!Code::Conflict.is_retryable() && !Code::Unauthorized.is_retryable());
    }
}
