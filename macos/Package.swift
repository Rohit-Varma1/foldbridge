// swift-tools-version: 6.0
import PackageDescription

let package = Package(
    name: "FoldBridgeMac",
    platforms: [.macOS(.v15)],
    products: [.executable(name: "FoldBridgeMac", targets: ["FoldBridgeMac"])],
    targets: [
        .executableTarget(name: "FoldBridgeMac")
    ],
    swiftLanguageModes: [.v5]
)
