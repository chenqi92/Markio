//! 测试工具：内存里的来源，以及每个来源都要过的契约测试。

pub mod contract;
mod memory;

pub use memory::{Fault, MemorySource, WriteMode};
