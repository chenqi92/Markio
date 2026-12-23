#!/bin/bash
# 开一个模拟器，装上应用，走一遍最常用的几步，每步留一张图。用法：smoke.sh 系统版本 镜像 ；结果放在 $OUT/系统版本/。
set -euo pipefail
api=$1 image="system-images;android-$1;$2;x86_64" app=com.welape.markio
sdk=${ANDROID_HOME:?} && export PATH="$sdk/cmdline-tools/latest/bin:$sdk/emulator:$sdk/platform-tools:$PATH"
cd "$(dirname "$0")/../android"
OUT="$OUT/$1" && mkdir -p "$OUT"

echo 'KERNEL=="kvm", GROUP="kvm", MODE="0666", OPTIONS+="static_node=kvm"' | sudo tee /etc/udev/rules.d/99-kvm.rules >/dev/null
sudo udevadm control --reload-rules && sudo udevadm trigger --name-match=kvm
(yes || true) | sdkmanager --install emulator platform-tools "$image" >/dev/null
echo no | avdmanager create avd -f -n "phone$api" -k "$image" -d pixel_5 >/dev/null
emulator -avd "phone$api" -no-window -no-audio -no-boot-anim -gpu swiftshader_indirect -no-snapshot -memory 3072 >"$OUT/模拟器.txt" 2>&1 &
timeout 420 adb wait-for-device shell 'while [ "$(getprop sys.boot_completed)" != 1 ]; do sleep 2; done'
adb shell settings put global window_animation_scale 0

shot() { sleep "${2:-2}"; adb exec-out screencap -p >"$OUT/$1.png"; }
# 点屏幕上写着、或者念出来是这几个字的地方。
tap() {
  adb shell uiautomator dump /sdcard/ui.xml >/dev/null 2>&1; adb pull -q /sdcard/ui.xml "$OUT/ui.xml" >/dev/null
  read -r x y < <(python3 - "$1" "$OUT/ui.xml" <<'PY'
import re, sys, xml.etree.ElementTree as E
for node in E.parse(sys.argv[2]).iter('node'):
    if sys.argv[1] in (node.get('text'), node.get('content-desc')):
        a, b, c, d = map(int, re.findall(r'\d+', node.get('bounds')))
        print((a + c) // 2, (b + d) // 2); break
else: sys.exit('屏幕上没有“' + sys.argv[1] + '”')
PY
  )
  adb shell input tap "$x" "$y"
}
alive() { adb shell pidof $app >/dev/null || { echo "::error::应用在“$1”之后没了"; exit 1; }; }
trap 'adb logcat -d -b main,crash >"$OUT/日志.txt" || true; adb emu kill || true' EXIT

adb install -r app/build/outputs/apk/debug/app-debug.apk
adb shell am start -W -n $app/.MainActivity | tee "$OUT/启动.txt"
shot 01-打开 6; alive 打开
tap 从这里开始; shot 02-欢迎 3; alive 翻开一篇
adb shell input keyevent BACK; sleep 1
tap 新建; shot 03-新的一篇 3
adb shell input tap 540 700; sleep 1
adb shell input text '#%sTea'; adb shell input keyevent ENTER
adb shell input text 'Warm%sthe%s**pot**%sfirst.'; adb shell input keyevent ENTER
adb shell input text '-%sleaves'; adb shell input keyevent ENTER; adb shell input text 'water'
shot 04-写了几行 2; alive 写字
adb shell input keyevent BACK; sleep 1; adb shell input keyevent BACK; shot 05-回到书架 2
adb shell am force-stop $app; adb shell am start -W -n $app/.MainActivity >>"$OUT/启动.txt"; shot 06-再打开 5
tap Tea; shot 07-写的还在 3; alive 再打开
adb shell input keyevent BACK; sleep 1; tap 更多; shot 08-菜单 1
tap 设置; shot 09-设置 2; alive 设置
adb logcat -d -b crash | grep -q "$app" && { echo "::error::有崩溃，见日志"; exit 1; }
echo 都走完了
