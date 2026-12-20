// swift-tools-version: 6.0
import PackageDescription

// Synthetic fixture. The scanner does not build it or resolve any dependency.
let package = Package(
    name: "SwiftSqlEngineAttribution",
    products: [
        .library(name: "SwiftSqlEngineAttribution", targets: ["App"])
    ],
    targets: [
        .target(name: "App", resources: [.process("Resources")])
    ]
)
