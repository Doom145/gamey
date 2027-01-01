# Making a version for everybody

macOS only opens a downloaded app without a warning when it is signed with a **Developer ID** certificate and Apple has
checked ("notarized") it. `scripts/package-mac.sh` does both. It is not the App Store: Apple only scans the app for malware.

## Once per Mac

1. **Certificate:** Xcode › Settings › Apple Accounts › your team › Manage Certificates › **+** › *Developer ID Application*.
   It needs the paid Apple Developer Program, and only the account holder can make it. An "Apple Development" certificate is not enough. Keep a
   backup (Keychain Access › export as .p12): Apple only allows a few of them.
2. **Notary login:** make an app-specific password at account.apple.com › Sign-In and Security, then run this and answer
   its questions (Apple Account, that password, team ID from developer.apple.com/account). It is kept in the keychain, never in this repository:

   ```sh
   xcrun notarytool store-credentials gamey-notary
   ```

3. Check: `scripts/package-mac.sh --check`

## Every version

1. The recipes this version needs are on `main` of the recipe repository. The app brings none: it fetches them at its first start.
   An older app reports recipes with a newer `protocol` instead of using them wrongly.
2. Commit and push everything, then:

   ```sh
   scripts/release.sh 1.0.0
   ```

   It builds and signs the app, lets Apple check it (this uploads the app to Apple), tests the finished zip as if it was downloaded,
   asks once, makes the GitHub release and updates the cask in
   [homebrew-gamey](https://github.com/DarkNebula0/homebrew-gamey). The cask's template is `scripts/homebrew/gamey.rb`: change it here, not there.

Only build, without publishing: `scripts/package-mac.sh 1.0.0 --notarize`. Don't change the app or zip it again with something else than `ditto`.

If Apple refuses, the script prints the reasons per file.

The script builds with Microsoft's .NET (it fetches a pinned one into `dist/cache`), not with an installed one: Homebrew's needs
libraries of Homebrew's. It stops when a part of the app needs something only this Mac has, or when it doesn't know the license of a
package (`scripts/collect-licenses.py`).

## How it is signed

Every program and library on its own, from the inside out, with the hardened runtime. The entitlements are `allow-jit`
(.NET), `audio-input` (macOS asks the app a game was started from for the microphone) and `automation.apple-events` (Finder
moves a removed Mac game to the Trash). Without a Developer ID certificate
the script signs for this Mac only.

To try the app like on a new Mac, without touching your own settings:

```sh
GAMEY_SETTINGS_DIR=/tmp/gamey-new dist/Gamey.app/Contents/MacOS/Gamey.App
```
