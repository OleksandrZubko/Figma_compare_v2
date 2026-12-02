#!/usr/bin/env python3
"""Patch an Android APK for non-rooted QA testing (HTTP Toolkit HTTPS trust + Frida Gadget).

Usage:
  python3 patch_apk.py /path/to/app.apk [-o /path/to/app-qa.apk] [--abis arm64-v8a]

What it does:
  1. Decompiles the APK with apktool.
  2. Sets android:debuggable="true", android:extractNativeLibs="true", and adds
     res/xml/network_security_config.xml trusting user + system CAs (for HTTP Toolkit / Proxyman / Charles).
  3. Downloads & caches libfrida-gadget.so matching the installed Python `frida` version, adds
     libfrida-gadget.config.so (listen on 127.0.0.1:27042, on_load="resume" so the app never freezes),
     and injects System.loadLibrary("frida-gadget") into the app's Application/MainActivity class.
  4. Rebuilds with apktool, aligns with zipalign, and signs with apksigner (~/.android/debug.keystore).
"""

import argparse
import glob
import json
import lzma
import os
import re
import shutil
import subprocess
import sys
import tempfile
import urllib.request
import xml.etree.ElementTree as ET

ANDROID_NS = "http://schemas.android.com/apk/res/android"
ET.register_namespace("android", ANDROID_NS)

ABI_TO_FRIDA = {
    "arm64-v8a": "android-arm64",
    "armeabi-v7a": "android-arm",
    "x86_64": "android-x86_64",
    "x86": "android-x86",
}

NETWORK_SECURITY_CONFIG = """<?xml version="1.0" encoding="utf-8"?>
<network-security-config>
    <base-config cleartextTrafficPermitted="true">
        <trust-anchors>
            <certificates src="system" />
            <certificates src="user" />
        </trust-anchors>
    </base-config>
    <debug-overrides>
        <trust-anchors>
            <certificates src="user" />
            <certificates src="system" />
        </trust-anchors>
    </debug-overrides>
</network-security-config>
"""

GADGET_CONFIG = {
    "interaction": {
        "type": "listen",
        "address": "127.0.0.1",
        "port": 27042,
        "on_port_conflict": "fail",
        "on_load": "resume",
    }
}


def find_build_tool(name):
    found = shutil.which(name)
    if found:
        return found
    for sdk in (
        os.environ.get("ANDROID_HOME"),
        os.environ.get("ANDROID_SDK_ROOT"),
        os.path.expanduser("~/Library/Android/sdk"),
    ):
        if not sdk:
            continue
        matches = sorted(glob.glob(os.path.join(sdk, "build-tools", "*", name)))
        if matches:
            return matches[-1]
    raise RuntimeError(f"Could not find Android build-tool '{name}'.")


def get_frida_version():
    import frida
    return frida.__version__


def ensure_gadget(version, abi):
    frida_arch = ABI_TO_FRIDA[abi]
    cache_dir = os.path.expanduser(f"~/.cache/driftcheck/frida-gadget/{version}")
    os.makedirs(cache_dir, exist_ok=True)
    so_path = os.path.join(cache_dir, f"libfrida-gadget-{abi}.so")
    if os.path.exists(so_path):
        return so_path

    url = f"https://github.com/frida/frida/releases/download/{version}/frida-gadget-{version}-{frida_arch}.so.xz"
    print(f"Downloading {url} ...")
    xz_path = so_path + ".xz"
    urllib.request.urlretrieve(url, xz_path)
    with lzma.open(xz_path, "rb") as src, open(so_path, "wb") as dst:
        shutil.copyfileobj(src, dst)
    os.remove(xz_path)
    return so_path


def ensure_debug_keystore():
    ks = os.path.expanduser("~/.android/debug.keystore")
    if os.path.exists(ks):
        return ks
    os.makedirs(os.path.dirname(ks), exist_ok=True)
    subprocess.check_call([
        "keytool", "-genkey", "-v",
        "-keystore", ks,
        "-storepass", "android",
        "-alias", "androiddebugkey",
        "-keypass", "android",
        "-keyalg", "RSA", "-keysize", "2048", "-validity", "10000",
        "-dname", "CN=Android Debug,O=Android,C=US",
    ])
    return ks


def patch_manifest(manifest_path):
    tree = ET.parse(manifest_path)
    root = tree.getroot()
    package = root.attrib.get("package", "")
    app = root.find("application")
    if app is None:
        raise RuntimeError("No <application> tag in AndroidManifest.xml")

    app.attrib[f"{{{ANDROID_NS}}}debuggable"] = "true"
    app.attrib[f"{{{ANDROID_NS}}}networkSecurityConfig"] = "@xml/network_security_config"
    app.attrib[f"{{{ANDROID_NS}}}extractNativeLibs"] = "true"

    # Find entry class (Application or launcher Activity) to inject loadLibrary("frida-gadget").
    entry_class = app.attrib.get(f"{{{ANDROID_NS}}}name")
    if not entry_class:
        for act in app.findall("activity") + app.findall("activity-alias"):
            for flt in act.findall("intent-filter"):
                actions = [a.attrib.get(f"{{{ANDROID_NS}}}name") for a in flt.findall("action")]
                if "android.intent.action.MAIN" in actions:
                    entry_class = act.attrib.get(f"{{{ANDROID_NS}}}targetActivity") or act.attrib.get(f"{{{ANDROID_NS}}}name")
                    break
            if entry_class:
                break

    if entry_class and entry_class.startswith("."):
        entry_class = package + entry_class

    tree.write(manifest_path, encoding="utf-8", xml_declaration=True)
    return package, entry_class


def inject_smali(decoded_dir, class_name):
    rel_path = class_name.replace(".", "/") + ".smali"
    candidates = glob.glob(os.path.join(decoded_dir, "smali*", rel_path))
    if not candidates:
        raise RuntimeError(f"Could not find smali file for entry class '{class_name}' ({rel_path}).")

    smali_path = candidates[0]
    with open(smali_path, encoding="utf-8") as f:
        text = f.read()

    if "frida-gadget" in text:
        print(f"frida-gadget already injected in {smali_path}")
        return

    snippet = (
        '    const-string v0, "frida-gadget"\n'
        '    invoke-static {v0}, Ljava/lang/System;->loadLibrary(Ljava/lang/String;)V\n'
    )

    clinit_match = re.search(r"(\.method[^\n]*constructor <clinit>\(\)V\n\s*\.locals\s+(\d+)\n)", text)
    if clinit_match:
        header = clinit_match.group(1)
        locals_count = int(clinit_match.group(2))
        if locals_count < 1:
            header = re.sub(r"\.locals\s+0", ".locals 1", header)
        text = text[:clinit_match.start()] + header + snippet + text[clinit_match.end():]
    else:
        clinit_method = (
            "\n.method static constructor <clinit>()V\n"
            "    .locals 1\n"
            + snippet +
            "    return-void\n"
            ".end method\n"
        )
        text = text + clinit_method

    with open(smali_path, "w", encoding="utf-8") as f:
        f.write(text)
    print(f"Injected System.loadLibrary(\"frida-gadget\") into {os.path.relpath(smali_path, decoded_dir)}")


def main():
    parser = argparse.ArgumentParser(description="Patch APK with network_security_config + frida-gadget for non-rooted QA.")
    parser.add_argument("apk", help="Path to input .apk")
    parser.add_argument("-o", "--output", help="Path to output patched .apk (default: <input>-qa-patched.apk)")
    parser.add_argument("--abis", default="arm64-v8a", help="Comma-separated ABIs to embed frida-gadget into (default: arm64-v8a)")
    parser.add_argument("--no-frida", action="store_true", help="Only patch network_security_config + debuggable (skip frida-gadget)")
    args = parser.parse_args()

    apk_path = os.path.abspath(args.apk)
    if not os.path.exists(apk_path):
        sys.exit(f"APK not found: {apk_path}")

    out_path = os.path.abspath(args.output or re.sub(r"\.apk$", "", apk_path, flags=re.I) + "-qa-patched.apk")
    apktool = shutil.which("apktool") or "/opt/homebrew/bin/apktool"
    zipalign = find_build_tool("zipalign")
    apksigner = find_build_tool("apksigner")
    keystore = ensure_debug_keystore()
    abis = [a.strip() for a in args.abis.split(",") if a.strip()]

    work_dir = tempfile.mkdtemp(prefix="driftcheck_patch_")
    decoded = os.path.join(work_dir, "decoded")
    rebuilt = os.path.join(work_dir, "rebuilt.apk")
    aligned = os.path.join(work_dir, "aligned.apk")

    try:
        print(f"1/4 Decompiling {apk_path} ...")
        subprocess.check_call([apktool, "d", "-f", apk_path, "-o", decoded])

        print("2/4 Patching AndroidManifest.xml + network_security_config.xml ...")
        xml_dir = os.path.join(decoded, "res", "xml")
        os.makedirs(xml_dir, exist_ok=True)
        with open(os.path.join(xml_dir, "network_security_config.xml"), "w", encoding="utf-8") as f:
            f.write(NETWORK_SECURITY_CONFIG)

        package, entry_class = patch_manifest(os.path.join(decoded, "AndroidManifest.xml"))
        print(f"    package={package}, entry={entry_class}")

        if not args.no_frida:
            version = get_frida_version()
            print(f"3/4 Embedding frida-gadget {version} for {abis} ...")
            lib_root = os.path.join(decoded, "lib")
            existing_abis = [d for d in os.listdir(lib_root) if os.path.isdir(os.path.join(lib_root, d))] if os.path.isdir(lib_root) else []
            for abi in abis:
                if existing_abis and abi not in existing_abis:
                    print(f"    (warning: {abi} not in existing APK libs {existing_abis})")
                so_src = ensure_gadget(version, abi)
                abi_dir = os.path.join(lib_root, abi)
                os.makedirs(abi_dir, exist_ok=True)
                shutil.copy2(so_src, os.path.join(abi_dir, "libfrida-gadget.so"))
                with open(os.path.join(abi_dir, "libfrida-gadget.config.so"), "w", encoding="utf-8") as f:
                    json.dump(GADGET_CONFIG, f, indent=2)
            # Remove other ABIs that don't have frida-gadget so Android doesn't pick an unpatched ABI!
            for other in existing_abis:
                if other not in abis:
                    shutil.rmtree(os.path.join(lib_root, other))
            if not entry_class:
                raise RuntimeError("Could not determine Application/Activity entry class to inject frida-gadget.")
            inject_smali(decoded, entry_class)

        print("4/4 Rebuilding, zipaligning and signing ...")
        subprocess.check_call([apktool, "b", decoded, "-o", rebuilt])
        subprocess.check_call([zipalign, "-p", "-f", "4", rebuilt, aligned])
        subprocess.check_call([
            apksigner, "sign",
            "--ks", keystore,
            "--ks-pass", "pass:android",
            "--key-pass", "pass:android",
            "--ks-key-alias", "androiddebugkey",
            "--out", out_path,
            aligned,
        ])
        print(f"\nDONE! Patched APK: {out_path}")
    finally:
        shutil.rmtree(work_dir, ignore_errors=True)


if __name__ == "__main__":
    main()
