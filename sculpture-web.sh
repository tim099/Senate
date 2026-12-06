#!/usr/bin/env bash
# 啟動本機 Senate 雕刻工作室，等伺服器就緒後開啟瀏覽器。
set -euo pipefail
cd "$(dirname "$0")"

args=()
open_browser=1
while [ "$#" -gt 0 ]; do
  case "$1" in
    -h|--help)
      cat <<'HELP'
用法：./sculpture-web.sh [--persona 姓名] [--port 8796] [--read-only] [--no-open] [--cli 路徑]
預設以 Sirius 開啟，可用 SENATE_SCULPTURE_PERSONA 設定預設身份。
HELP
      exit 0
      ;;
    --no-open) open_browser=0 ;;
    --persona|--port|--cli)
      if [ "$#" -lt 2 ] || [[ "$2" == --* || -z "$2" ]]; then
        echo "✗ $1 需要一個值。請執行 ./sculpture-web.sh --help" >&2
        exit 2
      fi
      args+=("$1" "$2")
      shift
      ;;
    --read-only) args+=("$1") ;;
    *) echo "✗ 無法識別：$1。請執行 ./sculpture-web.sh --help" >&2; exit 2 ;;
  esac
  shift
done

# 直接找執行檔，避開 Git Bash 把 node 包在 winpty 的互動別名。
node_bin="$(type -P node || type -P node.exe || true)"
if [ -z "$node_bin" ] || ! "$node_bin" -e 'process.exit(Number(process.versions.node.split(".")[0]) >= 20 ? 0 : 1)'; then
  echo '✗ 找不到 Node.js 20 以上版本。' >&2
  exit 1
fi

if [ "$open_browser" -eq 1 ]; then
  args+=(--open)
fi
exec "$node_bin" tools/sculpture-web/server.mjs --persona "${SENATE_SCULPTURE_PERSONA:-Sirius}" "${args[@]}"
