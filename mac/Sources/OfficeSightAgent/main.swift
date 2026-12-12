import AppKit
import OfficeSightCore

// OfficeSight Agent for Mac. One executable, three roles (see mac/MAC_DESIGN.md):
//   service  root LaunchDaemon: network, office key, rules that need root, stored activity
//   helper   per-user LaunchAgent: screen, input, notices, menu-bar icon, files as the user
//   (none)   the setup window, when someone double-clicks the app
setvbuf(stdout, nil, _IOLBF, 0)
let args = Array(CommandLine.arguments.dropFirst())

if args.contains("--version") || args.contains("-v") {
    print("OfficeSight Agent \(Const.version) (macOS)")
    exit(0)
}

switch args.first ?? "" {
case "service":
    Service(options: ServiceOptions(args)).run()
case "helper":
    let app = NSApplication.shared
    let helper = Helper(test: args.contains("--test"))
    app.delegate = helper
    app.setActivationPolicy(.accessory)
    app.run()
default:
    let app = NSApplication.shared
    let setup = SetupController()
    app.delegate = setup
    app.setActivationPolicy(.regular)
    app.run()
}
