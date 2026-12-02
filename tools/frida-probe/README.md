# Frida Probe & Recorder (Android)

`uiautomator dump` only gives Driftcheck the bounds, text, and `resource-id` of each element. These scripts attach [Frida](https://frida.re) to the running Android app to read runtime View properties and record live HTTP/analytics traffic.

## What the View Probe Reads (`probe.py` + `_agent.js`)

- **Text**: size (`sp`), weight, font family, color, line height, letter spacing
- **Background & Borders**: color, corner radius, stroke width and color (`ColorDrawable`, `GradientDrawable`, `MaterialShapeDrawable`, `CardView`, `MaterialButton`, React Native backgrounds and borders)
- **Icons**: every fill and stroke color of a `react-native-svg` `<Svg>` (with group inheritance and opacity, skipping `<Defs>`, clip paths, and masks) plus drawn bounds; `ImageView` tint
- **Layout & Visuals**: effective alpha, elevation, padding

Android Views and React Native are supported (Jetpack Compose is not yet supported by the agent).

## Setup

Install the Python `frida` module on your host machine:

```bash
pip3 install frida
```

(`Driftcheck.Mcp` invokes `python3`; set `DRIFTCHECK_PYTHON` to use a different interpreter/venv.)

### Option 1: Rooted Device / Emulator (`frida-server`)

Run a `frida-server` of the **exact same version** as your Python `frida` module as root:

```bash
adb root
adb push frida-server /data/local/tmp/frida-server
adb shell "chmod 755 /data/local/tmp/frida-server && /data/local/tmp/frida-server -D &"
```

Download `frida-server-<version>-android-<abi>.xz` from [Frida Releases](https://github.com/frida/frida/releases) (check ABI with `adb shell getprop ro.product.cpu.abi`).

### Option 2: Non-Rooted Physical Device (`frida-gadget` + `patch_apk.py`)

Patch your APK to embed `libfrida-gadget.so` (listening on `127.0.0.1:27042` with `on_load: "resume"`), `android:debuggable="true"`, and a `network_security_config.xml` trusting user CAs:

```bash
python3 tools/frida-probe/patch_apk.py /path/to/app.apk -o /path/to/app-qa.apk --abis arm64-v8a
adb install -r /path/to/app-qa.apk
```

Requirements for `patch_apk.py`: `apktool`, Android `build-tools` (`zipalign`, `apksigner`), and `keytool` (creates `~/.android/debug.keystore` if missing). Use `--no-frida` to only patch `debuggable` and `network_security_config.xml`.

When `frida-server` is not running on the device, `probe.py` automatically runs `adb forward` to `tcp:27042` and attaches to `Gadget`.

Without Frida, Driftcheck falls back to screenshot + `uiautomator` comparison. Set `DRIFTCHECK_FRIDA=off` to disable probing.

## Files

- `agent/index.js` — View tree inspection agent source.
- `_agent.js` — Compiled View probe agent (bundled with `frida-java-bridge` for Frida 17+).
- `recorder/index.js` — HTTP (OkHttp / React Native `fetch`) and analytics hooks source.
- `_recorder.js` — Compiled session recorder agent.
- `probe.py` — Attaches to `frida-server` (or falls back to `frida-gadget`) and outputs JSON parsed by `FridaProbe.cs`.
- `record.py` — Streams HTTP and analytics events as JSON lines for `monitor_session`.
- `patch_apk.py` — Patches an Android APK with `frida-gadget`, `debuggable="true"`, and user CA trust for non-rooted QA devices.

## Rebuilding the Compiled Agents

Only needed after editing `agent/index.js` or `recorder/index.js`:

```bash
npm install
npm run build
```
