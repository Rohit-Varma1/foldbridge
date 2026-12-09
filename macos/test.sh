#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")"
mkdir -p .build/checks
# Only the platform-neutral core is compiled into the checks: no input capture,
# display, Keychain or phone access happens here.
swiftc -swift-version 5 -parse-as-library \
    Sources/FoldBridgeMac/Core/*.swift \
    Tests/FoldBridgeMacTests/*.swift -o .build/checks/FoldBridgeChecks
.build/checks/FoldBridgeChecks
