#!/usr/bin/env bash
#
# OmniKey AI - macOS Installation Script
#
# Safe to re-run. Each step installs what is missing, updates what is older,
# and leaves anything current (or newer) untouched:
#   1. Node.js >= 22 and npm (Homebrew if present, otherwise official Node.js
#      binaries verified with SHA-256 and installed under ~/.omnikey/node).
#   2. omnikey-cli (npm for fresh installs; existing Homebrew/npm installs are
#      updated in place by their owning package manager).
#   3. Onboarding - only on a fresh install with no existing configuration.
#   4. Daemon - re-registered via 'omnikey daemon' after a CLI/runtime
#      update, started if stopped, otherwise left running. The configured
#      OMNIKEY_PORT is always kept.
#   5. Desktop app - the downloaded payload is verified, compared with the
#      installed version (never downgraded), staged, and swapped into
#      /Applications (or the existing ~/Applications copy) with rollback.
#
# Existing ~/.omnikey/config.json is validated before anything is changed and
# is never overwritten. Only one installer runs at a time (~/.omnikey/install.lock).
#
# Usage (one-liner):
#   curl -fsSL https://getomnikey.com/install.sh | bash
#
# Overrides: OMNIKEY_MACOS_URL (app .dmg URL), OMNIKEY_NODE_DIST_URL (Node.js
# distribution mirror), OMNIKEY_APP_INSTALL_DIR (preferred app folder, default
# /Applications; an existing ~/Applications/OmniKeyAI.app is updated in place).
#
set -euo pipefail

# ---------- Configuration ----------
MACOS_DOWNLOAD_URL="${OMNIKEY_MACOS_URL:-https://getomnikey.com/macos/download}"
NODE_DIST_URL="${OMNIKEY_NODE_DIST_URL:-https://nodejs.org/dist}"
NODE_BOOTSTRAP_LINE="latest-v24.x"
NODE_MIN_MAJOR=22
NPM_PACKAGE="omnikey-cli"
BREW_FORMULA="omnikey-cli"

APP_NAME="OmniKeyAI.app"
APP_BUNDLE_ID="com.omnikeyai"
APP_TEAM_ID="VVJ24MPJZ6"
APP_INSTALL_DIR="${OMNIKEY_APP_INSTALL_DIR:-/Applications}"
APP_PATH="${APP_INSTALL_DIR}/${APP_NAME}"

DAEMON_LABEL="com.omnikey.daemon"
CONFIG_DIR="${HOME}/.omnikey"
CONFIG_PATH="${CONFIG_DIR}/config.json"
NODE_HOME="${CONFIG_DIR}/node"
LOG_DIR="${CONFIG_DIR}/logs"
INSTALL_LOG="${LOG_DIR}/installer.log"
LOCK_DIR="${CONFIG_DIR}/install.lock"
# Present from just before a CLI/runtime change until the daemon is healthy
# again, so an interrupted run re-registers the service on the next run.
DAEMON_PENDING="${CONFIG_DIR}/install-daemon-pending"

HEALTH_TIMEOUT_SECONDS=45
APP_QUIT_TIMEOUT_SECONDS=20

# Set while running; consulted by later steps.
RUNTIME_UPDATED=0
CLI_UPDATED=0
BREW_STALE=""
PORT=7071
FRESH=0
# Paths this run created and therefore owns; cleanup touches nothing else.
LOCK_HELD=0
WORK_DIR=""
DMG_MOUNT=""
STAGE_DIR=""
CONFIG_BACKUP=""

# ---------- Pretty output ----------
if [[ -t 1 ]] && tput sgr0 >/dev/null 2>&1; then
  BOLD=$(tput bold); GREEN=$(tput setaf 2); YELLOW=$(tput setaf 3)
  RED=$(tput setaf 1); CYAN=$(tput setaf 6); RESET=$(tput sgr0)
else
  BOLD=""; GREEN=""; YELLOW=""; RED=""; CYAN=""; RESET=""
fi
info() { echo "${CYAN}${BOLD}==>${RESET} ${BOLD}$*${RESET}"; }
ok()   { echo "${GREEN}✔${RESET} $*"; }
warn() { echo "${YELLOW}⚠${RESET} $*" >&2; }
fail() { echo "${RED}✘ $*${RESET}" >&2; exit 1; }

trap 'fail "Installation failed on line $LINENO."' ERR
trap cleanup EXIT

have() { command -v "$1" >/dev/null 2>&1; }

# ---------- Helpers ----------

# 1 to 4 numeric parts, optional leading "v", "-prerelease" and "+build".
valid_ver() { [[ "$1" =~ ^v?[0-9]+(\.[0-9]+){0,3}(-[0-9A-Za-z.-]+)?(\+[0-9A-Za-z.-]+)?$ ]]; }

# Compares dot-separated identifiers: numeric ones numerically (and below
# alphanumeric ones), others lexically; a missing part sorts first.
# Prints -1, 0 or 1.
ids_cmp() {
  local IFS=. i x y
  # shellcheck disable=SC2206
  local -a pa=($1) pb=($2)
  for ((i = 0; i < ${#pa[@]} || i < ${#pb[@]}; i++)); do
    x="${pa[$i]:-}"; y="${pb[$i]:-}"
    if [[ -z "$x" || -z "$y" ]]; then [[ -z "$x" ]] && echo -1 || echo 1; return; fi
    if [[ "$x" =~ ^[0-9]+$ && "$y" =~ ^[0-9]+$ ]]; then
      if ((10#$x != 10#$y)); then ((10#$x < 10#$y)) && echo -1 || echo 1; return; fi
    elif [[ "$x" != "$y" ]]; then
      if [[ "$x" =~ ^[0-9]+$ ]]; then echo -1
      elif [[ "$y" =~ ^[0-9]+$ ]]; then echo 1
      elif [[ "$x" < "$y" ]]; then echo -1
      else echo 1; fi
      return
    fi
  done
  echo 0
}

# ver_cmp A B (both valid_ver) -> -1, 0 or 1. Missing numeric parts are 0;
# a release sorts after its prereleases (1.2.3-beta < 1.2.3); build ignored.
ver_cmp() {
  local a="${1#v}" b="${2#v}" na nb pre_a="" pre_b="" r
  a="${a%%+*}"; b="${b%%+*}"
  na="${a%%-*}"; nb="${b%%-*}"
  [[ "$a" == *-* ]] && pre_a="${a#*-}"
  [[ "$b" == *-* ]] && pre_b="${b#*-}"
  while [[ "${na//[^.]/}" != ... ]]; do na="$na.0"; done
  while [[ "${nb//[^.]/}" != ... ]]; do nb="$nb.0"; done
  r="$(ids_cmp "$na" "$nb")"
  if [[ "$r" != 0 || "$pre_a" == "$pre_b" ]]; then echo "$r"; return; fi
  if [[ -z "$pre_a" ]]; then echo 1; elif [[ -z "$pre_b" ]]; then echo -1; else ids_cmp "$pre_a" "$pre_b"; fi
}

# Bounded download with retries; fails clearly.
download() {
  local url="$1" out="$2"
  curl -fsSL --retry 3 --retry-delay 2 --connect-timeout 15 --max-time 900 \
    -o "$out" "$url" || fail "Download failed: $url"
}

# Nearest existing ancestor of a path is writable by the current user.
writable() {
  local p="$1"
  while [[ ! -e "$p" ]]; do p="$(dirname "$p")"; done
  [[ -w "$p" ]]
}

realpath_of() { node -e 'process.stdout.write(require("fs").realpathSync(process.argv[1]))' "$1"; }

# Put a directory first on PATH (exactly once) so the runtime it holds wins.
prepend_path() {
  local p=":${PATH}:"
  while [[ "$p" == *":$1:"* ]]; do p="${p/":$1:"/:}"; done
  p="${p#:}"; p="${p%:}"
  PATH="$1${p:+:$p}"; export PATH
}

# Detach the disk image; DMG_MOUNT stays set unless detaching succeeded.
detach_dmg() {
  [[ -n "$DMG_MOUNT" ]] || return 0
  hdiutil detach -quiet "$DMG_MOUNT" >/dev/null 2>&1 \
    || hdiutil detach -quiet -force "$DMG_MOUNT" >/dev/null 2>&1 || return 1
  DMG_MOUNT=""
}

# Every step is attempted even if an earlier one fails (no errexit exit), so
# config restore, app rollback and lock release always run.
cleanup() {
  restore_config
  if [[ -n "$WORK_DIR" ]]; then
    if detach_dmg; then
      rm -rf "$WORK_DIR" || warn "Could not remove ${WORK_DIR}; delete it manually."
    else
      warn "Could not detach ${DMG_MOUNT}; left ${WORK_DIR} in place (eject it, then delete the folder)."
    fi
  fi
  if [[ -n "$STAGE_DIR" ]]; then
    # Put the previous app back if a swap was interrupted.
    if [[ -e "$STAGE_DIR/previous.app" && ! -e "$APP_PATH" ]]; then
      mv "$STAGE_DIR/previous.app" "$APP_PATH" && warn "Restored the previous ${APP_NAME}."
    fi
    if [[ -e "$STAGE_DIR/previous.app" ]]; then
      warn "Kept the previous app at ${STAGE_DIR}/previous.app."
    else
      rm -rf "$STAGE_DIR" || warn "Could not remove ${STAGE_DIR}; delete it manually."
    fi
  fi
  if [[ $LOCK_HELD -eq 1 ]]; then
    rm -rf "$LOCK_DIR" || warn "Could not remove ${LOCK_DIR}; delete it before the next run."
  fi
  return 0
}

acquire_lock() {
  mkdir -p "$CONFIG_DIR" || fail "Cannot create ${CONFIG_DIR}."
  mkdir "$LOCK_DIR" 2>/dev/null \
    || fail "Another OmniKey installer is running (${LOCK_DIR} exists). If none is, remove that folder and re-run."
  LOCK_HELD=1
}

mark_daemon_pending() { : >"$DAEMON_PENDING" || fail "Cannot write ${DAEMON_PENDING}."; }

# ---------- 1. Node.js >= 22 and npm ----------
node_ok() {
  have node && have npm || return 1
  npm -v >/dev/null 2>&1 || return 1
  local v
  v="$(node -v 2>/dev/null)" || return 1
  valid_ver "$v" && [[ "$(ver_cmp "$v" "${NODE_MIN_MAJOR}")" -ge 0 ]]
}

bootstrap_node() {
  local arch tarball sha dir
  case "$(uname -m)" in
    arm64) arch=arm64 ;;
    x86_64) arch=x64 ;;
    *) fail "Unsupported CPU architecture: $(uname -m)" ;;
  esac
  info "Installing Node.js (${NODE_BOOTSTRAP_LINE}, ${arch}) into ${NODE_HOME}..."
  WORK_DIR="${WORK_DIR:-$(mktemp -d "${TMPDIR:-/tmp}/omnikey-install.XXXXXX")}"
  download "${NODE_DIST_URL}/${NODE_BOOTSTRAP_LINE}/SHASUMS256.txt" "$WORK_DIR/SHASUMS256.txt"
  tarball="$(awk -v a="$arch" '$2 ~ ("^node-v[0-9.]+-darwin-" a "\\.tar\\.gz$") {print $2; exit}' "$WORK_DIR/SHASUMS256.txt")"
  sha="$(awk -v f="$tarball" '$2 == f {print $1; exit}' "$WORK_DIR/SHASUMS256.txt")"
  [[ -n "$tarball" && -n "$sha" ]] || fail "Could not find a darwin-${arch} Node.js build in ${NODE_DIST_URL}/${NODE_BOOTSTRAP_LINE}/SHASUMS256.txt"
  download "${NODE_DIST_URL}/${NODE_BOOTSTRAP_LINE}/${tarball}" "$WORK_DIR/$tarball"
  [[ "$(shasum -a 256 "$WORK_DIR/$tarball" | awk '{print $1}')" == "$sha" ]] \
    || fail "SHA-256 mismatch for ${tarball}; refusing to install it."

  dir="${NODE_HOME}/${tarball%.tar.gz}"
  mkdir -p "$NODE_HOME" || fail "Cannot create ${NODE_HOME}."
  rm -rf "$dir.tmp" && mkdir -p "$dir.tmp"
  tar -xzf "$WORK_DIR/$tarball" -C "$dir.tmp" --strip-components 1 || fail "Failed to extract ${tarball}."
  [[ -x "$dir.tmp/bin/node" ]] || fail "Extracted Node.js has no bin/node."
  rm -rf "$dir" && mv "$dir.tmp" "$dir"
  ln -sfn "$dir" "${NODE_HOME}/current"
  prepend_path "${NODE_HOME}/current/bin"
  hash -r

  # Persist PATH for new shells (once, idempotent).
  local rc line="export PATH=\"\$HOME/.omnikey/node/current/bin:\$PATH\" # Added by OmniKey installer"
  case "${SHELL:-}" in
    */zsh) rc="${HOME}/.zprofile" ;;
    */bash) rc="${HOME}/.bash_profile" ;;
    *) rc="${HOME}/.profile" ;;
  esac
  if ! grep -qsF "# Added by OmniKey installer" "$rc"; then
    printf '\n%s\n' "$line" >>"$rc" || warn "Could not update ${rc}; add ${NODE_HOME}/current/bin to your PATH."
  fi
}

ensure_node() {
  # A previous user-scope bootstrap may not be on this shell's PATH yet, or
  # may come after an older Node.js; use it unless a suitable one is first.
  if [[ -x "${NODE_HOME}/current/bin/node" ]] && ! node_ok; then
    prepend_path "${NODE_HOME}/current/bin"
  fi

  if node_ok; then
    ok "Node.js $(node -v) and npm $(npm -v 2>/dev/null) found."
    return 0
  fi

  local before
  before="$(command -v node || true) $(node -v 2>/dev/null || true)"
  if have node; then
    info "Node.js $(node -v 2>/dev/null || echo '(unknown)') is older than ${NODE_MIN_MAJOR} or npm is missing — updating."
  else
    info "Node.js not found — installing."
  fi

  mark_daemon_pending
  if have brew; then
    if brew list --versions node >/dev/null 2>&1; then
      brew upgrade node || fail "brew upgrade node failed."
    else
      brew install node || fail "brew install node failed."
    fi
    prepend_path "$(brew --prefix)/bin"
    hash -r
  else
    bootstrap_node
  fi

  node_ok || fail "Node.js >= ${NODE_MIN_MAJOR} with npm is still not on PATH (found: $(command -v node || echo none)). Remove the older Node.js from PATH and re-run."
  [[ "$(command -v node) $(node -v)" != "$before" ]] && RUNTIME_UPDATED=1
  ok "Node.js $(node -v) and npm $(npm -v) ready."
}

# ---------- 2. omnikey-cli ----------
cli_version() { omnikey --version 2>/dev/null | head -n 1 | tr -d '[:space:]'; }

npm_install_cli() {
  local prefix="$1" version="$2"
  local -a cmd=(npm install -g --prefix "$prefix" --no-fund --no-audit "${NPM_PACKAGE}@${version}")
  if writable "$prefix/lib/node_modules" && writable "$prefix/bin"; then
    "${cmd[@]}" || fail "npm install of ${NPM_PACKAGE}@${version} failed."
  else
    warn "npm global prefix ${prefix} is not writable by $(id -un) — using sudo."
    sudo env "PATH=${PATH}" "${cmd[@]}" || fail "sudo npm install of ${NPM_PACKAGE}@${version} failed (permission denied?)."
  fi
  # Only add the prefix when missing: moving it first could shadow the
  # selected Node.js with an older one in the same folder.
  case ":${PATH}:" in *":$prefix/bin:"*) ;; *) PATH="$prefix/bin:${PATH}"; export PATH ;; esac
  hash -r
}

install_cli() {
  local current="" latest="" owner="none" real prefix brew_bin="" new
  if have omnikey; then
    current="$(cli_version || true)"
    real="$(realpath_of "$(command -v omnikey)")"
    case "$real" in
      */Cellar/"${BREW_FORMULA}"/*)
        owner=brew; brew_bin="${real%%/Cellar/*}/bin/brew" ;;
      */lib/node_modules/"${NPM_PACKAGE}"/*)
        owner=npm; prefix="${real%%/lib/node_modules/*}" ;;
      *) owner=unknown ;;
    esac
  fi

  latest="$(npm view "${NPM_PACKAGE}" version --fetch-timeout=30000 --fetch-retries=2 2>/dev/null | tail -n 1 | tr -d '[:space:]' || true)"
  [[ -n "$latest" ]] || fail "Could not look up the latest ${NPM_PACKAGE} version from npm. Check your network and re-run; the CLI was not changed."
  valid_ver "$latest" || fail "npm returned an invalid ${NPM_PACKAGE} version '${latest}'."
  valid_ver "$current" || current=""

  if [[ "$owner" != none && -n "$current" && "$(ver_cmp "$current" "$latest")" -ge 0 ]]; then
    ok "omnikey-cli ${current} is up to date (latest ${latest})."
    return 0
  fi

  [[ "$owner" == unknown ]] || mark_daemon_pending
  case "$owner" in
    none)
      info "Installing ${NPM_PACKAGE}@${latest} via npm..."
      npm_install_cli "$(npm prefix -g)" "$latest" ;;
    npm)
      info "Updating ${NPM_PACKAGE} ${current:-(broken)} → ${latest} via npm (${prefix})..."
      npm_install_cli "$prefix" "$latest" ;;
    brew)
      [[ -x "$brew_bin" ]] || brew_bin="$(command -v brew || true)"
      [[ -n "$brew_bin" ]] || fail "omnikey-cli is installed by Homebrew but brew was not found."
      info "Updating ${BREW_FORMULA} ${current:-(broken)} via Homebrew..."
      "$brew_bin" upgrade "${BREW_FORMULA}" || fail "brew upgrade ${BREW_FORMULA} failed; the existing CLI was left in place."
      hash -r ;;
    unknown)
      fail "omnikey ${current:-(unknown version)} at $(command -v omnikey) was not installed by npm or Homebrew, so it cannot be updated to ${latest} safely. Remove it and re-run." ;;
  esac

  have omnikey || fail "Installed ${NPM_PACKAGE}, but 'omnikey' is not on PATH."
  new="$(cli_version || true)"
  valid_ver "$new" || fail "'omnikey --version' failed after install ($(command -v omnikey))."
  [[ "$new" != "$current" ]] && CLI_UPDATED=1
  if [[ "$(ver_cmp "$new" "$latest")" -lt 0 ]]; then
    [[ "$owner" == brew ]] || fail "Installed ${NPM_PACKAGE} ${latest}, but $(command -v omnikey) still reports ${new}. Another copy is earlier on PATH."
    # Reported (after daemon reconciliation) by main.
    BREW_STALE="Homebrew's ${BREW_FORMULA} is ${new} but the latest release is ${latest}. To switch to npm: brew uninstall ${BREW_FORMULA} && npm install -g ${NPM_PACKAGE}, then re-run this installer."
    return 0
  fi
  ok "omnikey-cli ${new} ready: $(command -v omnikey)"
}

# ---------- 3. Onboarding (fresh installs only) ----------
# Validates existing configuration before anything is changed. Prints
# "fresh" or "existing"; sets nothing (runs in a subshell).
# Uses JavaScript for Automation so it works before Node.js is installed.
read_config_port() {
  osascript -l JavaScript - "$CONFIG_PATH" <<'EOF'
function run(argv) {
  ObjC.import('Foundation');
  var s = $.NSString.stringWithContentsOfFileEncodingError(argv[0], $.NSUTF8StringEncoding, null);
  if (s.isNil()) return 'ERR it cannot be read';
  var c;
  try { c = JSON.parse(s.js); } catch (e) { return 'ERR it is not valid JSON'; }
  if (c === null || typeof c !== 'object' || Array.isArray(c)) return 'ERR it is not a JSON object';
  var p = c.OMNIKEY_PORT;
  return 'PORT ' + (p === undefined || p === null || p === '' ? '' : String(p));
}
EOF
}

# Sets FRESH and PORT. Fails before any change on invalid or legacy-only state.
preflight_config() {
  local out
  FRESH=0
  if [[ ! -e "$CONFIG_PATH" ]]; then
    if [[ -e "${CONFIG_DIR}/.env" ]] || compgen -G "${CONFIG_DIR}/*.sqlite" >/dev/null; then
      fail "Found existing OmniKey data in ${CONFIG_DIR} (.env or database) but no config.json. Back up ${CONFIG_DIR}, run 'omnikey onboard' to create config.json (your database is kept), then re-run this installer."
    fi
    FRESH=1
    return 0
  fi
  # Foundation can remove a BOM that the CLI's JSON.parse rejects. Refuse it
  # before any package/service change rather than risk resetting settings.
  local signature
  signature="$(od -An -tx1 -N3 "$CONFIG_PATH" | tr -d '[:space:]')" || fail "Cannot read ${CONFIG_PATH}."
  case "$signature" in
    efbbbf*|fffe*|feff*) fail "${CONFIG_PATH} has a byte-order mark. Save it as UTF-8 without BOM, then re-run; nothing was changed." ;;
  esac
  out="$(read_config_port 2>/dev/null || echo 'ERR it cannot be read')"
  case "$out" in
    "PORT "*) PORT="${out#PORT }" ;;
    *) fail "${CONFIG_PATH} is invalid: ${out#ERR }. Fix or restore it, then re-run; nothing was changed." ;;
  esac
  PORT="${PORT:-7071}"
  # Check the digit count before arithmetic so huge values cannot wrap around.
  if ! [[ "$PORT" =~ ^0*([1-9][0-9]{0,4})$ ]] || ((BASH_REMATCH[1] > 65535)); then
    fail "Invalid OMNIKEY_PORT '${PORT}' in ${CONFIG_PATH}. Fix it, then re-run; nothing was changed."
  fi
  PORT="${BASH_REMATCH[1]}"
}

run_onboard() {
  info "Starting onboarding — you'll be prompted for your provider key."
  if [[ -t 0 ]]; then
    omnikey onboard || fail "Onboarding failed. Run 'omnikey onboard', then re-run this installer."
  elif (: </dev/tty) 2>/dev/null; then
    omnikey onboard </dev/tty || fail "Onboarding failed. Run 'omnikey onboard', then re-run this installer."
  else
    fail "No interactive terminal for onboarding. Run 'omnikey onboard' in a terminal, then re-run this installer."
  fi
  [[ -e "$CONFIG_PATH" ]] || fail "Onboarding did not create ${CONFIG_PATH}. Run 'omnikey onboard', then re-run this installer."
  preflight_config
  ok "Onboarding complete."
}

# ---------- 4. Daemon ----------

# The launchd job's process is the one listening on the port, so a /health
# answer there comes from OmniKey's service and not another program.
job_owns_port() {
  local pid
  pid="$(launchctl list "$DAEMON_LABEL" 2>/dev/null | sed -n 's/^[[:space:]]*"PID" = \([0-9][0-9]*\);$/\1/p')"
  [[ -n "$pid" && -n "$(lsof -nP -a -p "$pid" -iTCP:"$1" -sTCP:LISTEN -t 2>/dev/null)" ]]
}

# health_state PORT [MAX_SECONDS] prints ok (OmniKey /health answered), free
# (nothing listening) or other.
health_state() {
  local body rc=0 max=3 connect=2
  [[ -n "${2:-}" ]] && ((max > $2)) && max="$2"
  ((connect > max)) && connect="$max"
  body="$(curl -sS --connect-timeout "$connect" --max-time "$max" "http://127.0.0.1:$1/health" 2>/dev/null)" || rc=$?
  if [[ $rc -eq 0 ]] && printf '%s' "$body" | grep -q '"status"[[:space:]]*:[[:space:]]*"ok"'; then
    echo ok
  elif [[ $rc -eq 7 ]]; then
    echo free
  else
    echo other
  fi
}

# Elapsed-time deadline; each probe is capped to the time that is left.
wait_healthy() {
  local port="$1" deadline left
  deadline=$(($(date +%s) + HEALTH_TIMEOUT_SECONDS))
  while left=$((deadline - $(date +%s))); ((left > 0)); do
    if job_owns_port "$port" && [[ "$(health_state "$port" "$left")" == ok ]]; then return 0; fi
    (($(date +%s) < deadline)) || break
    sleep 1
  done
  return 1
}

# 'omnikey daemon' rewrites config.json (port as a number, TERMINAL_PLATFORM).
# Keep a byte-exact copy (mode included) so restore_config can undo that.
backup_config() {
  CONFIG_BACKUP="$(mktemp -d "${CONFIG_DIR}/.config-backup.XXXXXX")" || fail "Cannot back up ${CONFIG_PATH}."
  if ! cp -Pp "$CONFIG_PATH" "$CONFIG_BACKUP/config.json"; then
    rmdir "$CONFIG_BACKUP" 2>/dev/null || true
    CONFIG_BACKUP=""
    fail "Cannot back up ${CONFIG_PATH}; nothing was changed."
  fi
}

# Puts the original config.json back when it is unchanged or holds exactly
# the CLI's rewrite of it. Any other content is a concurrent edit: it is kept
# and the original is left in the backup folder. Never fails.
restore_config() {
  [[ -n "$CONFIG_BACKUP" ]] || return 0
  local backup="$CONFIG_BACKUP/config.json" verdict
  CONFIG_BACKUP=""
  verdict="$(node -e '
const fs = require("fs");
const [orig, cur, port] = process.argv.slice(1);
const o = fs.readFileSync(orig, "utf8");
let c;
try { c = fs.readFileSync(cur, "utf8"); } catch (e) { if (e.code !== "ENOENT") throw e; c = o; }
const cfg = JSON.parse(o);
cfg.OMNIKEY_PORT = Number(port);
cfg.TERMINAL_PLATFORM = "macos";
process.stdout.write(c === o || c === JSON.stringify(cfg, null, 2) ? "restore" : "keep");
' "$backup" "$CONFIG_PATH" "$PORT" 2>/dev/null)" || verdict=keep
  if [[ "$verdict" == restore ]] && mv -f "$backup" "$CONFIG_PATH"; then
    rmdir "${backup%/*}" 2>/dev/null || true
  elif [[ "$verdict" == restore ]]; then
    warn "Could not restore ${CONFIG_PATH}; your original copy is ${backup}."
  else
    warn "${CONFIG_PATH} was changed by something else during setup; kept it. Your previous copy is ${backup}."
  fi
}

manage_daemon() {
  local port="$PORT" state
  state="$(health_state "$port")"
  mkdir -p "$LOG_DIR"

  if [[ "$state" == other ]]; then
    fail "Port ${port} is in use by another program. Free it or change the port (omnikey set OMNIKEY_PORT <port>), then re-run."
  fi
  if [[ "$state" == ok ]] && ! job_owns_port "$port"; then
    fail "An OmniKey backend not managed by launchd (${DAEMON_LABEL}) is answering on port ${port}. Stop it, then re-run."
  fi

  if [[ $CLI_UPDATED -eq 0 && $RUNTIME_UPDATED -eq 0 && ! -e "$DAEMON_PENDING" && "$state" == ok ]]; then
    ok "Daemon already running on port ${port}."
    return 0
  fi

  # 'omnikey daemon' rewrites and reloads only its own launchd job, so it
  # restarts the service without the port-wide kill done by restart-daemon.
  info "Running 'omnikey daemon --port ${port}'..."
  echo "--- $(date) omnikey daemon --port ${port}" >>"$INSTALL_LOG"
  backup_config
  if ! omnikey daemon --port "$port" >>"$INSTALL_LOG" 2>&1; then
    restore_config
    fail "'omnikey daemon' failed. See ${INSTALL_LOG}"
  fi
  restore_config
  wait_healthy "$port" \
    || fail "Daemon did not become healthy on port ${port} within ${HEALTH_TIMEOUT_SECONDS}s. See ${INSTALL_LOG} and ${CONFIG_DIR}/daemon-error.log"
  rm -f "$DAEMON_PENDING" || warn "Could not remove ${DAEMON_PENDING}; the next run will re-register the daemon."
  ok "Daemon running on port ${port} (launchd: ${DAEMON_LABEL})."
}

# ---------- 5. macOS app ----------
plist_value() { plutil -extract "$2" raw -o - "$1/Contents/Info.plist" 2>/dev/null; }

# Prints "<short version>.<build>" style key for comparison, e.g. 1.9.33 95.
app_version() { echo "$(plist_value "$1" CFBundleShortVersionString) $(plist_value "$1" CFBundleVersion)"; }

app_ver_cmp() {
  local a b r
  read -r a b <<<"$1"
  local c d
  read -r c d <<<"$2"
  r="$(ver_cmp "$a" "$c")"
  [[ "$r" == 0 ]] && r="$(ver_cmp "${b:-0}" "${d:-0}")"
  echo "$r"
}

# Valid app version: "<short> <build>" with both parts valid_ver.
valid_app_ver() {
  local a b
  read -r a b <<<"$1"
  valid_ver "${a:-x}" && valid_ver "${b:-x}"
}

# Signature is valid and from the OmniKey team.
verify_signature() {
  local team
  codesign --verify --deep --strict "$1" >/dev/null 2>&1 || return 1
  team="$(codesign -dv "$1" 2>&1 | sed -n 's/^TeamIdentifier=//p')"
  [[ "$team" == "$APP_TEAM_ID" ]] || { warn "Signed by unexpected team: ${team:-none}"; return 1; }
}

# PIDs running the executable of the installed copy at APP_PATH (exact path).
installed_app_pids() {
  local exe pid comm
  exe="${APP_PATH}/Contents/MacOS/$(plist_value "$APP_PATH" CFBundleExecutable)"
  ps -axo pid=,comm= | while read -r pid comm; do
    [[ "$comm" == "$exe" ]] && echo "$pid"
  done
  return 0
}

quit_app() {
  local i escaped
  escaped="${APP_PATH//\\/\\\\}"
  escaped="${escaped//\"/\\\"}"
  # Address the installed bundle by path so another copy is left alone.
  osascript -e "tell application \"${escaped}\" to quit" >/dev/null 2>&1 || true
  for ((i = 0; i < APP_QUIT_TIMEOUT_SECONDS; i++)); do
    [[ -z "$(installed_app_pids)" ]] && return 0
    sleep 1
  done
  return 1
}

install_app() {
  local installed="" payload src dmg was_running=0 min_os os_ver stage leftover
  # Update an existing ~/Applications copy in place when none is in the
  # preferred folder.
  if [[ -z "${OMNIKEY_APP_INSTALL_DIR:-}" && ! -e "$APP_PATH" && -e "${HOME}/Applications/${APP_NAME}" ]]; then
    APP_INSTALL_DIR="${HOME}/Applications"
    APP_PATH="${APP_INSTALL_DIR}/${APP_NAME}"
  fi
  for leftover in "$APP_INSTALL_DIR"/.OmniKeyAI.install.*; do
    [[ -e "$leftover" ]] && warn "Found ${leftover} from an interrupted install; it was left untouched (it may hold your previous app)."
  done
  if [[ -e "$APP_PATH" ]]; then
    [[ "$(plist_value "$APP_PATH" CFBundleIdentifier)" == "$APP_BUNDLE_ID" ]] \
      || fail "${APP_PATH} exists but is not ${APP_BUNDLE_ID}; refusing to replace it."
    installed="$(app_version "$APP_PATH")"
    valid_app_ver "$installed" || fail "Cannot read the version of ${APP_PATH} ('${installed}'); refusing to replace it."
  fi

  WORK_DIR="${WORK_DIR:-$(mktemp -d "${TMPDIR:-/tmp}/omnikey-install.XXXXXX")}"
  dmg="$WORK_DIR/OmniKeyAI.dmg"
  info "Downloading the macOS app from: $MACOS_DOWNLOAD_URL"
  download "$MACOS_DOWNLOAD_URL" "$dmg"

  mkdir -p "$WORK_DIR/mnt"
  hdiutil attach -nobrowse -readonly -noautoopen -mountpoint "$WORK_DIR/mnt" "$dmg" >/dev/null 2>&1 \
    || fail "The downloaded file is not a valid OmniKey disk image."
  DMG_MOUNT="$WORK_DIR/mnt"
  src="$DMG_MOUNT/$APP_NAME"

  [[ -f "$src/Contents/Info.plist" ]] || fail "The disk image does not contain ${APP_NAME}."
  [[ "$(plist_value "$src" CFBundleIdentifier)" == "$APP_BUNDLE_ID" ]] || fail "Downloaded app has an unexpected bundle identifier."
  verify_signature "$src" || fail "Downloaded app failed code-signature verification."
  payload="$(app_version "$src")"
  valid_app_ver "$payload" || fail "Downloaded app has an invalid version ('${payload}')."
  min_os="$(plist_value "$src" LSMinimumSystemVersion || true)"
  os_ver="$(sw_vers -productVersion)"
  if [[ -n "$min_os" ]]; then
    if ! valid_ver "$min_os" || ! valid_ver "$os_ver"; then
      fail "Cannot compare macOS ${os_ver} with the app's minimum ${min_os}."
    fi
    [[ "$(ver_cmp "$os_ver" "$min_os")" -ge 0 ]] || fail "OmniKey ${payload% *} requires macOS ${min_os} or later (this Mac runs ${os_ver})."
  fi

  if [[ -n "$installed" && "$(app_ver_cmp "$payload" "$installed")" -le 0 ]]; then
    ok "OmniKey app ${installed% *} is up to date (download is ${payload% *})."
    return 0
  fi

  [[ -w "$APP_INSTALL_DIR" ]] || fail "Cannot write to ${APP_INSTALL_DIR}. Ask an administrator, or open ${MACOS_DOWNLOAD_URL} and drag OmniKeyAI into Applications."

  info "Installing OmniKey app ${payload% *}${installed:+ (replacing ${installed% *})}..."
  STAGE_DIR="$(mktemp -d "${APP_INSTALL_DIR}/.OmniKeyAI.install.XXXXXX")" || fail "Cannot stage the app in ${APP_INSTALL_DIR}."
  stage="$STAGE_DIR/$APP_NAME"
  ditto "$src" "$stage" || fail "Failed to copy ${APP_NAME} into ${APP_INSTALL_DIR}."
  [[ "$(app_version "$stage")" == "$payload" ]] || fail "Staged app does not match the downloaded version."
  verify_signature "$stage" || fail "Staged app failed code-signature verification."
  detach_dmg || warn "Could not detach ${DMG_MOUNT}; will retry at exit."

  if [[ -n "$installed" && -n "$(installed_app_pids)" ]]; then
    was_running=1
    info "Quitting the running OmniKey app (${APP_PATH})..."
    quit_app || fail "OmniKey did not quit within ${APP_QUIT_TIMEOUT_SECONDS}s. Quit it and re-run; the installed app was not changed."
  fi

  # Re-check at the swap: never retire an app that changed during this run.
  if [[ -e "$APP_PATH" ]] && { [[ -z "$installed" ]] \
    || [[ "$(plist_value "$APP_PATH" CFBundleIdentifier)" != "$APP_BUNDLE_ID" ]] \
    || [[ "$(app_version "$APP_PATH")" != "$installed" ]]; }; then
    warn "${APP_PATH} changed while the installer ran; it was left in place."
    if [[ $was_running -eq 1 ]]; then open "$APP_PATH" || true; fi
    return 0
  fi
  if [[ -e "$APP_PATH" ]]; then
    mv "$APP_PATH" "$STAGE_DIR/previous.app" || fail "Could not move the existing app aside."
  fi
  if ! mv "$stage" "$APP_PATH" || [[ "$(app_version "$APP_PATH")" != "$payload" ]]; then
    rm -rf "$APP_PATH" # only ever our new copy; cleanup restores previous.app
    fail "Failed to install the new app; the previous version was kept."
  fi
  rm -rf "$STAGE_DIR/previous.app"
  ok "OmniKey app ${payload% *} installed: ${APP_PATH}"

  if [[ -z "$installed" || $was_running -eq 1 ]]; then
    open "$APP_PATH" || warn "Could not open ${APP_PATH}; open it from Applications."
  fi
}

# ---------- Main ----------
main() {
  echo
  echo "${BOLD}╔══════════════════════════════════════════╗${RESET}"
  echo "${BOLD}║         OmniKey AI Installer             ║${RESET}"
  echo "${BOLD}╚══════════════════════════════════════════╝${RESET}"
  echo

  [[ "$(uname -s)" == Darwin ]] || fail "This installer supports macOS only. On Windows use install.ps1."
  [[ "$(id -u)" -ne 0 ]] || fail "Do not run this installer as root or with sudo."

  acquire_lock
  # Validate before anything (e.g. the daemon) can touch config.json.
  preflight_config

  ensure_node
  install_cli
  if [[ -n "$BREW_STALE" ]]; then
    # Keep the service on whatever CLI/runtime is now installed, then stop.
    [[ $FRESH -eq 0 && ($CLI_UPDATED -eq 1 || $RUNTIME_UPDATED -eq 1) ]] && manage_daemon
    fail "$BREW_STALE"
  fi
  if [[ $FRESH -eq 1 ]]; then
    run_onboard
  else
    ok "Existing configuration found in ${CONFIG_DIR} — skipping onboarding."
  fi
  manage_daemon
  install_app

  echo
  ok "${BOLD}All done!${RESET}"
  echo "  • CLI:    $(command -v omnikey) ($(cli_version))"
  echo "  • Daemon: launchd ${DAEMON_LABEL} (installer log: ${INSTALL_LOG})"
  echo "  • App:    ${APP_PATH}"
  echo
}

main "$@"
