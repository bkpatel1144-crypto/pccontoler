import Foundation

/// Where the Mac agent lives once installed, and the launchd files that start it.
enum Paths {
    static let appPath = "/Applications/OfficeSight Agent.app"
    static let dataDir = "/Library/Application Support/OfficeSight"
    static let keyFile = dataDir + "/key"
    static let policyFile = dataDir + "/policy.txt"
    static let auditFile = dataDir + "/audit.log"
    static let activityDir = dataDir + "/activity"
    static let shotsDir = dataDir + "/shots"
    static let socketPath = "/var/run/officesight.sock"
    static let hostsFile = "/private/etc/hosts"

    static let daemonLabel = "app.officesight.agent"
    static let helperLabel = "app.officesight.helper"
    static let daemonPlist = "/Library/LaunchDaemons/app.officesight.agent.plist"
    static let helperPlist = "/Library/LaunchAgents/app.officesight.helper.plist"

    /// File name of this executable inside Contents/MacOS ("OfficeSightAgent" when built by SwiftPM).
    static var executableName: String {
        Bundle.main.executableURL?.lastPathComponent ?? "OfficeSightAgent"
    }

    static var installedExecutable: String { appPath + "/Contents/MacOS/" + executableName }

    /// LaunchDaemon: the root service, started at boot and kept running.
    static func daemonPlistData() -> Data {
        let dict: [String: Any] = [
            "Label": daemonLabel,
            "ProgramArguments": [installedExecutable, "service"],
            "RunAtLoad": true,
            "KeepAlive": true,
            "ProcessType": "Standard",
            "StandardErrorPath": dataDir + "/service.err",
        ]
        return plistData(dict)
    }

    /// LaunchAgent: the helper, started in every signed-in (Aqua) session and kept running.
    static func helperPlistData() -> Data {
        let dict: [String: Any] = [
            "Label": helperLabel,
            "ProgramArguments": [installedExecutable, "helper"],
            "RunAtLoad": true,
            "KeepAlive": true,
            "LimitLoadToSessionType": "Aqua",
            "ProcessType": "Interactive",
        ]
        return plistData(dict)
    }

    static func plistData(_ dict: [String: Any]) -> Data {
        (try? PropertyListSerialization.data(fromPropertyList: dict, format: .xml, options: 0)) ?? Data()
    }
}

/// Shell scripts the setup window runs with administrator rights (`do shell script … with administrator privileges`).
/// Every value is passed as a single-quoted shell word.
enum Scripts {
    /// 'text' with any ' inside escaped for /bin/sh.
    static func q(_ s: String) -> String { "'" + s.replacingOccurrences(of: "'", with: "'\\''") + "'" }

    /// Install, update, repair or change the office password.
    /// `verifyFile` (optional) holds the key of the current office password; it must match the installed key.
    static func install(source: String, keyFile: String, verifyFile: String?, daemonPlist: String, helperPlist: String,
                        uid: uid_t, userName: String) -> String {
        """
        #!/bin/sh
        # OfficeSight Agent: install or update. Runs as root from the setup window.
        SRC=\(q(source))
        APP=\(q(Paths.appPath))
        EXE=\(q(Paths.installedExecutable))
        DATA=\(q(Paths.dataDir))
        DAEMON=\(q(Paths.daemonPlist))
        AGENT=\(q(Paths.helperPlist))
        GUIUID=\(uid)
        NEWKEY=\(q(keyFile))
        VERIFY=\(q(verifyFile ?? ""))
        log() { mkdir -p "$DATA"; echo "$(date '+%Y-%m-%d %H:%M:%S')  $1" >> "$DATA/audit.log"; }

        # 1. Changing or repairing needs the office password that is installed now.
        if [ -n "$VERIFY" ] && [ -f "$DATA/key" ]; then
          if ! cmp -s "$VERIFY" "$DATA/key"; then
            log "Wrong office password typed while trying to change the agent"
            exit 5
          fi
        fi

        # 2. Stop an older copy.
        launchctl bootout "gui/$GUIUID" "$AGENT" >/dev/null 2>&1
        launchctl bootout system "$DAEMON" >/dev/null 2>&1
        sleep 1

        # 3. Copy the app.
        if [ "$SRC" != "$APP" ]; then
          rm -rf "$APP"
          ditto "$SRC" "$APP" || exit 10
        fi
        xattr -dr com.apple.quarantine "$APP" >/dev/null 2>&1
        chown -R root:wheel "$APP"
        chmod -R go-w "$APP"

        # 4. The office key and the data folder: root only.
        mkdir -p "$DATA" || exit 11
        chown root:wheel "$DATA"
        chmod 700 "$DATA"
        install -m 600 -o root -g wheel "$NEWKEY" "$DATA/key" || exit 11

        # 5. Start the service at boot and the helper at every sign-in.
        install -m 644 -o root -g wheel \(q(daemonPlist)) "$DAEMON" || exit 12
        install -m 644 -o root -g wheel \(q(helperPlist)) "$AGENT" || exit 12

        # 6. Let the admin app reach it through the macOS firewall.
        FW=/usr/libexec/ApplicationFirewall/socketfilterfw
        "$FW" --add "$EXE" >/dev/null 2>&1
        "$FW" --unblockapp "$EXE" >/dev/null 2>&1

        # 7. Start both now.
        launchctl enable system/\(Paths.daemonLabel) >/dev/null 2>&1
        launchctl bootstrap system "$DAEMON" >/dev/null 2>&1 || launchctl kickstart -k system/\(Paths.daemonLabel) >/dev/null 2>&1 || exit 13
        launchctl enable "gui/$GUIUID/\(Paths.helperLabel)" >/dev/null 2>&1
        launchctl bootstrap "gui/$GUIUID" "$AGENT" >/dev/null 2>&1 || launchctl kickstart -k "gui/$GUIUID/\(Paths.helperLabel)" >/dev/null 2>&1
        log "Installed by "\(q(userName))
        exit 0
        """
    }

    /// Adds an admin address for a Mac on another Wi-Fi (newest first). The service reads the file every few seconds.
    /// `address` has been through Callback.cleanHubs, so it only holds letters, digits, dots, dashes and one colon.
    static func addHub(_ address: String) -> String {
        """
        #!/bin/sh
        DATA=\(q(Paths.dataDir))
        [ -d "$DATA" ] || exit 14
        F="$DATA/hubs.txt"
        { printf '%s\\n' \(q(address)); [ -f "$F" ] && cat "$F"; } > "$F.new" || exit 11
        mv "$F.new" "$F" && chmod 644 "$F" || exit 11
        exit 0
        """
    }

    /// Uninstall. `verifyFile` holds the key of the office password typed in the setup window.
    static func uninstall(verifyFile: String, uid: uid_t, userName: String) -> String {
        """
        #!/bin/sh
        # OfficeSight Agent: remove. Runs as root from the setup window.
        APP=\(q(Paths.appPath))
        EXE=\(q(Paths.installedExecutable))
        DATA=\(q(Paths.dataDir))
        DAEMON=\(q(Paths.daemonPlist))
        AGENT=\(q(Paths.helperPlist))
        GUIUID=\(uid)
        VERIFY=\(q(verifyFile))
        log() { mkdir -p "$DATA"; echo "$(date '+%Y-%m-%d %H:%M:%S')  $1" >> "$DATA/audit.log"; }

        # 1. Removing needs the office password.
        if [ -f "$DATA/key" ] && ! cmp -s "$VERIFY" "$DATA/key"; then
          log "Wrong office password typed while trying to remove the agent"
          exit 5
        fi

        # 2. Stop the helper in every signed-in session, then the service.
        for U in $(ps -axo uid=,command= | awk '/OfficeSight Agent helper/ && !/awk/ {print $1}' | sort -u); do
          launchctl bootout "gui/$U" "$AGENT" >/dev/null 2>&1
        done
        launchctl bootout "gui/$GUIUID" "$AGENT" >/dev/null 2>&1
        launchctl bootout system "$DAEMON" >/dev/null 2>&1
        pkill -f 'OfficeSight Agent (service|helper)' >/dev/null 2>&1
        rm -f "$DAEMON" "$AGENT" \(q(Paths.socketPath))

        # 3. Allow blocked websites again.
        if grep -q '^# BEGIN OfficeSight' /etc/hosts; then
          sed -i '' '/^# BEGIN OfficeSight/,/^# END OfficeSight/d' /etc/hosts
          dscacheutil -flushcache
          killall -HUP mDNSResponder >/dev/null 2>&1
        fi

        # 4. Firewall entry, office key, recorded activity and screenshots. The audit log stays.
        /usr/libexec/ApplicationFirewall/socketfilterfw --remove "$EXE" >/dev/null 2>&1
        rm -rf "$DATA/key" "$DATA/shots" "$DATA/activity" "$DATA/policy.txt" "$DATA/policy.txt.tmp" "$DATA/service.err"
        log "Uninstalled by "\(q(userName))
        rm -rf "$APP"
        exit 0
        """
    }
}
