#!/bin/bash
# 配布用の PhotoExplorer.app と zip を dist/ に作る。Mac でも Linux（CI）でも動く（.NET 10 SDK が必要）
# 使い方: PhotoExplorer.Mac/build-app.sh [arm64|x64]   … 省略時は今のパソコンの CPU に合わせる
set -euo pipefail
cd "$(dirname "$0")/.."

arch=${1:-$([ "$(uname -m)" = arm64 ] && echo arm64 || echo x64)}
project=PhotoExplorer.Mac
work=dist/$arch
app=$work/PhotoExplorer.app
version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' PhotoExplorer/PhotoExplorer.csproj)

rm -rf "$work"
mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources"
dotnet publish "$project" -c Release -r "osx-$arch" -o "$app/Contents/MacOS"
rm -f "$app/Contents/MacOS/"*.pdb
sed "s/@VERSION@/$version/" "$project/Info.plist" > "$app/Contents/Info.plist"
cp "$project/Assets/AppIcon.icns" LICENSE THIRD_PARTY_NOTICES.md "$app/Contents/Resources/"

# Apple シリコンでは署名のないアプリは動かないので、証明書のいらない署名（ad-hoc）を付ける
zip=$PWD/dist/PhotoExplorer-macos-$arch.zip
rm -f "$zip"
if [ -z "${RCODESIGN:-}" ] && command -v codesign > /dev/null; then
    codesign --force --deep --sign - "$app"
    codesign --verify --deep --strict "$app"
    ditto -c -k --keepParent "$app" "$zip"
else
    # Linux では https://github.com/indygreg/apple-platform-rs の rcodesign を使う（場所は環境変数 RCODESIGN で指定できる）
    "${RCODESIGN:-rcodesign}" sign "$app"
    (cd "$work" && zip -qry "$zip" PhotoExplorer.app)
fi
echo "作成しました: $app"
