#!/usr/bin/env bash
# Checks the host against requirements.txt and installs what is missing (or too old). Needs sudo for system packages.
# Usage: bash scripts/install-requirements.sh [--check-only] [--with-tests] [--yes]
set -uo pipefail
CHECK_ONLY=0; WITH_TESTS=0; ASSUME_YES=0
for argument in "$@"; do case "$argument" in
  --check-only) CHECK_ONLY=1 ;; --with-tests) WITH_TESTS=1 ;; --yes) ASSUME_YES=1 ;;
  *) echo "Unknown option: $argument"; exit 2 ;; esac; done

MIN_DOTNET="10.0.100"; MIN_POSTGRES="18.0"; MIN_NODE="22.0"; MIN_PYTHON="3.10"
missing=0

version_at_least() { [ "$(printf '%s\n%s\n' "$2" "$1" | sort -V | head -n1)" = "$2" ]; }   # $1 >= $2
first_version() { grep -oE '[0-9]+(\.[0-9]+)+' | head -n1; }
confirm() { [ "$ASSUME_YES" = 1 ] && return 0; read -r -p "$1 [y/N] " reply; [[ "$reply" =~ ^[Yy]$ ]]; }
SUDO=""; [ "$(id -u)" != 0 ] && SUDO="sudo"
report() { printf '%-12s %-10s (need >= %-8s) %s\n' "$1" "${2:-none}" "$3" "$4"; }

check() {   # name, installed-version, minimum, installer-function
  if [ -n "$2" ] && version_at_least "$2" "$3"; then report "$1" "$2" "$3" "OK"; return 0; fi
  report "$1" "$2" "$3" "MISSING OR TOO OLD"; missing=1
  [ "$CHECK_ONLY" = 1 ] && return 1
  if confirm "Install/upgrade $1 now?"; then "$4" || echo "  -> installation of $1 failed; install it manually."; fi
}

install_dotnet() {
  local script; script="$(mktemp)"
  curl -fsSL https://dot.net/v1/dotnet-install.sh -o "$script" && bash "$script" --channel 10.0 --install-dir "$HOME/.dotnet" &&
    echo '  -> installed to ~/.dotnet; add to your shell profile:  export DOTNET_ROOT=$HOME/.dotnet PATH=$HOME/.dotnet:$PATH'
}
install_postgres() {
  if command -v apt-get >/dev/null; then
    $SUDO apt-get install -y curl ca-certificates postgresql-common &&
    $SUDO /usr/share/postgresql-common/pgdg/apt.postgresql.org.sh -y && $SUDO apt-get install -y postgresql-18
  elif command -v dnf >/dev/null; then
    $SUDO dnf install -y "https://download.postgresql.org/pub/repos/yum/reporpms/EL-$(rpm -E %rhel)-x86_64/pgdg-redhat-repo-latest.noarch.rpm" &&
    $SUDO dnf install -y postgresql18-server
  elif command -v brew >/dev/null; then brew install postgresql@18
  else echo "  -> no supported package manager (apt, dnf, brew) found."; return 1; fi
}
install_node() {
  if command -v apt-get >/dev/null; then curl -fsSL https://deb.nodesource.com/setup_22.x | $SUDO -E bash - && $SUDO apt-get install -y nodejs
  elif command -v dnf >/dev/null; then curl -fsSL https://rpm.nodesource.com/setup_22.x | $SUDO bash - && $SUDO dnf install -y nodejs
  elif command -v brew >/dev/null; then brew install node@22
  else echo "  -> no supported package manager found."; return 1; fi
}
install_python() {
  if command -v apt-get >/dev/null; then $SUDO apt-get install -y python3
  elif command -v dnf >/dev/null; then $SUDO dnf install -y python3
  elif command -v brew >/dev/null; then brew install python
  else return 1; fi
}

dotnet_version="$( (dotnet --version 2>/dev/null || "$HOME/.dotnet/dotnet" --version 2>/dev/null) | first_version)"
postgres_version="$( (postgres --version 2>/dev/null || psql --version 2>/dev/null || ls /usr/lib/postgresql 2>/dev/null | sort -V | tail -n1) | first_version)"
check ".NET SDK" "$dotnet_version" "$MIN_DOTNET" install_dotnet
check "PostgreSQL" "$postgres_version" "$MIN_POSTGRES" install_postgres
if [ "$WITH_TESTS" = 1 ]; then
  check "Node.js" "$(node --version 2>/dev/null | first_version)" "$MIN_NODE" install_node
  check "Python" "$(python3 --version 2>/dev/null | first_version)" "$MIN_PYTHON" install_python
  if [ "$CHECK_ONLY" = 0 ] && command -v npm >/dev/null; then
    ( cd "$(dirname "$0")/../tests/FreeSpace.Web.Client.Tests" && npm install && npx playwright install chromium ) || echo "  -> npm/Playwright setup failed."
  fi
fi

if [ "$missing" = 0 ]; then echo "All requirements are met."; else [ "$CHECK_ONLY" = 1 ] && { echo "Some requirements are missing (check-only: nothing installed)."; exit 1; }; echo "Re-run the script to confirm the installation."; fi
