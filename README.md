<p align="center">
  <img src="assets/icon-512.png" alt="Driftcheck" width="112">
</p>

<h1 align="center">Driftcheck (QA &amp; Frida Edition)</h1>

<p align="center">
  <strong>Catch UI drift, regressions, and mobile QA issues before your users do.</strong><br>
  A local <a href="https://modelcontextprotocol.io">MCP</a> server that compares your mobile app 1:1 with Figma designs, inspects Android runtime View properties via Frida, and runs automated QA audits directly from your AI agent.
</p>

<p align="center">
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-blue.svg" alt="License: MIT"></a>
  <img src="https://img.shields.io/badge/.NET-10.0-512BD4.svg" alt=".NET 10">
  <img src="https://img.shields.io/badge/Android-ADB%20%2B%20Frida-3DDC84.svg" alt="Android ADB + Frida">
  <img src="https://img.shields.io/badge/iOS-Simulator-000000.svg" alt="iOS Simulator">
</p>

---

> Forked from [wilsonvargas/Driftcheck](https://github.com/wilsonvargas/Driftcheck) and extended with **Android Frida runtime inspection** (fonts, colors, corner radii, `react-native-svg` icons, non-rooted Frida Gadget patching), **full-screen scrolling**, **state &amp; device matrix testing**, **visual baselines**, and a full **Android QA audit suite** (accessibility, content, design tokens, session monitoring, resilience, performance, and security).

## Table of Contents

- [Key Features](#key-features)
- [Requirements](#requirements)
- [Installation & Setup](#installation--setup)
  - [1. Clone & Build](#1-clone--build)
  - [2. Register the MCP Server](#2-register-the-mcp-server)
  - [3. Environment Variables](#3-environment-variables)
- [Android Runtime Inspection with Frida](#android-runtime-inspection-with-frida)
  - [Option A: Rooted Device or Emulator (`frida-server`)](#option-a-rooted-device-or-emulator-frida-server)
  - [Option B: Non-Rooted Physical Device (`frida-gadget` + `patch_apk.py`)](#option-b-non-rooted-physical-device-frida-gadget--patch_apkpy)
  - [Rebuilding the Frida Agents](#rebuilding-the-frida-agents)
- [Figma Access (Token or Export Plugin)](#figma-access-token-or-export-plugin)
- [MCP Tools Reference (16 Tools)](#mcp-tools-reference-16-tools)
  - [Design & Visual Comparison](#design--visual-comparison)
  - [Multi-State, Matrix & Regression Baselines](#multi-state-matrix--regression-baselines)
  - [QA Audits & Runtime Monitoring (Android)](#qa-audits--runtime-monitoring-android)
- [Usage Examples](#usage-examples)
- [Supported Platforms & Limitations](#supported-platforms--limitations)
- [Repository Layout](#repository-layout)
- [Running Tests](#running-tests)
- [License & Credits](#license--credits)

---

## Key Features

- **1:1 Figma vs. App Comparison (`compare_screen`)**: Compares position, size, text glyphs, font family/size/weight, colors, corner radius, borders, and icons/images. Outputs a fidelity score, framework-specific fix suggestions (`.NET MAUI`, `Android XML`, `Jetpack Compose`, `UIKit`, `SwiftUI`, `Flutter`), and interactive HTML reports (`report.html`, `side_by_side.png`, `diff.png`).
- **Frida Runtime Property Reading (Android)**: Goes beyond `uiautomator dump` by reading actual runtime View properties (text size in `sp`, weight, typeface, line height, letter spacing, background/border/radius, `react-native-svg` icon fills/strokes, `ImageView` tints, elevation, alpha). Works on both rooted devices (`frida-server`) and non-rooted phones (`frida-gadget`).
- **Full-Screen Scroll Stitching**: Automatically scrolls tall Android screens (`scroll=true`) and stitches screenshots + View hierarchies to compare against full-length Figma frames.
- **Dynamic Content Masking & Localization**: Mask volatile elements like prices, dates, or avatars (`dynamicFields`) or ignore copy differences (`ignoreTextContent`) to verify layout/truncation across locales.
- **Multi-State, Matrix & Baseline Testing**: Automate multi-step flows (`compare_states`), test responsive widths, dark mode, RTL, and large fonts (`compare_matrix`), or save and diff regression baselines without Figma (`save_baseline` / `compare_baseline`).
- **Automated Android QA Suite**:
  - **Accessibility** (`audit_accessibility`): WCAG contrast, tap target sizes (`48dp` / `44pt`), missing labels, keyboard occlusion, safe areas, and `font_scale=1.3` checks.
  - **Content** (`audit_content`): Leaked placeholders, raw i18n keys, float artifacts, whitespace glitches, untranslated strings, and locale formats.
  - **Design Tokens** (`audit_design_tokens`): Audits live UI colors, typography, radii, and spacing against Figma frames or a JSON token palette.
  - **Session Monitoring** (`monitor_session`): Captures HTTP requests (OkHttp / React Native `fetch`), analytics events (PostHog, Amplitude, Segment, Mixpanel, Firebase, native SDKs), crashes/ANRs, and API-vs-UI numeric discrepancies.
  - **Resilience** (`test_resilience`): Offline launch/action/recovery, slow network, rotation, process death, permissions, back navigation, notifications, and incoming calls.
  - **Performance** (`measure_performance`): Cold/warm startup medians, scroll jank, memory usage, and GPU overdraw.
  - **Security** (`audit_security`): Logcat secret leaks, `FLAG_SECURE` on sensitive/password screens, plaintext storage, package flags (`debuggable`, `allowBackup`), WebView debugging, and cleartext HTTP traffic.

---

## Requirements

| Component | Required for | Notes |
|---|---|---|
| [.NET 10 SDK](https://dotnet.microsoft.com/download) | All features | Builds and runs `Driftcheck.Mcp` |
| Android SDK (`adb`) | Android testing | Auto-detected from `ANDROID_HOME`, `ANDROID_SDK_ROOT`, or default SDK paths |
| Xcode + iOS Simulator (macOS) | iOS design comparison | No `idb` or WebDriverAgent required |
| Python 3 + `frida` (`pip3 install frida`) | Android runtime props, `monitor_session`, cleartext check | Optional; without Frida, Driftcheck falls back to screenshot + `uiautomator` |
| `apktool` + Android `build-tools` (`zipalign`, `apksigner`) | Non-rooted APK patching (`patch_apk.py`) | Only needed when embedding `frida-gadget` into an APK |
| Node.js + npm | Modifying Frida JS agents | Only needed if you edit `tools/frida-probe/agent` or `recorder` |
| Figma Personal Access Token (`FIGMA_TOKEN`) | Fetching frames via Figma REST API | Optional; you can use the bundled [Figma Export Plugin](tools/figma-export-plugin/README.md) instead |

---

## Installation & Setup

### 1. Clone & Build

```bash
git clone https://github.com/OleksandrZubko/Figma_compare_v2.git
cd Figma_compare_v2
dotnet build src/Driftcheck.Mcp
```

This builds `src/Driftcheck.Mcp/bin/Debug/net10.0/Driftcheck.Mcp.dll` and automatically copies `frida-probe` scripts (`probe.py`, `_agent.js`, `record.py`, `_recorder.js`) and `ios-accessibility-helper` into the output directory.

### 2. Register the MCP Server

Add `driftcheck` to your MCP client configuration (Antigravity, Cursor, Claude Desktop, VS Code, etc.):

```json
{
  "mcpServers": {
    "driftcheck": {
      "command": "dotnet",
      "args": ["/absolute/path/to/Figma_compare_v2/src/Driftcheck.Mcp/bin/Debug/net10.0/Driftcheck.Mcp.dll"],
      "env": {
        "FIGMA_TOKEN": "<your-figma-token-or-leave-empty-for-plugin>"
      }
    }
  }
}
```

With **Claude Code**:

```bash
claude mcp add driftcheck \
  -e FIGMA_TOKEN=<your-figma-token> \
  -- dotnet /absolute/path/to/Figma_compare_v2/src/Driftcheck.Mcp/bin/Debug/net10.0/Driftcheck.Mcp.dll
```

> **Tip:** Replace `/absolute/path/to/Figma_compare_v2` with your local clone path. If you want to use a specific Python virtual environment with `frida` installed, add `"DRIFTCHECK_PYTHON": "/path/to/venv/bin/python3"` to `env`.

### 3. Environment Variables

| Variable | Default | Description |
|---|---|---|
| `FIGMA_TOKEN` | *(none)* | Figma Personal Access Token (`File content: Read-only`). Optional if using the Figma Export Plugin. |
| `DRIFTCHECK_OUTPUT` | `<temp>/driftcheck` | Directory where HTML reports, screenshots, baselines, and cached Figma frames are saved. |
| `DRIFTCHECK_EXPORTS` | `~/Downloads` + `<output>/exports` | Directories scanned for `.driftcheck.json` files exported by the Figma plugin (separated by `:` on macOS/Linux or `;` on Windows). |
| `DRIFTCHECK_FRIDA` | enabled | Set to `off` to disable Frida runtime probing completely. |
| `DRIFTCHECK_PYTHON` | `python3` | Path to the Python interpreter that has the `frida` module installed. |
| `ANDROID_HOME` / `ANDROID_SDK_ROOT` | OS default paths | Used to locate `adb` and Android `build-tools`. |

---

## Android Runtime Inspection with Frida

By default, `capture_screen`, `compare_screen`, and `audit_design_tokens` attempt to attach Frida on Android to read exact runtime font sizes, font weights, families, colors, corner radii, and SVG icon properties. If Frida is unavailable, Driftcheck gracefully falls back to `uiautomator` + screenshot analysis.

First, install the Python `frida` package on your host machine:

```bash
pip3 install frida
```

Then choose one of the two device setups below:

### Option A: Rooted Device or Emulator (`frida-server`)

Best for Android emulators (`userdebug` Google APIs images) or rooted physical devices.

1. Check your Python Frida version and device ABI:
   ```bash
   python3 -c "import frida; print(frida.__version__)"
   adb shell getprop ro.product.cpu.abi
   ```
2. Download the matching `frida-server-<version>-android-<abi>.xz` from [Frida Releases](https://github.com/frida/frida/releases), decompress it, and push it to the device:
   ```bash
   adb root
   adb push frida-server /data/local/tmp/frida-server
   adb shell "chmod 755 /data/local/tmp/frida-server && /data/local/tmp/frida-server -D &"
   ```

### Option B: Non-Rooted Physical Device (`frida-gadget` + `patch_apk.py`)

For non-rooted Android phones, use the bundled `patch_apk.py` helper to prepare a QA build of your APK:

```bash
python3 tools/frida-probe/patch_apk.py /path/to/app.apk -o /path/to/app-qa.apk --abis arm64-v8a
adb install -r /path/to/app-qa.apk
```

What `patch_apk.py` does automatically:
1. Decompiles the APK using `apktool`.
2. Sets `android:debuggable="true"` and `android:extractNativeLibs="true"`, and adds `res/xml/network_security_config.xml` trusting both system and user CAs (ready for HTTP Toolkit / Proxyman / Charles).
3. Downloads and caches `libfrida-gadget.so` matching your installed Python `frida` version, adds `libfrida-gadget.config.so` (`listen` on `127.0.0.1:27042` with `on_load: "resume"` so the app never freezes on startup), and injects `System.loadLibrary("frida-gadget")` into the app's entry `Application`/`Activity`.
4. Rebuilds with `apktool`, aligns with `zipalign`, and signs with `apksigner` (`~/.android/debug.keystore`).

When `frida-server` is not running on the device, `tools/frida-probe/probe.py` **automatically** forwards port `27042` over ADB and attaches to the embedded Frida Gadget.

> Use `--no-frida` with `patch_apk.py` if you only want `debuggable="true"` and user CA trust without embedding `frida-gadget`.

### Rebuilding the Frida Agents

The compiled agents (`_agent.js` and `_recorder.js`, bundled with `frida-java-bridge`) are committed to the repo. Only rebuild them if you modify the JS sources under `tools/frida-probe/agent/` or `tools/frida-probe/recorder/`:

```bash
cd tools/frida-probe
npm install
npm run build
```

Then rebuild `dotnet build src/Driftcheck.Mcp` so the updated bundles are copied to the MCP server output directory.

---

## Figma Access (Token or Export Plugin)

Figma enforces strict REST API rate limits (`429`) on some plan/seat types. Driftcheck mitigates this in two ways:

1. **Local Cache**: Every downloaded Figma frame (JSON + render PNG) is cached locally and reused across comparisons. Pass `refresh=true` only when the design changes in Figma.
2. **Figma Export Plugin (No Token Needed)**: Use the plugin in [`tools/figma-export-plugin`](tools/figma-export-plugin/README.md) to export a frame directly to a `.driftcheck.json` file without touching the Figma REST API.
   - If saved to `~/Downloads`, Driftcheck automatically matches it from the Figma URL.
   - If saved elsewhere, call `import_design` with the file path (or set `DRIFTCHECK_EXPORTS`).

---

## MCP Tools Reference (16 Tools)

### Design & Visual Comparison

| Tool | Purpose | Key Parameters |
|---|---|---|
| `list_devices` | Lists connected Android devices (USB & Wi-Fi ADB) and booted iOS simulators. | *(none)* |
| `get_design_specs` | Returns sizes, colors, typography, and layout specs for a Figma frame before coding. | `figmaUrl`, `deviceWidth`, `refresh` |
| `import_design` | Imports a `.driftcheck.json` exported from the Figma plugin. | `path` |
| `capture_screen` | Captures screenshot, UI hierarchy (`AutomationId`/`resource-id`), and Frida runtime View props. | `deviceSerial`, `scroll`, `maxScrolls` |
| `compare_screen` | Full Figma vs. app comparison with fidelity score, fix suggestions, a11y checks, and `report.html`. | `figmaUrl`, `deviceSerial`, `tolerance`, `colorTolerance`, `framework`, `scroll`, `maxScrolls`, `ignoreTextContent`, `dynamicFields`, `checkA11y`, `stabilize`, `projectPath`, `refresh` |

### Multi-State, Matrix & Regression Baselines

| Tool | Purpose | Key Parameters |
|---|---|---|
| `compare_states` | Executes ADB actions (`tap`, `tap_text`, `tap_id`, `input_text`, `keyevent`, `swipe`, `deeplink`, `wait`, `shell`) and compares each state against its Figma frame. | `statesJson`, `deviceSerial`, `tolerance`, `colorTolerance`, `framework`, `dynamicFields`, `checkA11y`, `stabilize` |
| `compare_matrix` | Runs `compare_screen` across presets/variants (`default`, `narrow`, `phone`, `wide`, `tablet`, `large-font`, `dark`, `light`, `rtl`, custom width/height/fontScale/locale) and/or multiple devices. | `figmaUrl`, `variantsJson`, `deviceSerials` (or `"all"`), `tolerance`, `colorTolerance`, `framework`, `dynamicFields`, `checkA11y`, `stabilize` |
| `save_baseline` | Saves a named visual & structural snapshot of the current screen for regression testing. | `name`, `deviceSerial`, `scroll`, `maxScrolls`, `stabilize` |
| `compare_baseline` | Compares the current screen against a saved baseline (no Figma required). | `name`, `deviceSerial`, `tolerance`, `colorTolerance`, `framework`, `scroll`, `dynamicFields`, `checkA11y`, `stabilize` |

### QA Audits & Runtime Monitoring (Android)

| Tool | Purpose | Key Parameters |
|---|---|---|
| `audit_accessibility` | Checks WCAG contrast, minimum tap targets (`48dp`/`44pt`), missing labels, keyboard occlusion, safe areas, and optional large-font (`1.3x`) truncation. | `deviceSerial`, `scroll`, `maxScrolls`, `stabilize`, `testLargeFont` |
| `audit_content` | Detects placeholders, raw i18n keys, float artifacts, whitespace issues, untranslated text, and locale format mismatches. | `locale`, `allowlist`, `deviceSerial`, `scroll` |
| `audit_design_tokens` | Validates live UI colors, fonts, corner radii, and spacing against Figma frames or custom token JSON. | `figmaUrls`, `tokensJson`, `deviceSerial`, `colorTolerance`, `spacingGrid`, `scroll`, `refresh` |
| `monitor_session` | Records HTTP calls (OkHttp / RN `fetch`), analytics events, crashes/ANRs, and API-vs-UI numeric consistency via Frida + logcat. | `package`, `deviceSerial`, `durationSec`, `actionsJson`, `restartApp`, `trackingPlanJson`, `checkDataVsUi` |
| `test_resilience` | Runs fault-injection scenarios: `offline-launch`, `offline-action`, `network-recovery`, `slow-network`, `rotation`, `process-death`, `permissions`, `back`, `notification`, `incoming-call`. | `scenarios`, `package`, `deviceSerial`, `offlineActionsJson` |
| `measure_performance` | Measures cold/warm startup times (median of N runs), scroll jank, memory usage, and GPU overdraw. | `package`, `deviceSerial`, `startRuns`, `measureStartup`, `measureJank`, `measureOverdraw` |
| `audit_security` | Audits logcat secret leaks, `FLAG_SECURE`, plaintext storage, dangerous package flags, WebView debugging, and cleartext HTTP traffic. | `package`, `deviceSerial`, `screenIsSensitive`, `recordNetworkSec` |

---

## Usage Examples

Once the MCP server is connected, talk to your AI agent naturally:

- **Compare a screen with Figma (full scroll + React Native / Android):**
  > Compare the current Android screen with `https://www.figma.com/design/.../?node-id=123-456` using `scroll=true` and `checkA11y=true`.
- **Mask dynamic prices/dates during comparison:**
  > Compare with `https://www.figma.com/design/.../?node-id=123-456` and mask dynamic fields matching `/\$\d+/`, `order_date`.
- **Test responsive, dark mode & large-font variants:**
  > Run `compare_matrix` on `https://www.figma.com/design/.../?node-id=123-456` for `narrow`, `large-font`, and `dark`.
- **Record a live QA session (HTTP + analytics + crashes):**
  > Run `monitor_session` for 20 seconds while I complete checkout, and verify that `purchase` analytics fires once with `value` and `currency`.
- **Run resilience & security checks:**
  > Run `test_resilience` for `offline-launch,offline-action,network-recovery,rotation` and then `audit_security` with `screenIsSensitive=true`.

---

## Supported Platforms & Limitations

| Platform | Design Comparison | Frida Runtime Props | QA Audit Tools (`QaTools`) |
|---|---|---|---|
| **Android** (Emulator & physical device, USB or Wi-Fi ADB) | Full (incl. `scroll=true`) | Views & React Native (`react-native-svg`, `TextView`, `MaterialShapeDrawable`, etc.) | Full (`monitor_session`, `audit_content`, `audit_design_tokens`, `test_resilience`, `measure_performance`, `audit_security`) |
| **iOS Simulator** (macOS + Xcode) | Full (`simctl` + XCUITest helper) | Not supported | `audit_accessibility` only |

**Known limitations:**
- Physical iOS devices are not supported (iOS Simulator only).
- Frida runtime View inspection supports Android Views and React Native; Jetpack Compose runtime properties are not yet inspected by the Frida agent (screenshot + `uiautomator` still work).
- `monitor_session` (HTTP/analytics hooks) currently connects via `frida-server` (rooted/userdebug device); without it, `monitor_session` still monitors `logcat` for crashes, ANRs, and Firebase events.

---

## Repository Layout

- [`src/Driftcheck.Mcp`](src/Driftcheck.Mcp) — .NET 10 MCP server (`Tools/DriftcheckTools.cs`, `Tools/QaTools.cs`, `Comparison/`, `Android/`, `Ios/`, `Figma/`, `Qa/`)
- [`tools/frida-probe`](tools/frida-probe) — Android Frida View-tree probe (`probe.py`, `agent/`), HTTP/analytics recorder (`record.py`, `recorder/`), and non-rooted APK patcher (`patch_apk.py`)
- [`tools/figma-export-plugin`](tools/figma-export-plugin) — Figma plugin to export frames without the REST API
- [`tools/ios-accessibility-helper`](tools/ios-accessibility-helper) — XCUITest helper for dumping the iOS Simulator accessibility tree
- [`samples/`](samples) — Sample apps (`PayloMaui`, `PayloNative`, `PayloIos`) built from the Paylo UI kit
- [`tests/Driftcheck.Tests`](tests/Driftcheck.Tests) — Automated unit & synthetic screen comparison tests
- [`docs/`](docs) — Detailed comparison walkthrough (`docs/how-it-compares.md`) and demo report

---

## Running Tests

```bash
dotnet test
```

---

## License & Credits

Released under the [MIT License](LICENSE). Based on [Driftcheck](https://github.com/wilsonvargas/Driftcheck) by Wilson Vargas Marín. Third-party notices are listed in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
