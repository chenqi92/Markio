//! 给各端用的绑定。
//!
//! 只把核心翻译成各语言能用的样子，不放任何规矩：规矩写在这里，就会有一端绕过去。

mod app;
mod ink;
mod look;

uniffi::setup_scaffolding!("markio");

/// 核心里出的错。界面按 `code` 决定怎么办，`message` 可以直接给人看。
#[derive(Debug, Clone, thiserror::Error, uniffi::Error)]
pub enum Trouble {
    #[error("{message}")]
    Failed { code: String, message: String },
}

impl From<markio_base::Error> for Trouble {
    fn from(e: markio_base::Error) -> Self {
        Self::Failed { code: e.code().as_str().to_owned(), message: e.message().to_owned() }
    }
}

/// 从界面那一侧回来的，例如钥匙串打不开。
impl From<Trouble> for markio_base::Error {
    fn from(Trouble::Failed { message, .. }: Trouble) -> Self {
        Self::internal(message)
    }
}

impl From<uniffi::UnexpectedUniFFICallbackError> for Trouble {
    fn from(e: uniffi::UnexpectedUniFFICallbackError) -> Self {
        markio_base::Error::internal(e.reason).into()
    }
}
