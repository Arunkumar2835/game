# Social Rummy – Android APK (Capacitor)

Wraps the browser client in `../src/main/resources/static` (copied at build time, never edited).

## Build
    cd mobile && npm run build:apk
Output: `mobile/dist/social-rummy-debug.apk`. The default server is this laptop's LAN IP on port 8080.
Another server: `RUMMY_SERVER=http://192.168.1.50:8080 npm run build:apk`. Change it later in the app under "+ Coins > Server".

Needs: Node, JDK 21 (`/usr/lib/jvm/temurin-21-jdk-amd64`), Android SDK in `~/Android/Sdk`.
Plain http/ws is allowed (`android/app/src/main/res/xml/network_security_config.xml`) for LAN testing only.

## Install on the phone
1. Copy the APK to the phone (USB cable, Google Drive, or any chat app), tap it, allow "Install unknown apps" when asked.
2. Or with USB debugging on: `~/Android/Sdk/platform-tools/adb install -r dist/social-rummy-debug.apk`
3. Phone and laptop must be on the same Wi-Fi, and the Spring Boot server must be running on port 8080.

# iOS (needs a Mac)
The Xcode project is in `mobile/ios`. Plain http/ws is allowed in `ios/App/App/Info.plist` (App Transport Security) for LAN testing.

1. On the Mac install Xcode (App Store) and Node (https://nodejs.org), then copy the whole `game` folder over (without `mobile/node_modules`).
2. `cd game/mobile && RUMMY_SERVER=http://<laptop-ip>:8080 npm run ios` (Xcode opens).
3. In Xcode: Settings > Accounts > add your Apple ID. Click "App" in the left list > Signing & Capabilities > Team = your name (Personal Team). If Xcode says the bundle ID is taken, change `com.rummy.social` to something unique like `com.yourname.rummy`.
4. Plug in the iPhone, pick it at the top of Xcode, press Run (▶).
5. On the iPhone: Settings > Privacy & Security > Developer Mode = on (restart), then Settings > General > VPN & Device Management > trust your Apple ID. Allow "Local Network" when the app asks.

A free Apple ID build stops opening after 7 days (just press Run again). A paid Apple Developer account ($99/year) lasts a year and allows TestFlight.
