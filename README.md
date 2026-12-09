# Afterglow Desktop 2.1.7 — PRIVATE release engineering package

**Not an installer. Do not publish this ZIP or repository.** It contains the editable source and build tools. The intended public output is `release/Afterglow-Setup.exe` and `release/SHA256.txt` only. The installer is not included because this package was prepared in Linux, without a Windows WPF runtime, compiler, Inno Setup or publisher signing certificate. The Windows build and runtime tests have not been executed.

## Simplest route: private GitHub Actions build (owner only)

1. Create a new **private** GitHub repository. Extract this ZIP and upload its contents, including `.github/workflows/windows-release.yml`. Do not make the repository public. If using GitHub's web uploader, confirm that hidden directories are included; alternatively add the workflow file manually at its exact path.
2. Enable Actions if needed. Open Actions → Build private Windows test installer → Run workflow. Enter your actual legal publisher/rights-holder name; do not enter a name you lack authority to use. Optionally enter your official HTTPS release page. No domain is assumed or created.
3. On a successful run, download `Afterglow-unsigned-test-installer` from the workflow artifacts. It contains the installer and SHA-256 checksum, not source. This is an unsigned test build, not an authenticated public release. If the build fails, use its log to diagnose the error; it intentionally stops instead of silently releasing unobfuscated code.
4. Complete the interactive acceptance checklist in `TESTING.md`. Do not publish until it passes. For public distribution, sign the application and setup using an authorized code-signing certificate as described below. Review the draft license and rights to third-party content before release.

## Local owner/developer build on Windows

Prerequisites on the **build computer only**: .NET Framework 4.8 (built-in compiler), .NET 8 SDK, Inno Setup 6, internet access to NuGet, and Windows SDK SignTool for signing. End users need only Windows 10/11 and .NET Framework 4.8 or later; no compiler or developer SDK.

From the extracted directory in PowerShell:

```powershell
.\build\Build-Release.ps1 -Publisher 'Your legal name' -AllowUnsigned
```

For an authenticated public build, use a valid code-signing certificate accessible in your Windows certificate store (with private-key access). Never upload the key or PFX to GitHub:

```powershell
.\build\Build-Release.ps1 -Publisher 'Your legal name' -UpdateUrl 'https://your-official-domain.example/releases' -CertificateThumbprint 'YOUR_CERTIFICATE_THUMBPRINT'
```

Replace all examples with real values. The script signs the obfuscated executable before packaging and then signs the installer, with SHA-256 and timestamping. It verifies both signatures. Cloud/hardware-backed signing products may require their own provider configuration. The signing step is prepared, not performed here. `-AllowUnsigned` is only for internal testing. The installer refuses systems without .NET Framework 4.8; it does not download a compiler.

Build stages: generate publisher metadata and license → compile all five original C# modules with embedded XAML and icon → smoke test → Obfuscar 2.2.50 → smoke test → optional Authenticode signature → Inno Setup → optional installer signature → checksum. The private CI additionally tests silent installation, absence of source files, installed app smoke mode and uninstallation. Do not distribute `build-output` (contains unobfuscated EXE, generated code and possible mapping file).

## Design decisions and compatibility

- Kept version 2.1.7, original WPF XAML, icons, media/desktop modules, local data directory `%LOCALAPPDATA%\Afterglow`, and existing settings names. Installer writes binaries into `%LOCALAPPDATA%\Programs\Afterglow`; it does not delete saved lyrics or settings on uninstall.
- Embedded the original loose XAML as a manifest resource, not BAML. It can still be extracted from the executable. Loading semantics remain similar to the original; no markup redesign was attempted.
- Obfuscation is deliberately limited to the pure lyrics parser initially. Other application types, public settings fields/properties, generated code and strings remain intact to minimize WPF, dynamic/WinRT, serialization and native interop risk. This is modest protection, not comprehensive anti-reverse-engineering. Stronger profiles require further regression testing.
- Replaced the personal ChatGPT download link with a user-initiated Updates button that opens the publisher-configured HTTPS release page. No automatic downloads, executions, fabricated server or embedded credentials. The page is not configured unless supplied by the owner. For future releases, increment all version metadata and publish signed installers on that page; automatic signed manifest-based updates would be a separate feature.
- Added publisher metadata, copyright in the version/diagnostics dialog and draft proprietary license. Legal ownership of AI-assisted code, brand availability and content/service permissions need independent verification. No legal registration is performed.
- No original Spotify/media controls or artwork/lyrics service endpoints were removed. The catalog user agent no longer identifies the development site. If a provider requires contact information, set the official release URL or update the user agent appropriately before publishing.

## Security limits

Private source code, compilation, obfuscation and signing serve different purposes. They cannot prevent copying a binary or determined reverse engineering. Signing identifies the publisher and detects modification; it does not encrypt the application. The software contains no new licensing server or activation mechanism. The license is a draft, not legal advice or proof of copyright registration.
