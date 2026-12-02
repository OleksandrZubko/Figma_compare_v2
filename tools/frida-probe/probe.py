"""Attach Frida to an Android app and print the runtime properties of its View tree as JSON.

Usage: probe.py --serial emulator-5554 --package com.example.app [--agent _agent.js] [--timeout 20]

Needs the `frida` Python module on this machine and a frida-server of the same version running on the
device (as root). On any failure it prints {"error": "..."} and exits with code 2, so Driftcheck can fall
back to the screenshot-only comparison.
"""

import argparse
import json
import os
import shutil
import subprocess
import sys
import threading


def fail(message):
    print(json.dumps({"error": message}))
    sys.exit(2)


def find_adb():
    adb = shutil.which("adb")
    if adb:
        return adb
    for env in ("ANDROID_HOME", "ANDROID_SDK_ROOT"):
        sdk = os.environ.get(env)
        if sdk:
            cand = os.path.join(sdk, "platform-tools", "adb")
            if os.path.exists(cand):
                return cand
    mac_cand = os.path.expanduser("~/Library/Android/sdk/platform-tools/adb")
    return mac_cand if os.path.exists(mac_cand) else "adb"


def attach_gadget(frida, serial):
    """Fallback for non-rooted devices running an APK patched with frida-gadget (listen on 127.0.0.1:27042)."""
    adb = find_adb()
    out = subprocess.check_output([adb, "-s", serial, "forward", "tcp:0", "tcp:27042"], text=True, stderr=subprocess.PIPE).strip()
    local_port = int(out)
    def cleanup():
        subprocess.run([adb, "-s", serial, "forward", "--remove", f"tcp:{local_port}"],
                       stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    try:
        remote = frida.get_device_manager().add_remote_device(f"127.0.0.1:{local_port}")
        session = remote.attach("Gadget")
        return session, cleanup
    except Exception:
        cleanup()
        raise


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--serial", required=True)
    parser.add_argument("--package", required=True)
    parser.add_argument("--agent", default=os.path.join(os.path.dirname(os.path.abspath(__file__)), "_agent.js"))
    parser.add_argument("--timeout", type=float, default=20)
    args = parser.parse_args()

    try:
        import frida
    except ImportError:
        fail("The frida Python module is not installed (pip3 install frida).")

    try:
        with open(args.agent, encoding="utf-8") as f:
            source = f.read()
    except OSError as e:
        fail(f"Could not read the Frida agent: {e}")

    session = None
    cleanup = None

    try:
        device = frida.get_device(args.serial, timeout=3)
        apps = device.enumerate_applications(identifiers=[args.package])
        pid = next((a.pid for a in apps if a.identifier == args.package and a.pid), 0)
        if pid:
            session = device.attach(pid)
    except frida.ServerNotRunningError:
        pass
    except Exception:  # noqa: BLE001
        pass

    if session is None:
        try:
            session, cleanup = attach_gadget(frida, args.serial)
        except Exception as e:  # noqa: BLE001
            fail(f"Could not attach Frida via frida-server or frida-gadget on {args.serial}: {e}")

    try:
        script = session.create_script(source)
        script.load()

        result = {}

        def run():
            try:
                result["value"] = script.exports_sync.dump()
            except Exception as e:  # noqa: BLE001
                result["error"] = str(e)

        worker = threading.Thread(target=run, daemon=True)
        worker.start()
        worker.join(args.timeout)
        if worker.is_alive():
            fail(f"The Frida agent didn't answer in {args.timeout:g} s.")
        if "error" in result:
            fail(f"The Frida agent failed: {result['error']}")
        print(result["value"])
    except Exception as e:  # noqa: BLE001
        fail(f"Frida failed: {e}")
    finally:
        if session is not None:
            try:
                session.detach()
            except Exception:  # noqa: BLE001
                pass
        if cleanup is not None:
            cleanup()


if __name__ == "__main__":
    main()
