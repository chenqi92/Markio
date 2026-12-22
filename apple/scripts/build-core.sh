#!/bin/bash
# 把核心编成苹果各平台能用的 XCFramework，并重新生成 Swift 绑定。在装了 Xcode 和 Rust 的
# Mac 上运行。
#
#   apple/scripts/build-core.sh                      # 真机、模拟器、macOS 都编
#   PLATFORMS="ios-sim" PROFILE=dev apple/scripts/build-core.sh   # 只编模拟器，快
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
PACKAGE="$ROOT/apple/Core"
PLATFORMS="${PLATFORMS:-ios ios-sim macos}"
PROFILE="${PROFILE:-release}"
export CARGO_TARGET_DIR="${CARGO_TARGET_DIR:-$ROOT/core/target}"
export IPHONEOS_DEPLOYMENT_TARGET=18.0 MACOSX_DEPLOYMENT_TARGET=15.0

# 项目目录里自带工具链时优先用它，不碰系统里的。
if [ -d "$ROOT/.toolchain/cargo/bin" ]; then
  export RUSTUP_HOME="$ROOT/.toolchain/rustup" CARGO_HOME="$ROOT/.toolchain/cargo"
  export PATH="$CARGO_HOME/bin:$PATH"
fi

triple() {
  case "$1" in
    ios) echo aarch64-apple-ios ;;
    ios-sim) echo aarch64-apple-ios-sim ;;
    macos) echo aarch64-apple-darwin ;;
    *) echo "不认识的平台：$1" >&2; exit 1 ;;
  esac
}
folder="$PROFILE"; [ "$PROFILE" = dev ] && folder=debug

cd "$ROOT/core"
arguments=(-create-xcframework)
work="$CARGO_TARGET_DIR/apple"
mkdir -p "$work/headers"

# 接口从本机版本的动态库里读，生成 Swift 和 C 头文件。
cargo build --locked --profile "$PROFILE" -p markio-ffi --lib
cargo run --locked --profile "$PROFILE" -p markio-ffi --features bindgen --bin uniffi-bindgen -- \
  generate --library "$CARGO_TARGET_DIR/$folder/libmarkio.dylib" --language swift --out-dir "$work/swift"
cp "$work/swift/markioFFI.h" "$work/headers/"
cp "$work/swift/markioFFI.modulemap" "$work/headers/module.modulemap"
mkdir -p "$PACKAGE/Sources/MarkioCore/Generated"
cp "$work/swift/markio.swift" "$PACKAGE/Sources/MarkioCore/Generated/markio.swift"

for platform in $PLATFORMS; do
  target="$(triple "$platform")"
  cargo build --locked --profile "$PROFILE" -p markio-ffi --lib --target "$target"
  mkdir -p "$work/$platform"
  cp "$CARGO_TARGET_DIR/$target/$folder/libmarkio.a" "$work/$platform/libmarkio.a"
  # 预编译的标准库自带调试信息，占了大半。去掉它，但留着符号名，崩溃报告还看得懂。
  [ "$PROFILE" = dev ] || xcrun strip -S "$work/$platform/libmarkio.a"
  arguments+=(-library "$work/$platform/libmarkio.a" -headers "$work/headers")
done

next="$work/MarkioFFI.xcframework"
[ -d "$next" ] && mv "$next" "$work/old-$(date +%s)"
xcodebuild "${arguments[@]}" -output "$next"
mkdir -p "$PACKAGE/MarkioFFI.xcframework"
rsync -a --delete "$next/" "$PACKAGE/MarkioFFI.xcframework/"
du -sh "$PACKAGE/MarkioFFI.xcframework"
