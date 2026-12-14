#!/usr/bin/env bash
# Run on a Mac: copies the web client into the iOS project and opens Xcode.
# Usage: npm run ios                       (set RUMMY_SERVER to the machine running Spring Boot; defaults to this Mac IP:8080)
#        RUMMY_SERVER=http://192.168.31.239:8080 npm run ios
set -euo pipefail
cd "$(dirname "$0")/.."
if [ -z "${RUMMY_SERVER:-}" ]; then
  ip=$(ipconfig getifaddr en0 2>/dev/null || hostname -I 2>/dev/null | awk '{print $1}' || true)
  [ -n "$ip" ] && export RUMMY_SERVER="http://$ip:8080"
fi
[ -d node_modules ] || npm install --no-audit --no-fund
node scripts/copy-web.mjs
npx cap sync ios
npx cap open ios
