#!/bin/bash
# 截图和日志放在一个不算分支的地方，用 git 就能取：git fetch origin refs/ci/android
set -eu
cd "$(dirname "$0")/../out"
git init -q && git add -A -- . ':!keep'
git -c user.name=ci -c user.email=ci@localhost commit -qm "$GITHUB_SHA"
git push -qf "https://x-access-token:$TOKEN@github.com/$GITHUB_REPOSITORY" "HEAD:refs/ci/$1"
