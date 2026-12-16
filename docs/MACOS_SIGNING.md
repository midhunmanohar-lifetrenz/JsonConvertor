# Signing and notarizing the Mac app

Until the app is signed with an Apple **Developer ID Application** certificate and notarized by Apple, every Mac shows
"Apple could not verify..." the first time (users get past it with *System Settings → Privacy & Security → Open Anyway*).
The build scripts and the release workflow are ready; what is missing is the certificate. It is **not** the "Apple Development"
certificate that Xcode creates: Apple only allows Developer ID certificates for apps shared outside the App Store.

## What you need (once)

Only the **Account Holder** or an **Admin** of the Apple Developer team can create these. A *Developer* role cannot.

1. A **Developer ID Application** certificate (developer.apple.com → Certificates → "+" → *Developer ID Application*).
   Install it in Keychain Access on a Mac, then export it with its private key as a `.p12` file with a password.
2. An **App Store Connect API key** for notarization (appstoreconnect.apple.com → Users and Access → Integrations → Keys),
   role *Developer*. Note the **Key ID** and the **Issuer ID**, and download the `AuthKey_XXXX.p8` file (it can be downloaded only once).

## Build a signed, notarized DMG on a Mac

With the certificate installed in your keychain:

```bash
security find-identity -v -p codesigning        # find the exact "Developer ID Application: ..." name
export CODESIGN_IDENTITY="Developer ID Application: <Team name> (<TEAMID>)"
export NOTARY_KEY_PATH=/path/to/AuthKey_XXXX.p8 NOTARY_KEY_ID=<key id> NOTARY_ISSUER=<issuer id>
./publish.sh mac
```

The script signs every library and the app with the hardened runtime (entitlements are in `installer/macos.entitlements`),
signs the DMG, sends it to Apple, waits for approval and staples the ticket. Check the result with:

```bash
spctl --assess --type open --context context:primary-signature -v dist/release/*.dmg
```

## Let GitHub do it on every release

Add these as repository secrets (Settings → Secrets and variables → Actions). Paste the values yourself; never put them in a file or a chat.

| Secret | Value |
|---|---|
| `MACOS_CERT_P12_BASE64` | the `.p12`, encoded with `base64 -i cert.p12 | pbcopy` |
| `MACOS_CERT_PASSWORD` | the password you set when exporting it |
| `NOTARY_KEY_P8_BASE64` | the `.p8`, encoded with `base64 -i AuthKey_XXXX.p8 | pbcopy` |
| `NOTARY_KEY_ID` | the Key ID |
| `NOTARY_ISSUER` | the Issuer ID |

When they are present, pushing a `v*` tag builds signed and notarized DMGs. Without them the workflow still builds the unsigned ones.

## Windows

The Windows installer is unsigned too, so SmartScreen shows "Run anyway". Removing that needs a code-signing certificate from a
certificate authority (an OV or EV certificate); it is a separate purchase and is not set up here.
