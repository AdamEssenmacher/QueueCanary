// swift-tools-version: 5.9
import PackageDescription

let package = Package(
    name: "Screens",
    platforms: [.macOS(.v14)],
    products: [.library(name: "Screens", type: .dynamic, targets: ["Screens"])],
    targets: [
        .binaryTarget(name: "OahuRuntime", path: ".oahu/OahuRuntime.xcframework"),
        .binaryTarget(name: "OahuSwiftUI", path: ".oahu/OahuSwiftUI.xcframework"),
        .target(name: "Screens", dependencies: ["OahuRuntime", "OahuSwiftUI"])
    ]
)
