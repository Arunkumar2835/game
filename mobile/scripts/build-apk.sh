#!/usr/bin/env bash
# Builds a debug APK of the browser client.
# Usage: npm run build:apk            (default server = this laptop's LAN IP:8080)
#        RUMMY_SERVER=http://192.168.1.50:8080 npm run build:apk
set -euo pipefail
cd "$(dirname "$0")/.."

export ANDROID_HOME="${ANDROID_HOME:-$HOME/Android/Sdk}"
export ANDROID_SDK_ROOT="$ANDROID_HOME"
if [ -z "${JAVA_HOME:-}" ] || ! "$JAVA_HOME/bin/java" -version 2>&1 | grep -q '"2[1-9]'; then
  export JAVA_HOME=/usr/lib/jvm/temurin-21-jdk-amd64
fi
export PATH="$JAVA_HOME/bin:$PATH"

if [ -z "${RUMMY_SERVER:-}" ]; then
  ip=$(hostname -I | tr ' ' '\n' | grep -E '^[0-9]+\.[0-9]+\.[0-9]+\.[0-9]+$' | head -1 || true)
  [ -n "$ip" ] && export RUMMY_SERVER="http://$ip:8080"
fi

[ -d node_modules ] || npm install --no-audit --no-fund
node scripts/copy-web.mjs
npx cap sync android
echo "sdk.dir=$ANDROID_HOME" > android/local.properties
export GRADLE_OPTS="${GRADLE_OPTS:-} -Djava.net.preferIPv4Stack=true"
(cd android && ./gradlew --no-daemon assembleDebug)

apk=android/app/build/outputs/apk/debug/app-debug.apk
mkdir -p dist && cp "$apk" dist/social-rummy-debug.apk
echo "APK: $(pwd)/dist/social-rummy-debug.apk"
