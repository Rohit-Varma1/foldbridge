#!/usr/bin/env python3
"""Persistent local signing. Only public certificate metadata belongs in this repository.

The private key is imported as non-extractable into the default login Keychain, with
/usr/bin/codesign as its permitted signing tool. No global trust or existing ACLs change.
"""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parent.parent
PUBLIC = ROOT / "Signing"
CERT = PUBLIC / "certificate.der"
CONFIG = PUBLIC / "identity.json"
NAME = "FoldBridge Local Development"
APP_ID = "com.rohitvarma.foldbridge.mac"


def run(args, **kwargs):
    return subprocess.run(args, check=True, text=True, **kwargs)


def read_identity():
    if not CONFIG.is_file() or not CERT.is_file():
        raise RuntimeError("No persistent signing identity configured. Run ./setup-signing.sh once; builds never fall back to ad-hoc signing.")
    config = json.loads(CONFIG.read_text())
    der = CERT.read_bytes()
    if config.get("version") != 1 or config.get("sha1") != hashlib.sha1(der).hexdigest().upper() or config.get("sha256") != hashlib.sha256(der).hexdigest():
        raise RuntimeError("The pinned signing certificate and identity metadata do not match.")
    return config


def require_identity():
    config = read_identity()
    # Self-signed identities need not be system-trusted for Keychain code identity.
    # Do not use -v (trusted identities only) and do not add a global trust override.
    result = run(["/usr/bin/security", "find-identity", "-p", "codesigning"], capture_output=True)
    found = re.findall(r'^\s*\d+\) ([A-Fa-f0-9]{40}) "', result.stdout, re.MULTILINE)
    if config["sha1"] not in [value.upper() for value in found]:
        raise RuntimeError("The pinned FoldBridge signing identity is missing from Keychain. Restore that identity; do not create a replacement or use ad-hoc signing.")
    return config


def initialize():
    if CONFIG.exists() or CERT.exists():
        require_identity()
        print("Reusing the existing FoldBridge signing identity. No key was created.")
        return
    # A previous interrupted setup must not silently rotate a user's identity.
    prior = subprocess.run(["/usr/bin/security", "find-certificate", "-c", NAME], capture_output=True)
    if prior.returncode == 0:
        raise RuntimeError("A FoldBridge certificate already exists in Keychain. Recover and verify its public metadata instead of creating another key.")
    keychain = run(["/usr/bin/security", "default-keychain", "-d", "user"], capture_output=True).stdout.strip().strip('"')
    if not keychain or not Path(keychain).is_file():
        raise RuntimeError("A default user Keychain is required. No system Keychain is used.")
    previous_umask = os.umask(0o077)
    try:
        # Temporary private material is never under the repository and is removed
        # once imported. Import without -P keeps passwords out of command arguments.
        with tempfile.TemporaryDirectory(prefix="foldbridge-signing-") as temporary:
            folder = Path(temporary)
            key, pem, der = folder / "private.pem", folder / "certificate.pem", folder / "certificate.der"
            run(["openssl", "genrsa", "-traditional", "-out", str(key), "3072"], capture_output=True)
            run(["openssl", "req", "-new", "-x509", "-key", str(key), "-out", str(pem), "-days", "3650", "-sha256",
                 "-subj", "/CN=" + NAME,
                 "-addext", "basicConstraints=critical,CA:FALSE",
                 "-addext", "keyUsage=critical,digitalSignature",
                 "-addext", "extendedKeyUsage=critical,codeSigning"], capture_output=True)
            run(["openssl", "x509", "-in", str(pem), "-outform", "DER", "-out", str(der)], capture_output=True)
            certificate = der.read_bytes()
            config = {"version": 1, "kind": "local-development", "name": NAME,
                      "sha1": hashlib.sha1(certificate).hexdigest().upper(), "sha256": hashlib.sha256(certificate).hexdigest()}
            # Keep public metadata even if import fails, so a retry cannot create a
            # different identity behind the user's back. Never store private bytes here.
            PUBLIC.mkdir(exist_ok=True)
            CERT.write_bytes(certificate)
            CONFIG.write_text(json.dumps(config, indent=2) + "\n")
            run(["/usr/bin/security", "import", str(pem), "-k", keychain, "-t", "cert", "-f", "pemseq"])
            run(["/usr/bin/security", "import", str(key), "-k", keychain, "-t", "priv", "-f", "openssl", "-x", "-T", "/usr/bin/codesign"])
        require_identity()
        print("Persistent FoldBridge signing identity installed in the user Keychain.")
        print("Private key: non-extractable. Global trust settings and existing Keychain items: unchanged.")
    finally:
        os.umask(previous_umask)


def requirement(config, identifier):
    if not re.fullmatch(r"[A-Za-z0-9.-]+", identifier):
        raise RuntimeError("Invalid code signing identifier")
    return f'identifier "{identifier}" and certificate leaf = H"{config["sha1"]}"'


def sign(path, identifier):
    config = require_identity()
    expected = requirement(config, identifier)
    run(["/usr/bin/codesign", "--force", "--sign", config["sha1"], "--options", "runtime", "--timestamp=none", "--identifier", identifier,
         "--requirements", "=designated => " + expected, str(path)])
    run(["/usr/bin/codesign", "--verify", "--strict", "--test-requirement", "=" + expected, str(path)])
    actual = run(["/usr/bin/codesign", "--display", "--requirements", "-", str(path)], capture_output=True)
    if "cdhash H" in actual.stdout + actual.stderr:
        raise RuntimeError("The designated requirement unexpectedly depends on one specific build")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)
    commands.add_parser("init")
    commands.add_parser("check")
    signing = commands.add_parser("sign")
    signing.add_argument("path", type=Path)
    signing.add_argument("--identifier", default=APP_ID)
    args = parser.parse_args()
    try:
        if args.command == "init": initialize()
        elif args.command == "check":
            config = require_identity(); print("Signing identity: " + config["name"] + " (" + config["sha1"] + ")")
        elif args.command == "sign": sign(args.path, args.identifier)
    except (RuntimeError, OSError, ValueError, subprocess.CalledProcessError) as error:
        # Never print subprocess buffers: setup commands can handle private material.
        parser.exit(1, "Signing failed: " + str(error) + "\n")


if __name__ == "__main__":
    main()
