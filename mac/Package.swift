// swift-tools-version:5.7
// OfficeSight for Mac: the employee agent and the admin app, built from one package.
// Build on a Mac (or the GitHub Actions macOS runner) with ./build-mac.sh, which wraps the
// executables in .app bundles. The wire protocol is shared with the Windows apps: see ../PROTOCOL.md.
import PackageDescription

let package = Package(
    name: "OfficeSight",
    platforms: [.macOS(.v13)],
    products: [
        .executable(name: "OfficeSightAgent", targets: ["OfficeSightAgent"]),
        .executable(name: "OfficeSightAdmin", targets: ["OfficeSightAdmin"]),
    ],
    targets: [
        .target(name: "OfficeSightCore", path: "Sources/OfficeSightCore"),
        .executableTarget(name: "OfficeSightAgent", dependencies: ["OfficeSightCore"], path: "Sources/OfficeSightAgent"),
        .executableTarget(name: "OfficeSightAdmin", dependencies: ["OfficeSightCore"], path: "Sources/OfficeSightAdmin"),
        .testTarget(name: "OfficeSightCoreTests", dependencies: ["OfficeSightCore"], path: "Tests/OfficeSightCoreTests"),
    ]
)
