#!/usr/bin/env bash
# Builds the React UI and publishes the standalone Windows exe to ./publish/Melvor-II-Foreman.exe and the Linux app to
# ./publish/MelvorIIForeman-x86_64.AppImage (LINUX.md). MELVOR_SKIP_LINUX=1 skips the Linux build.
# Works from WSL/Linux (cross-publish) or Git Bash on Windows.
# Run it (`tools/publish.sh`); sourcing also works and leaves your shell options untouched.
# MELVOR_VERSION=v1.2.3 (or V1.2.3, 1.2.3) stamps the exe with that version, as the release workflow does from the tag;
# without it the exe is a dev build (0.0.0-dev), which never checks for updates.

# BASH_SOURCE (not $0) so the repo root is found when the script is sourced too.
_melvor_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"

# Subshell: `set -e` and friends stay inside it instead of leaking into an interactive shell.
(
  set -euo pipefail
  root="$_melvor_root"

  # Pinned AppImage tools (checksums = GitHub's release digests), cached outside the repo. The type-2 runtime is the
  # static one: the AppImage starts without libfuse2 (missing on Ubuntu 26.04 by default).
  appimagetool_url="https://github.com/AppImage/appimagetool/releases/download/1.9.1/appimagetool-x86_64.AppImage"
  appimagetool_sha="ed4ce84f0d9caff66f50bcca6ff6f35aae54ce8135408b3fa33abfc3cb384eb0"
  runtime_url="https://github.com/AppImage/type2-runtime/releases/download/20251108/runtime-x86_64"
  runtime_sha="2fca8b443c92510f1483a883f60061ad09b46b978b2631c807cd873a47ec260d"
  tools="${XDG_CACHE_HOME:-$HOME/.cache}/melvor-calc-tools"

  fetch() { # url sha256 file
    if [[ ! -f "$3" ]] || ! echo "$2  $3" | sha256sum -c --status; then
      mkdir -p "$(dirname "$3")"
      curl -fsSL -o "$3.part" "$1"
      echo "$2  $3.part" | sha256sum -c --status || { echo "checksum mismatch: $1" >&2; rm -f "$3.part"; return 1; }
      mv "$3.part" "$3"
    fi
    chmod +x "$3"
  }

  publish_linux() {
    local build="$root/publish/.linux" appdir="$root/publish/.linux/AppDir" name="MelvorIIForeman"
    rm -rf "$build"
    dotnet publish "$root/src/Melvor.Linux" -c Release -o "$build/bin" ${version_args[@]+"${version_args[@]}"}
    mkdir -p "$appdir/usr/bin"
    cp "$build/bin/$name" "$appdir/usr/bin/$name"
    cp "$root/src/Melvor.Linux/app.png" "$appdir/$name.png"
    cp "$root/src/Melvor.Linux/app.png" "$appdir/.DirIcon"
    # Same entry as DesktopEntry.Text (the one the app writes to the menu), with Exec the binary inside the image.
    cat > "$appdir/$name.desktop" <<DESKTOP
[Desktop Entry]
Type=Application
Name=Melvor II Foreman
Comment=Calculators, planner and combat simulator for Melvor Idle 2
Exec=$name
Icon=$name
StartupWMClass=$name
Categories=Game;
Terminal=false
DESKTOP
    cat > "$appdir/AppRun" <<'APPRUN'
#!/bin/sh
here="$(dirname "$(readlink -f "$0")")"
exec "$here/usr/bin/MelvorIIForeman" "$@"
APPRUN
    chmod +x "$appdir/AppRun" "$appdir/usr/bin/$name"
    fetch "$appimagetool_url" "$appimagetool_sha" "$tools/appimagetool-1.9.1-x86_64.AppImage"
    fetch "$runtime_url" "$runtime_sha" "$tools/runtime-20251108-x86_64"
    # Extract-and-run: no FUSE needed to run appimagetool itself (WSL, CI containers).
    ARCH=x86_64 APPIMAGE_EXTRACT_AND_RUN=1 "$tools/appimagetool-1.9.1-x86_64.AppImage" --no-appstream \
      --runtime-file "$tools/runtime-20251108-x86_64" "$appdir" "$root/publish/$name-x86_64.AppImage"
    rm -rf "$build"
  }
  (cd "$root/ui" && npm ci --ignore-scripts && npm run build)
  version_args=()
  if [[ -n "${MELVOR_VERSION:-}" ]]; then
    version_args=("-p:Version=${MELVOR_VERSION#[vV]}")
  fi
  dotnet publish "$root/src/Melvor.App" -c Release -o "$root/publish" ${version_args[@]+"${version_args[@]}"}
  if [[ "${MELVOR_SKIP_LINUX:-}" != "1" ]]; then
    publish_linux
  fi
  ls -la "$root/publish"
)
_melvor_status=$?
unset _melvor_root
# `return` when sourced, `exit` when executed.
return "$_melvor_status" 2>/dev/null || exit "$_melvor_status"
