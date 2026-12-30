#!/bin/bash
# アプリを実際に動かして確かめる（お試し・コピー・元に戻す・サムネイル）。まれに止まる不具合も見つけられるように繰り返す
# 使い方: PhotoExplorer.Mac/check-app.sh <実行ファイル> [回数] [画像の保存先]
set -euo pipefail
exe="$1"
count="${2:-10}"
shots="${3:-screenshots}"
mkdir -p "$shots"
shots="$(cd "$shots" && pwd)"

for i in $(seq "$count"); do
    echo "== $i 回目"
    "$exe" --screenshots "$shots" & pid=$!
    for _ in $(seq 120); do kill -0 $pid 2> /dev/null || break; sleep 1; done
    if kill -0 $pid 2> /dev/null; then
        echo "::error::アプリが 2 分たっても終わりません。スレッドの状態を記録します"
        if command -v sample > /dev/null; then
            sample $pid 3 -file "$shots/hang.txt" > /dev/null || true
            head -n 400 "$shots/hang.txt" || true
        fi
        kill -9 $pid
        exit 1
    fi
    wait $pid
done
