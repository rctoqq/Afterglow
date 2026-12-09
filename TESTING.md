# Acceptance checklist — run on Windows before publishing

## Automated checks (included, not executed here)
- Compile with .NET Framework C# compiler.
- Load embedded XAML and ICO in STA mode; check selected named controls exist.
- Round-trip representative DesktopOptions through JSON; verify sample timed lyrics parser output.
- Repeat smoke check after obfuscation.
- Install silently on disposable Windows runner; confirm executable, license, user guide and no raw sources; run smoke test, uninstall.
- Verify Authenticode signatures if signing enabled and generate SHA-256 checksum.

## Interactive checks (not executed here)
- [ ] Fresh installation and launch via Start menu and optional desktop shortcut on Windows 10/11.
- [ ] Existing version data: backup `%LOCALAPPDATA%\Afterglow`, verify settings, imports, manual cover and card position survive install/restart/uninstall/reinstall.
- [ ] Spotify Free and Premium if available: detect playback, reconnect, track changes, play/pause, previous/next, seek and position synchronization.
- [ ] Artwork via media session, fallback catalogs and manual selection; offline/missing-art fallback.
- [ ] LRCLIB synced/untimed lyrics and imported LRC, word timestamps, estimated word timing, offset and clicking a lyric to seek.
- [ ] Main lyrics show/hide, follow/manual scroll, cover-only view, dock and fullscreen.
- [ ] Preview desktop, overlay click-through and behind-icons mode, primary monitor, desktop visibility, Explorer restart; ensure wallpaper remains intact.
- [ ] Four lyric animation modes including random trail, both fade modes, tint, transition speed and positions.
- [ ] Six LED effects including Snake chase, palette, Spectrum, custom color, speed and intensity.
- [ ] Desktop card controls, seeking, dragging and persisted location.
- [ ] Version dialog ownership notice, installer publisher and EULA; Updates opens only configured official HTTPS link or shows unconfigured notice.
- [ ] Signatures verify, public package contains no raw source, mapping file, build scripts or private keys.
- [ ] Test performance during extended playback and clean shutdown. Review external-service terms and content permissions before release.

## Static checks completed during preparation
Original Desktop.cs, DesktopCard.cs, Media.cs, Window.xaml, ICO and manifest are byte-identical to uploaded ZIP. XML parses; all literal UI<T>(name) references resolve to names in original XAML; embedded resource names match build script; original personal download URL removed. No actual executable or installer has been built in this environment. These checks are not evidence of runtime compatibility.
