#!/bin/bash
# 构建机上跑：编译、测试，再到最老的和较新的系统上各走一遍。结果放在 out/，要留给人下载的放在 out/keep/。
set -uo pipefail
cd "$(dirname "$0")/.." && export OUT="$PWD/out" && mkdir -p "$OUT/keep"
bad=0
(cd android && ./gradlew --no-daemon :app:assembleDebug :app:assembleRelease) 2>&1 | tee "$OUT/编译.txt" || exit 1
cp android/app/build/outputs/apk/debug/*.apk "$OUT/keep/"
(cd android && ./gradlew --no-daemon --continue :core:test :app:testDebugUnitTest) 2>&1 | tee "$OUT/测试.txt" || bad=1
cp -r android/core/build/test-results "$OUT/core-results"; cp -r android/app/build/test-results "$OUT/app-results"
for phone in 26:default 35:google_apis; do bash ci/android-smoke.sh "${phone%:*}" "${phone#*:}" || bad=1; done
exit $bad
