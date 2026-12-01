import Foundation
import AppKit
import CryptoKit

struct UpdateInfo {
    let version: String
    let assetURL: URL
    let sha256: String?
    let pageURL: URL
}

#if !APPSTORE
/// Checks the latest GitHub release and installs it. Works only while the release is readable
/// without authentication (public repository). Downloads are restricted to GitHub hosts and
/// verified against the SHA-256 digest published by GitHub when available.
enum Updater {
    static let repo = "peregond/SuperCelik"

    static var currentVersion: String {
        (Bundle.main.infoDictionary?["CFBundleShortVersionString"] as? String) ?? "0.0.0"
    }

    #if arch(arm64)
    static let assetSuffix = "-macOS-apple-silicon.dmg"
    #else
    static let assetSuffix = "-macOS-intel.dmg"
    #endif

    private static func numeric(_ s: String) -> [Int]? {
        guard let r = s.range(of: #"\d+\.\d+\.\d+"#, options: .regularExpression) else { return nil }
        return s[r].split(separator: ".").compactMap { Int($0) }
    }

    private static func isNewer(_ remote: [Int], than local: [Int]) -> Bool {
        for (a, b) in zip(remote, local) where a != b { return a > b }
        return false
    }

    private static func trusted(_ url: URL) -> Bool {
        guard url.scheme == "https", let h = url.host else { return false }
        return h == "github.com" || h.hasSuffix(".github.com") || h.hasSuffix(".githubusercontent.com")
    }

    /// `info == nil && reachable` means up to date; `reachable == false` means no release info (offline / private repo).
    static func check() async -> (info: UpdateInfo?, reachable: Bool) {
        guard let url = URL(string: "https://api.github.com/repos/\(repo)/releases/latest") else { return (nil, false) }
        var req = URLRequest(url: url, timeoutInterval: 15)
        req.setValue("SuperCelik-updater", forHTTPHeaderField: "User-Agent")
        req.setValue("application/vnd.github+json", forHTTPHeaderField: "Accept")
        guard let (data, resp) = try? await URLSession.shared.data(for: req),
              (resp as? HTTPURLResponse)?.statusCode == 200,
              let json = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
              let tag = json["tag_name"] as? String else { return (nil, false) }

        guard let remote = numeric(tag), let local = numeric(currentVersion), isNewer(remote, than: local) else {
            return (nil, true)
        }
        let assets = json["assets"] as? [[String: Any]] ?? []
        guard let a = assets.first(where: { ($0["name"] as? String)?.hasSuffix(assetSuffix) == true }),
              let s = a["browser_download_url"] as? String, let assetURL = URL(string: s), trusted(assetURL),
              let page = (json["html_url"] as? String).flatMap(URL.init(string:)) else { return (nil, true) }
        // no published SHA-256 = nothing to check the download against: such a release is not installed automatically
        guard let d = a["digest"] as? String, d.hasPrefix("sha256:"), d.count == 7 + 64 else { return (nil, true) }
        let sha: String? = String(d.dropFirst(7))
        return (UpdateInfo(version: remote.map(String.init).joined(separator: "."),
                           assetURL: assetURL, sha256: sha, pageURL: page), true)
    }

    enum UpdateError: LocalizedError {
        case checksum, untrusted
        var errorDescription: String? {
            switch self {
            case .checksum: return "Checksum mismatch: download rejected"
            case .untrusted: return "Untrusted download URL"
            }
        }
    }

    /// The installer script. The new app is copied next to the old one, checked (valid signature, the same bundle
    /// identifier) and only then swapped in with two renames; if anything fails the old app stays where it was.
    /// $1 = dmg, $2 = the running .app, $3 = its bundle identifier.
    static let installScript = """
    #!/bin/sh
    sleep 1
    MNT=$(mktemp -d /tmp/supercelik.XXXXXX) || exit 1
    STAGE="$(dirname "$2")/.SuperCelik-update.$$"
    OLD="$(dirname "$2")/.SuperCelik-old.$$"
    cleanup() { rm -rf "$STAGE"; hdiutil detach -quiet "$MNT" 2>/dev/null; rmdir "$MNT" 2>/dev/null; }
    fail() { cleanup; open "$2"; exit 1; }
    hdiutil attach -nobrowse -quiet -readonly -mountpoint "$MNT" "$1" || fail
    NEW=$(ls -d "$MNT"/*.app 2>/dev/null | head -n 1)
    [ -n "$NEW" ] || fail
    cp -R "$NEW" "$STAGE" || fail
    codesign --verify --deep --strict "$STAGE" || fail
    ID=$(codesign -dv "$STAGE" 2>&1 | sed -n 's/^Identifier=//p')
    [ -z "$3" ] || [ "$ID" = "$3" ] || fail
    xattr -dr com.apple.quarantine "$STAGE"
    mv "$2" "$OLD" || fail
    if ! mv "$STAGE" "$2"; then mv "$OLD" "$2"; fail; fi
    rm -rf "$OLD"
    cleanup
    rm -f "$1"
    open "$2"
    """

    /// Downloads the .dmg, verifies it, replaces the running .app and relaunches it.
    /// If the app is not in a writable location the .dmg is just opened (drag to Applications).
    @MainActor static func install(_ info: UpdateInfo) async throws {
        guard trusted(info.assetURL) else { throw UpdateError.untrusted }
        let (tmp, _) = try await URLSession.shared.download(from: info.assetURL)
        let dir = URL(fileURLWithPath: NSTemporaryDirectory()).appendingPathComponent("SuperCelikUpdate")
        try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        let dmg = dir.appendingPathComponent(info.assetURL.lastPathComponent)
        try? FileManager.default.removeItem(at: dmg)
        try FileManager.default.moveItem(at: tmp, to: dmg)

        let got = SHA256.hash(data: try Data(contentsOf: dmg)).map { String(format: "%02x", $0) }.joined()
        guard let want = info.sha256, got.lowercased() == want.lowercased() else {
            try? FileManager.default.removeItem(at: dmg); throw UpdateError.checksum
        }

        let app = Bundle.main.bundleURL
        let writable = app.pathExtension == "app" &&
            FileManager.default.isWritableFile(atPath: app.deletingLastPathComponent().path)
        guard writable else { NSWorkspace.shared.open(dmg); return }

        let script = dir.appendingPathComponent("install.sh")
        try installScript.write(to: script, atomically: true, encoding: .utf8)

        let p = Process()
        p.executableURL = URL(fileURLWithPath: "/bin/sh")
        p.arguments = [script.path, dmg.path, app.path, Bundle.main.bundleIdentifier ?? ""]
        try p.run()
        NSApp.terminate(nil)
    }
}
#else
/// Mac App Store build: updates come from the store, so there is no updater (and no network code).
enum Updater {
    static var currentVersion: String { (Bundle.main.infoDictionary?["CFBundleShortVersionString"] as? String) ?? "0.0.0" }
    static func check() async -> (info: UpdateInfo?, reachable: Bool) { (nil, true) }
    @MainActor static func install(_ info: UpdateInfo) async throws {}
}
#endif
