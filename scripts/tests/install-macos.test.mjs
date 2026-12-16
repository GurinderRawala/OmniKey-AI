// Behavioral tests for scripts/install.sh. Every external effect (network,
// package managers, launchd, hdiutil, codesign, osascript, open, sudo) is a
// mock on PATH inside a throwaway sandbox; HOME and the app install dir point
// into the sandbox. Runs the script with macOS system Bash 3.2 (/bin/bash).
import assert from 'node:assert/strict';
import { spawnSync, execFileSync } from 'node:child_process';
import { createHash } from 'node:crypto';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { test, after } from 'node:test';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '../..');
const INSTALLER = path.join(root, 'scripts/install.sh');
const onMac = process.platform === 'darwin';
const NODE_TARBALL = 'node-v24.99.0-darwin-arm64.tar.gz';

const MOCK = String.raw`#!/bin/bash
# Shared mock dispatcher; behaviour is driven by files in $STATE.
log() { echo "$(basename "$0") $*" >>"$CALLS"; }
st() { [ -e "$STATE/$1" ]; }
val() { cat "$STATE/$1" 2>/dev/null; }
case "$(basename "$0")" in
  uname) [ "$1" = -m ] && echo arm64 || echo Darwin ;;
  sleep) echo $(( $(val clock) + \${1%.*} )) >"$STATE/clock" ;; # fake clock
  date) [ "$1" = +%s ] && { val clock; exit 0; }; exec /bin/date "$@" ;;
  lsof)
    port=""; for a in "$@"; do case "$a" in -iTCP:*) port="\${a#-iTCP:}" ;; esac; done
    st loaded && [ "$(val job_port || val healthy_port)" = "$port" ] && echo 4343
    exit 0 ;;
  open) log "$@" ;;
  sudo) log "$@"; exec "$@" ;;
  mv)
    case "$1" in */.OmniKeyAI.install.*/OmniKeyAI.app) st mv_fail && exit 1 ;; esac
    exec /bin/mv "$@" ;;
  launchctl)
    log "$@"
    [ "$1" = list ] && st loaded && printf '{\n\t"Label" = "%s";\n\t"PID" = 4343;\n};\n' "$2" ;;
  curl)
    out=""; url=""; prev=""; max=""
    for a in "$@"; do
      [ "$prev" = -o ] && out="$a"
      [ "$prev" = --max-time ] && max="$a"
      case "$a" in http://*|https://*) url="$a" ;; esac
      prev="$a"
    done
    case "$url" in
      */health)
        port="\${url#http://127.0.0.1:}"; port="\${port%/health}"
        if st loaded && st health_hang; then # accepts, never answers
          echo "health $max" >>"$CALLS"; echo $(( $(val clock) + max )) >"$STATE/clock"; exit 28
        fi
        [ "$(val port_other)" = "$port" ] && { echo '<html>nope</html>'; exit 0; }
        [ "$(val healthy_port)" = "$port" ] && { echo '{"status":"ok"}'; exit 0; }
        exit 7 ;;
    esac
    log "$url"
    name="$(basename "$url")"
    st "curl_fail_$name" && exit 22
    cp "$FIXTURES/http/$name" "$out" ;;
  hdiutil)
    log "$@"
    if [ "$1" = attach ]; then
      mp=""; prev=""
      for a in "$@"; do [ "$prev" = -mountpoint ] && mp="$a"; prev="$a"; done
      img="$FIXTURES/dmg/$(cat "\${!#}")"
      [ -d "$img" ] || exit 1
      mkdir -p "$mp" && cp -R "$img/." "$mp/"
    elif [ "$1" = detach ]; then
      st detach_fail && exit 1
      rm -rf "\${!#}"
      if st work_stuck; then # leave an undeletable file in the work dir
        stuck="$(dirname "\${!#}")/stuck"; mkdir -p "$stuck" && touch "$stuck/f" && chmod 500 "$stuck"
        echo "$stuck" >"$STATE/stuck_dir"
      fi
    fi ;;
  codesign)
    if [ "$1" = --verify ]; then
      st codesign_fail && exit 1
      case "\${!#}" in */.OmniKeyAI.install.*)
        st codesign_fail_stage && exit 1
        if st swap_race; then # user installs another version mid-run
          target="$(dirname "$(dirname "\${!#}")")/OmniKeyAI.app"
          rm -rf "$target" && cp -R "$FIXTURES/dmg/$(val swap_race)/OmniKeyAI.app" "$target"
        fi ;;
      esac
      exit 0
    else echo "TeamIdentifier=$(val team || echo VVJ24MPJZ6)" >&2; fi ;;
  osascript)
    [ "$1" = -l ] && exec /usr/bin/osascript "$@" # config validation (JXA), read-only
    case "$2" in
      *"to quit"*)
        app="\${2#tell application \"}"; app="\${app%\" to quit}"
        log "quit $app"
        st app_stuck || { grep -vF "$app/Contents/MacOS/" "$STATE/procs" >"$STATE/procs.new"; /bin/mv "$STATE/procs.new" "$STATE/procs"; } ;;
    esac ;;
  ps) cat "$STATE/procs" 2>/dev/null; exit 0 ;;
  sw_vers) val os_version || echo 15.5 ;;
  npm)
    case "$1" in
      -v) echo 10.9.0 ;;
      view) log "$@"; st npm_view_fail && exit 1; val npm_latest ;;
      prefix) val npm_prefix ;;
      install)
        log "$@"; st npm_install_fail && exit 1
        prefix=""; spec=""; prev=""
        for a in "$@"; do [ "$prev" = --prefix ] && prefix="$a"; spec="$a"; prev="$a"; done
        pkg="$prefix/lib/node_modules/omnikey-cli/dist"
        mkdir -p "$pkg" "$prefix/bin" && cp "$MOCKBIN/mock" "$pkg/index.js"
        ln -sf "$pkg/index.js" "$prefix/bin/omnikey"
        echo "\${spec#omnikey-cli@}" >"$STATE/cli_version" ;;
    esac ;;
  brew)
    log "$@"
    case "$1 $2" in
      "list --versions") st "brew_has_$3" ;;
      "upgrade omnikey-cli") cp "$STATE/brew_available" "$STATE/cli_version" ;;
      "install node"|"upgrade node")
        mkdir -p "$BREWROOT/bin"
        cp "$MOCKBIN/mock" "$BREWROOT/bin/node"; ln -sf "$MOCKBIN/mock" "$BREWROOT/bin/npm"
        echo 24.5.0 >"$STATE/node_version" ;;
      "--prefix ") echo "$BREWROOT" ;;
    esac ;;
  omnikey|index.js)
    case "$1" in
      --version) st cli_broken && exit 1; val cli_version ;;
      onboard) log onboard; mkdir -p "$HOME/.omnikey"; echo '{"AI_PROVIDER":"openai"}' >"$HOME/.omnikey/config.json" ;;
      daemon|restart-daemon)
        log "$@"
        # Like the published CLI: re-serialize config.json, then load the job.
        "$REAL_NODE" -e 'const fs = require("fs"), f = process.argv[1]; let c = {};
          try { c = JSON.parse(fs.readFileSync(f, "utf8")); } catch {}
          c.OMNIKEY_PORT = Number(process.argv[2]); c.TERMINAL_PLATFORM = "macos";
          fs.writeFileSync(f + ".tmp", JSON.stringify(c, null, 2), { mode: 0o600 }); fs.renameSync(f + ".tmp", f); fs.chmodSync(f, 0o600);' \
          "$HOME/.omnikey/config.json" "$3"
        st concurrent_edit && echo '{"EDITED":true}' >"$HOME/.omnikey/config.json"
        st daemon_fail && { echo "Failed to create or load launch agent"; exit 0; }
        touch "$STATE/loaded"; echo "$3" >"$STATE/healthy_port"; rm -f "$STATE/job_port" ;;
    esac ;;
  node)
    [ "$1" = -v ] && { echo "v$(val node_version)"; exit 0; }
    exec "$REAL_NODE" "$@" ;;
esac
`;

function plist(id, short, build) {
  return `<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
<key>CFBundleIdentifier</key><string>${id}</string>
<key>CFBundleExecutable</key><string>OmniKeyAI</string>
<key>LSMinimumSystemVersion</key><string>15.0</string>
<key>CFBundleShortVersionString</key><string>${short}</string>
<key>CFBundleVersion</key><string>${build}</string>
</dict></plist>
`;
}

function writeApp(dir, short, build, id = 'com.omnikeyai') {
  fs.mkdirSync(path.join(dir, 'Contents/MacOS'), { recursive: true });
  fs.writeFileSync(path.join(dir, 'Contents/Info.plist'), plist(id, short, build));
  fs.writeFileSync(path.join(dir, 'Contents/MacOS/OmniKeyAI'), `binary ${short}\n`);
}

const sandboxes = [];
after(() => {
  for (const dir of sandboxes) {
    fs.chmodSync(dir, 0o755);
    fs.rmSync(dir, { recursive: true, force: true });
  }
});

function sandbox() {
  // macOS /var is a symlink to /private/var; the installer resolves npm ownership.
  const dir = fs.realpathSync(fs.mkdtempSync(path.join(os.tmpdir(), 'omnikey-install-test-')));
  sandboxes.push(dir);
  const p = (...s) => path.join(dir, ...s);
  for (const d of ['home', 'mock', 'nodebin', 'state', 'apps', 'npm/bin', 'fix/http', 'fix/dmg', 'tmp', 'brew'])
    fs.mkdirSync(p(d), { recursive: true });

  // String.raw keeps the \ that stops JS interpolating bash's ${...}.
  fs.writeFileSync(p('mock/mock'), MOCK.replaceAll('\\${', '${'), { mode: 0o755 });
  const mocks = ['uname', 'sleep', 'date', 'lsof', 'open', 'sudo', 'mv', 'launchctl', 'curl', 'hdiutil', 'codesign', 'osascript', 'ps', 'sw_vers'];
  for (const m of mocks) fs.symlinkSync(p('mock/mock'), p('mock', m));
  // node/npm live in their own dir so tests can make Node absent; omnikey
  // exists only once a test (or the npm/brew mock) installs it.
  fs.symlinkSync(p('mock/mock'), p('nodebin/node'));
  fs.symlinkSync(p('mock/mock'), p('nodebin/npm'));

  // Official-style Node tarball + SHASUMS for the user-scope bootstrap.
  const tarRoot = p('tmp/node-v24.99.0-darwin-arm64');
  fs.mkdirSync(path.join(tarRoot, 'bin'), { recursive: true });
  fs.writeFileSync(path.join(tarRoot, 'bin/node'), `#!/bin/bash\n[ "$1" = -v ] && { echo v24.99.0; exit 0; }\nexec "$REAL_NODE" "$@"\n`, { mode: 0o755 });
  fs.symlinkSync(p('mock/mock'), path.join(tarRoot, 'bin/npm'));
  execFileSync('tar', ['-czf', p('fix/http', NODE_TARBALL), '-C', p('tmp'), 'node-v24.99.0-darwin-arm64']);
  fs.rmSync(tarRoot, { recursive: true });
  const sha = createHash('sha256').update(fs.readFileSync(p('fix/http', NODE_TARBALL))).digest('hex');
  fs.writeFileSync(p('fix/http/SHASUMS256.txt'), `${'0'.repeat(64)}  node-v24.99.0-darwin-x64.tar.gz\n${sha}  ${NODE_TARBALL}\n`);

  // Disk images: the downloaded "dmg" file holds the fixture name to mount.
  const dmg = (name, short, build, id) => writeApp(p('fix/dmg', name, 'OmniKeyAI.app'), short, build, id);
  dmg('v2', '2.0.0', '200');
  dmg('v3', '3.0.0', '300');
  dmg('wrongid', '9.0.0', '900', 'com.example.other');
  dmg('badver', '2.x', '200');
  fs.writeFileSync(p('fix/http/download'), 'v2');

  const s = {
    dir,
    p,
    home: p('home'),
    appPath: p('apps/OmniKeyAI.app'),
    state(name, value = '') {
      fs.writeFileSync(p('state', name), value === '' ? '' : `${value}\n`);
      return s;
    },
    clear(name) {
      fs.rmSync(p('state', name), { force: true });
      return s;
    },
    read: (name) => (fs.existsSync(p('state', name)) ? fs.readFileSync(p('state', name), 'utf8').trim() : ''),
    calls: () => (fs.existsSync(p('calls.log')) ? fs.readFileSync(p('calls.log'), 'utf8') : ''),
    resetCalls: () => fs.rmSync(p('calls.log'), { force: true }),
    paths: { node: true, brew: false, extra: [], late: [] },
    payload(name) {
      fs.writeFileSync(p('fix/http/download'), name);
      return s;
    },
    installApp(short, build, at = s.appPath) {
      writeApp(at, short, build);
      return s;
    },
    running(appPath) {
      fs.appendFileSync(p('state/procs'), `  4242 ${appPath}/Contents/MacOS/OmniKeyAI\n`);
      return s;
    },
    appVersion: (at = s.appPath) => {
      const f = path.join(at, 'Contents/Info.plist');
      if (!fs.existsSync(f)) return null;
      return fs.readFileSync(f, 'utf8').match(/ShortVersionString<\/key><string>([^<]+)/)[1];
    },
    appBuild: (at = s.appPath) =>
      fs.readFileSync(path.join(at, 'Contents/Info.plist'), 'utf8').match(/CFBundleVersion<\/key><string>([^<]+)/)[1],
    // Existing npm-owned CLI at version v.
    npmCli(v) {
      const pkg = p('npm/lib/node_modules/omnikey-cli/dist');
      fs.mkdirSync(pkg, { recursive: true });
      fs.copyFileSync(p('mock/mock'), path.join(pkg, 'index.js'));
      fs.chmodSync(path.join(pkg, 'index.js'), 0o755);
      fs.symlinkSync(path.join(pkg, 'index.js'), p('npm/bin/omnikey'));
      return s.state('cli_version', v);
    },
    config(obj) {
      fs.mkdirSync(p('home/.omnikey'), { recursive: true });
      fs.writeFileSync(p('home/.omnikey/config.json'), typeof obj === 'string' ? obj : JSON.stringify(obj, null, 2));
      return s;
    },
    run({ tty = false } = {}) {
      const PATH = [
        ...s.paths.extra,
        p('npm/bin'),
        ...(s.paths.brew ? [p('brew/bin')] : []),
        ...(s.paths.node ? [p('nodebin')] : []),
        ...s.paths.late,
        p('mock'),
        '/usr/bin',
        '/bin',
        '/usr/sbin',
        '/sbin',
      ].join(':');
      const env = {
        PATH,
        HOME: p('home'),
        SHELL: '/bin/zsh',
        TMPDIR: p('tmp'),
        STATE: p('state'),
        CALLS: p('calls.log'),
        FIXTURES: p('fix'),
        MOCKBIN: p('mock'),
        BREWROOT: p('brew'),
        REAL_NODE: process.execPath,
        OMNIKEY_APP_INSTALL_DIR: p('apps'),
      };
      const cmd = tty ? ['script', ['-q', '/dev/null', '/bin/bash', INSTALLER]] : ['/bin/bash', [INSTALLER]];
      const r = spawnSync(cmd[0], cmd[1], { env, encoding: 'utf8', stdio: ['ignore', 'pipe', 'pipe'], timeout: 60_000 });
      return { code: r.status, out: `${r.stdout}${r.stderr}` };
    },
  };
  s.state('clock', '1000000').state('npm_latest', '1.9.0').state('npm_prefix', p('npm')).state('node_version', '22.12.0');
  return s;
}

// Steady state: configured, CLI current, daemon running, app current.
function configured() {
  const s = sandbox().config({ OMNIKEY_PORT: 8123, AI_PROVIDER: 'anthropic' }).npmCli('1.9.0');
  s.state('loaded').state('healthy_port', '8123').installApp('2.0.0', '200');
  return s;
}

const opts = { skip: onMac ? false : 'macOS-only (uses /bin/bash 3.2, plutil, ditto)' };
const daemonCalls = (calls) =>
  calls
    .split('\n')
    .map((l) => l.replace(/^index\.js /, 'omnikey '))
    .filter((l) => /^omnikey (daemon|restart-daemon)/.test(l));
const apps = (s, dir = s.p('apps')) => fs.readdirSync(dir).sort();
const workDirs = (s) => fs.readdirSync(s.p('tmp')).filter((f) => f.startsWith('omnikey-install'));
const mutations = /npm install|brew (install|upgrade)|SHASUMS|hdiutil|^omnikey|^index\.js/m;

test('script parses under macOS system Bash 3.2', opts, () => {
  execFileSync('/bin/bash', ['-n', INSTALLER]);
});

test('fresh machine: bootstraps verified Node, installs CLI via npm, onboards, starts daemon, installs app; re-run is a no-op', opts, () => {
  const s = sandbox();
  s.paths.node = false;
  let r = s.run({ tty: true });
  assert.equal(r.code, 0, r.out);
  const calls = s.calls();
  assert.match(calls, /SHASUMS256\.txt/);
  assert.ok(fs.existsSync(s.p('home/.omnikey/node/current/bin/node')));
  assert.match(fs.readFileSync(s.p('home/.zprofile'), 'utf8'), /\.omnikey\/node\/current\/bin/);
  assert.match(calls, /npm install -g --prefix \S+ --no-fund --no-audit omnikey-cli@1\.9\.0/);
  assert.match(calls, /onboard/);
  assert.deepEqual(daemonCalls(calls), ['omnikey daemon --port 7071']);
  assert.equal(s.appVersion(), '2.0.0');
  assert.match(calls, new RegExp(`open ${s.appPath}`));
  assert.doesNotMatch(calls, /sudo|brew/);
  assert.deepEqual(apps(s), ['OmniKeyAI.app']);
  assert.ok(!fs.existsSync(s.p('home/.omnikey/install.lock')), 'lock released');

  s.resetCalls();
  const configBefore = fs.readFileSync(s.p('home/.omnikey/config.json'), 'utf8');
  r = s.run();
  assert.equal(r.code, 0, r.out);
  const again = s.calls();
  assert.doesNotMatch(again, /npm install|onboard|SHASUMS|^open /m);
  assert.deepEqual(daemonCalls(again), []);
  assert.match(r.out, /up to date/);
  assert.equal(fs.readFileSync(s.p('home/.omnikey/config.json'), 'utf8'), configBefore);
  assert.equal(fs.readFileSync(s.p('home/.zprofile'), 'utf8').match(/OmniKey installer/g).length, 1);
});

test('Node bootstrap refuses a tarball whose SHA-256 does not match', opts, () => {
  const s = sandbox();
  s.paths.node = false;
  fs.appendFileSync(s.p('fix/http', NODE_TARBALL), 'tampered');
  const r = s.run();
  assert.notEqual(r.code, 0);
  assert.match(r.out, /SHA-256 mismatch/);
  assert.ok(!fs.existsSync(s.p('home/.omnikey/node/current')));
  assert.doesNotMatch(s.calls(), /npm install/);
});

test('fresh install without a terminal stops before the daemon with clear guidance', opts, () => {
  const s = sandbox();
  const r = s.run();
  assert.notEqual(r.code, 0);
  assert.match(r.out, /Run 'omnikey onboard' in a terminal, then re-run/);
  assert.deepEqual(daemonCalls(s.calls()), []);
});

test('invalid config is rejected before any install or daemon change, and left byte-identical', opts, () => {
  for (const [config, message] of [
    ['{"OMNIKEY_PORT": 8123,', /not valid JSON/],
    ['', /not valid JSON/],
    ['[{"OMNIKEY_PORT": 8123}]', /not a JSON object/],
    ['"text"', /not a JSON object/],
    ['{"OMNIKEY_PORT": "80a"}', /Invalid OMNIKEY_PORT '80a'/],
    ['{"OMNIKEY_PORT": 70000}', /Invalid OMNIKEY_PORT '70000'/],
    ['{"OMNIKEY_PORT": "18446744073709551617"}', /Invalid OMNIKEY_PORT '18446744073709551617'/],
    ['{"OMNIKEY_PORT": 18446744073709551617}', /Invalid OMNIKEY_PORT '18446744073709552000'/],
    ['{"OMNIKEY_PORT": "0"}', /Invalid OMNIKEY_PORT '0'/],
  ]) {
    const s = sandbox().config(config).npmCli('1.0.0').state('node_version', '20.0.0');
    const r = s.run();
    assert.notEqual(r.code, 0, config);
    assert.match(r.out, message);
    assert.doesNotMatch(s.calls(), mutations);
    assert.equal(fs.readFileSync(s.p('home/.omnikey/config.json'), 'utf8'), config);
  }
});

test('config with a string port and null values is accepted and the port is used', opts, () => {
  const s = configured().config('{"OMNIKEY_PORT":"8123","X":null}').clear('loaded').clear('healthy_port');
  const r = s.run();
  assert.equal(r.code, 0, r.out);
  assert.deepEqual(daemonCalls(s.calls()), ['omnikey daemon --port 8123']);
  assert.equal(fs.readFileSync(s.p('home/.omnikey/config.json'), 'utf8'), '{"OMNIKEY_PORT":"8123","X":null}');
});

test('legacy-only state (.env or database without config.json) fails with migration guidance and changes nothing', opts, () => {
  for (const file of ['.env', 'omnikey-selfhosted.sqlite']) {
    const s = sandbox().npmCli('1.0.0');
    fs.mkdirSync(s.p('home/.omnikey'), { recursive: true });
    fs.writeFileSync(s.p('home/.omnikey', file), 'keep');
    const r = s.run({ tty: true });
    assert.notEqual(r.code, 0);
    assert.match(r.out, /no config\.json.*run 'omnikey onboard'/s);
    assert.doesNotMatch(s.calls(), mutations);
    assert.doesNotMatch(s.calls(), /onboard/);
    assert.equal(fs.readFileSync(s.p('home/.omnikey', file), 'utf8'), 'keep');
    assert.ok(!fs.existsSync(s.p('home/.omnikey/config.json')));
  }
});

test('a concurrent installer (lock held) is refused without touching its lock', opts, () => {
  const s = configured().state('cli_version', '1.0.0');
  fs.mkdirSync(s.p('home/.omnikey/install.lock'));
  const r = s.run();
  assert.notEqual(r.code, 0);
  assert.match(r.out, /Another OmniKey installer is running/);
  assert.doesNotMatch(s.calls(), mutations);
  assert.ok(fs.existsSync(s.p('home/.omnikey/install.lock')));
});

test('CLI update: npm-owned copy updated in its own prefix, config/env/DB preserved, service re-registered on configured port', opts, () => {
  const s = configured().state('cli_version', '1.8.0');
  fs.writeFileSync(s.p('home/.omnikey/.env'), 'OPENAI_API_KEY=placeholder\n');
  fs.writeFileSync(s.p('home/.omnikey/omnikey-selfhosted.sqlite'), 'db');
  const cfg = fs.readFileSync(s.p('home/.omnikey/config.json'), 'utf8');
  const r = s.run();
  assert.equal(r.code, 0, r.out);
  const calls = s.calls();
  assert.match(calls, new RegExp(`npm install -g --prefix ${s.p('npm')} .*omnikey-cli@1\\.9\\.0`));
  assert.doesNotMatch(calls, /onboard/);
  assert.deepEqual(daemonCalls(calls), ['omnikey daemon --port 8123']);
  assert.equal(fs.readFileSync(s.p('home/.omnikey/config.json'), 'utf8'), cfg);
  assert.equal(fs.readFileSync(s.p('home/.omnikey/.env'), 'utf8'), 'OPENAI_API_KEY=placeholder\n');
  assert.equal(fs.readFileSync(s.p('home/.omnikey/omnikey-selfhosted.sqlite'), 'utf8'), 'db');
});

test('prerelease CLI is upgraded to the stable release; malformed installed version is treated as broken', opts, () => {
  for (const installed of ['1.9.0-beta.2', 'garbage']) {
    const s = configured().state('cli_version', installed);
    const r = s.run();
    assert.equal(r.code, 0, r.out);
    assert.match(s.calls(), /npm install .*omnikey-cli@1\.9\.0/);
  }
});

test('malformed npm latest version is rejected', opts, () => {
  const s = configured().state('npm_latest', 'latest-ish');
  const r = s.run();
  assert.notEqual(r.code, 0);
  assert.match(r.out, /invalid omnikey-cli version 'latest-ish'/);
  assert.doesNotMatch(s.calls(), /npm install/);
});

test('current CLI: running daemon left alone; stopped daemon started; newer CLI never downgraded', opts, () => {
  let s = configured();
  let r = s.run();
  assert.equal(r.code, 0, r.out);
  assert.deepEqual(daemonCalls(s.calls()), []);
  assert.doesNotMatch(s.calls(), /npm install/);

  s = configured().clear('loaded').clear('healthy_port').state('cli_version', '2.1.0');
  r = s.run();
  assert.equal(r.code, 0, r.out);
  assert.deepEqual(daemonCalls(s.calls()), ['omnikey daemon --port 8123']);
  assert.doesNotMatch(s.calls(), /npm install/);
});

test('npm registry unreachable fails (never "All done"), leaving CLI and daemon untouched', opts, () => {
  for (const s of [configured().state('npm_view_fail'), sandbox().state('npm_view_fail')]) {
    const r = s.run();
    assert.notEqual(r.code, 0);
    assert.match(r.out, /Could not look up the latest omnikey-cli version/);
    assert.doesNotMatch(r.out, /All done/);
    assert.deepEqual(daemonCalls(s.calls()), []);
    assert.doesNotMatch(s.calls(), /npm install|hdiutil/);
  }
});

test('npm install failure is reported and nothing else runs', opts, () => {
  const s = configured().state('cli_version', '1.0.0').state('npm_install_fail');
  const r = s.run();
  assert.notEqual(r.code, 0);
  assert.match(r.out, /npm install of omnikey-cli@1\.9\.0 failed/);
  assert.deepEqual(daemonCalls(s.calls()), []);
});

test('non-writable npm prefix uses sudo only for the install', opts, () => {
  const s = configured().state('cli_version', '1.0.0');
  fs.chmodSync(s.p('npm/lib/node_modules'), 0o555);
  try {
    const r = s.run();
    assert.equal(r.code, 0, r.out);
    assert.match(s.calls(), /^sudo env PATH=\S+ npm install -g/m);
  } finally {
    fs.chmodSync(s.p('npm/lib/node_modules'), 0o755);
  }
});

function brewCli(s, version) {
  fs.rmSync(s.p('npm/bin/omnikey'));
  const cellar = s.p(`brew/Cellar/omnikey-cli/${version}/bin`);
  fs.mkdirSync(cellar, { recursive: true });
  fs.mkdirSync(s.p('brew/bin'), { recursive: true });
  fs.copyFileSync(s.p('mock/mock'), path.join(cellar, 'omnikey'));
  fs.chmodSync(path.join(cellar, 'omnikey'), 0o755);
  fs.symlinkSync(path.join(cellar, 'omnikey'), s.p('brew/bin/omnikey'));
  fs.symlinkSync(s.p('mock/mock'), s.p('brew/bin/brew'));
  s.paths.brew = true;
  return s.state('cli_version', version);
}

test('Homebrew-owned CLI: upgraded with brew only; when still behind npm the daemon is reconciled, then the run fails', opts, () => {
  const s = brewCli(configured(), '1.8.0').state('brew_available', '1.8.5');
  const r = s.run();
  assert.notEqual(r.code, 0);
  const calls = s.calls();
  assert.match(calls, /brew upgrade omnikey-cli/);
  assert.doesNotMatch(calls, /npm install/);
  assert.match(r.out, /omnikey-cli is 1\.8\.5 but the latest release is 1\.9\.0.*brew uninstall omnikey-cli/s);
  assert.doesNotMatch(r.out, /All done/);
  assert.deepEqual(daemonCalls(calls), ['omnikey daemon --port 8123']);
  assert.doesNotMatch(calls, /hdiutil/);
});

test('Homebrew-owned CLI that brew cannot advance fails without touching the daemon; brew at latest succeeds', opts, () => {
  let s = brewCli(configured(), '1.8.0').state('brew_available', '1.8.0');
  let r = s.run();
  assert.notEqual(r.code, 0);
  assert.match(r.out, /latest release is 1\.9\.0/);
  assert.deepEqual(daemonCalls(s.calls()), []);

  s = brewCli(configured(), '1.8.0').state('brew_available', '1.9.0');
  r = s.run();
  assert.equal(r.code, 0, r.out);
  assert.deepEqual(daemonCalls(s.calls()), ['omnikey daemon --port 8123']);
});

test('outdated CLI not owned by npm or Homebrew fails instead of installing a shadowed copy', opts, () => {
  const s = configured();
  fs.rmSync(s.p('npm/bin/omnikey'));
  fs.mkdirSync(s.p('other'));
  fs.symlinkSync(s.p('mock/mock'), s.p('other/omnikey'));
  s.paths.extra = [s.p('other')];
  s.state('cli_version', '1.0.0');
  const r = s.run();
  assert.notEqual(r.code, 0);
  assert.match(r.out, /was not installed by npm or Homebrew/);
  assert.doesNotMatch(s.calls(), /npm install/);
});

test('old Node with Homebrew is upgraded via brew and the service is re-registered for the new runtime', opts, () => {
  const s = configured().state('node_version', '20.11.0').state('brew_has_node');
  fs.mkdirSync(s.p('brew/bin'), { recursive: true });
  fs.symlinkSync(s.p('mock/mock'), s.p('brew/bin/brew'));
  s.paths.extra = [s.p('brew/bin')];
  const r = s.run();
  assert.equal(r.code, 0, r.out);
  assert.match(s.calls(), /brew upgrade node/);
  assert.deepEqual(daemonCalls(s.calls()), ['omnikey daemon --port 8123']);
});

test('daemon that never becomes healthy fails with log pointers (exit code alone is not trusted)', opts, () => {
  const s = configured().clear('loaded').clear('healthy_port').state('daemon_fail');
  const r = s.run();
  assert.notEqual(r.code, 0);
  assert.match(r.out, /did not become healthy on port 8123/);
});

test('port held by another program or an unmanaged backend is never killed', opts, () => {
  let s = configured().clear('healthy_port').state('port_other', '8123').state('cli_version', '1.0.0');
  let r = s.run();
  assert.notEqual(r.code, 0);
  assert.match(r.out, /in use by another program/);
  assert.deepEqual(daemonCalls(s.calls()), []);

  s = configured().clear('loaded');
  r = s.run();
  assert.notEqual(r.code, 0);
  assert.match(r.out, /not managed by launchd/);
  assert.deepEqual(daemonCalls(s.calls()), []);
});

test('app: newer or equal installed version is never replaced; installed prerelease is replaced by the release', opts, () => {
  for (const [short, build] of [['3.0.0', '1'], ['2.0.0', '200'], ['2.0.0', '201']]) {
    const s = configured().installApp(short, build);
    const r = s.run();
    assert.equal(r.code, 0, r.out);
    assert.equal(s.appVersion(), short);
    assert.equal(s.appBuild(), build);
    assert.doesNotMatch(s.calls(), /^open /m);
  }
  const s = configured().installApp('2.0.0-beta.1', '200');
  const r = s.run();
  assert.equal(r.code, 0, r.out);
  assert.equal(s.appVersion(), '2.0.0');
});

test('app update: the running installed copy is quit by path, replaced, preferences kept, relaunched', opts, () => {
  const s = configured().installApp('1.0.0', '10');
  s.running(s.appPath);
  const prefs = s.p('home/Library/Preferences/com.omnikeyai.plist');
  fs.mkdirSync(path.dirname(prefs), { recursive: true });
  fs.writeFileSync(prefs, 'prefs');
  const r = s.run();
  assert.equal(r.code, 0, r.out);
  assert.equal(s.appVersion(), '2.0.0');
  assert.match(s.calls(), new RegExp(`osascript quit ${s.appPath}\\n`));
  assert.match(s.calls(), new RegExp(`open ${s.appPath}`));
  assert.equal(fs.readFileSync(prefs, 'utf8'), 'prefs');
  assert.deepEqual(apps(s), ['OmniKeyAI.app']);
  assert.deepEqual(workDirs(s), []);
});

test('another running copy of the app (same bundle id, other path) is never quit', opts, () => {
  const other = '/Users/someone/Desktop/OmniKeyAI.app';
  const s = configured().installApp('1.0.0', '10').running(other);
  const r = s.run();
  assert.equal(r.code, 0, r.out);
  assert.equal(s.appVersion(), '2.0.0');
  assert.doesNotMatch(s.calls(), /osascript quit/);
  assert.match(s.read('procs'), /Desktop\/OmniKeyAI\.app/);
});

test('explicit install directory is honored without modifying another ~/Applications copy', opts, () => {
  const s = configured();
  fs.rmSync(s.appPath, { recursive: true });
  const userApp = s.p('home/Applications/OmniKeyAI.app');
  s.installApp('1.0.0', '10', userApp).running(userApp);
  const r = s.run();
  assert.equal(r.code, 0, r.out);
  assert.equal(s.appVersion(userApp), '1.0.0');
  assert.equal(s.appVersion(), '2.0.0');
  assert.deepEqual(apps(s), ['OmniKeyAI.app']);
  assert.deepEqual(apps(s, s.p('home/Applications')), ['OmniKeyAI.app']);
  assert.doesNotMatch(s.calls(), /osascript quit/);
});

test('app that will not quit: install aborted, old app intact, staging cleaned', opts, () => {
  const s = configured().installApp('1.0.0', '10').state('app_stuck');
  s.running(s.appPath);
  const r = s.run();
  assert.notEqual(r.code, 0);
  assert.match(r.out, /did not quit/);
  assert.equal(s.appVersion(), '1.0.0');
  assert.deepEqual(apps(s), ['OmniKeyAI.app']);
});

test('app swap failure rolls back to the previous version and cleans only its own staging', opts, () => {
  const s = configured().installApp('1.0.0', '10').state('mv_fail');
  const r = s.run();
  assert.notEqual(r.code, 0);
  assert.match(r.out, /previous version was kept/);
  assert.equal(s.appVersion(), '1.0.0');
  assert.deepEqual(apps(s), ['OmniKeyAI.app']);
});

test('staging/backup folders the run did not create are never removed', opts, () => {
  for (const arrange of [() => {}, (s) => s.payload('wrongid'), (s) => s.state('mv_fail')]) {
    const s = configured().installApp('1.0.0', '10');
    const foreign = s.p('apps/.OmniKeyAI.install.foreign');
    writeApp(path.join(foreign, 'previous.app'), '0.9.0', '9');
    for (const legacy of ['.OmniKeyAI.app.installing', '.OmniKeyAI.app.previous'])
      writeApp(s.p('apps', legacy), '0.8.0', '8');
    arrange(s);
    const r = s.run();
    assert.match(r.out, /interrupted install; it was left untouched/);
    assert.deepEqual(apps(s), ['.OmniKeyAI.app.installing', '.OmniKeyAI.app.previous', '.OmniKeyAI.install.foreign', 'OmniKeyAI.app']);
    assert.equal(s.appVersion(path.join(foreign, 'previous.app')), '0.9.0');
  }
});

test('failed disk-image detach keeps the mount and its work folder instead of deleting a mounted tree', opts, () => {
  const s = configured().installApp('1.0.0', '10').state('detach_fail');
  const r = s.run();
  assert.equal(r.code, 0, r.out);
  assert.match(r.out, /Could not detach .*left .* in place/);
  const [work] = workDirs(s);
  assert.ok(work, 'work dir retained');
  assert.ok(fs.existsSync(s.p('tmp', work, 'mnt/OmniKeyAI.app/Contents/Info.plist')));
  assert.equal(s.appVersion(), '2.0.0');
});

test('invalid payloads are rejected and the installed app is untouched', opts, () => {
  const cases = [
    [(s) => s.state('curl_fail_download'), /Download failed/],
    [(s) => s.payload('missing'), /not a valid OmniKey disk image/],
    [(s) => s.payload('wrongid'), /unexpected bundle identifier/],
    [(s) => s.payload('badver'), /invalid version \('2\.x 200'\)/],
    [(s) => s.state('codesign_fail'), /Downloaded app failed code-signature verification/],
    [(s) => s.state('team', 'BADTEAM'), /unexpected team: BADTEAM/],
    [(s) => s.state('codesign_fail_stage'), /Staged app failed code-signature verification/],
    [(s) => s.state('os_version', '14.6'), /requires macOS 15\.0 or later \(this Mac runs 14\.6\)/],
  ];
  for (const [arrange, message] of cases) {
    const s = configured().installApp('1.0.0', '10');
    arrange(s);
    const r = s.run();
    assert.notEqual(r.code, 0, r.out);
    assert.match(r.out, message);
    assert.equal(s.appVersion(), '1.0.0');
    assert.deepEqual(apps(s), ['OmniKeyAI.app']);
    assert.deepEqual(workDirs(s), []);
  }
});

test('installer keeps canonical URLs, adds no telemetry endpoints, never uses the port-wide restart-daemon', () => {
  const src = fs.readFileSync(INSTALLER, 'utf8');
  assert.match(src, /OMNIKEY_MACOS_URL:-https:\/\/getomnikey\.com\/macos\/download/);
  const hosts = new Set([...src.matchAll(/https?:\/\/([^/"'\s$]+)/g)].map((m) => m[1]));
  assert.deepEqual([...hosts].sort(), ['127.0.0.1:', 'getomnikey.com', 'nodejs.org'].sort());
  assert.doesNotMatch(src, /omnikey restart-daemon|"restart-daemon"|action=restart/);
});


test('BOM configuration fails before CLI update and preserves every byte', opts, () => {
  for (const bytes of [Buffer.from('\ufeff{"OMNIKEY_PORT":8123,"CUSTOM":"keep"}'), Buffer.from([0xff, 0xfe, 0x7b, 0, 0x7d, 0])]) {
    const s = configured().state('cli_version', '1.0.0');
    const config = s.p('home/.omnikey/config.json');
    fs.writeFileSync(config, bytes);
    const r = s.run();
    assert.notEqual(r.code, 0, r.out);
    assert.match(r.out, /byte-order mark/);
    assert.deepEqual(fs.readFileSync(config), bytes);
    assert.doesNotMatch(s.calls(), /npm install|omnikey.*daemon|onboard|curl/);
  }
});

test('an older Node.js earlier on PATH does not hide the bootstrapped runtime', opts, () => {
  const s = configured().state('node_version', '20.0.0'); // nodebin node is old
  const bin = s.p('home/.omnikey/node/current/bin');
  fs.mkdirSync(bin, { recursive: true });
  fs.writeFileSync(path.join(bin, 'node'), '#!/bin/bash\n[ "$1" = -v ] && { echo v24.99.0; exit 0; }\nexec "$REAL_NODE" "$@"\n', { mode: 0o755 });
  fs.symlinkSync(s.p('mock/mock'), path.join(bin, 'npm'));
  s.paths.late = [bin];
  const r = s.run();
  assert.equal(r.code, 0, r.out);
  assert.match(r.out, /Node\.js v24\.99\.0 and npm/);
  assert.doesNotMatch(s.calls(), /SHASUMS|brew/);
  assert.deepEqual(daemonCalls(s.calls()), []);
});

test('cleanup still rolls back the app and releases the lock when the work folder cannot be removed', opts, () => {
  const s = configured().installApp('1.0.0', '10').state('mv_fail').state('work_stuck');
  try {
    const r = s.run();
    assert.notEqual(r.code, 0);
    assert.match(r.out, /previous version was kept/);
    assert.match(r.out, /Could not remove .*omnikey-install/);
    assert.equal(s.appVersion(), '1.0.0');
    assert.deepEqual(apps(s), ['OmniKeyAI.app']);
    assert.ok(!fs.existsSync(s.p('home/.omnikey/install.lock')), 'lock released');
  } finally {
    if (s.read('stuck_dir')) fs.chmodSync(s.read('stuck_dir'), 0o755);
  }
});

test('health wait is bounded by elapsed time even when each probe hangs', opts, () => {
  const s = configured().clear('loaded').clear('healthy_port').state('health_hang');
  const r = s.run();
  assert.notEqual(r.code, 0);
  assert.match(r.out, /did not become healthy on port 8123 within 45s/);
  const probes = s.calls().split('\n').filter((l) => l.startsWith('health ')).map((l) => Number(l.split(' ')[1]));
  assert.ok(probes.length > 0 && probes.length <= 12, `probes: ${probes}`);
  assert.ok(probes.every((t) => t >= 1 && t <= 3), `probe caps: ${probes}`);
  assert.ok(Number(s.read('clock')) - 1000000 <= 45, `elapsed ${Number(s.read('clock')) - 1000000}s`);
});

test('a healthy answer from a listener the launchd job does not own is not accepted', opts, () => {
  for (const cli of ['1.9.0', '1.0.0']) {
    const s = configured().state('job_port', '7071').state('cli_version', cli); // job still on its old port
    const r = s.run();
    assert.notEqual(r.code, 0, r.out);
    assert.match(r.out, /not managed by launchd .* port 8123/);
    assert.deepEqual(daemonCalls(s.calls()), []);
  }
});

test('an interrupted CLI update re-registers the daemon on the next run, then stops doing so', opts, () => {
  const s = configured().state('cli_version', '1.0.0').state('npm_install_fail');
  const pending = s.p('home/.omnikey/install-daemon-pending');
  let r = s.run();
  assert.notEqual(r.code, 0);
  assert.ok(fs.existsSync(pending), 'pending marker kept');

  // npm had already replaced the CLI; the old process still answers /health.
  s.clear('npm_install_fail').state('cli_version', '1.9.0').resetCalls();
  r = s.run();
  assert.equal(r.code, 0, r.out);
  assert.doesNotMatch(s.calls(), /npm install/);
  assert.deepEqual(daemonCalls(s.calls()), ['omnikey daemon --port 8123']);
  assert.ok(!fs.existsSync(pending), 'pending marker cleared once healthy');

  s.resetCalls();
  r = s.run();
  assert.equal(r.code, 0, r.out);
  assert.deepEqual(daemonCalls(s.calls()), []);
});

test("re-registering the daemon restores config.json's exact bytes and mode", opts, () => {
  const original = '{"OMNIKEY_PORT":"8123","CUSTOM":"keep"}\n';
  const s = configured().config(original).clear('loaded').clear('healthy_port');
  const cfg = s.p('home/.omnikey/config.json');
  fs.chmodSync(cfg, 0o640);
  const r = s.run();
  assert.equal(r.code, 0, r.out);
  assert.deepEqual(daemonCalls(s.calls()), ['omnikey daemon --port 8123']);
  assert.equal(fs.readFileSync(cfg, 'utf8'), original);
  assert.equal(fs.statSync(cfg).mode & 0o777, 0o640);
  assert.deepEqual(fs.readdirSync(s.p('home/.omnikey')).filter((f) => f.startsWith('.config-backup')), []);
});

test('a concurrent config edit during daemon registration is kept, with the original saved', opts, () => {
  const original = '{"OMNIKEY_PORT":8123}';
  const s = configured().config(original).clear('loaded').clear('healthy_port').state('concurrent_edit');
  const r = s.run();
  assert.equal(r.code, 0, r.out);
  assert.match(r.out, /changed by something else during setup; kept it/);
  assert.equal(fs.readFileSync(s.p('home/.omnikey/config.json'), 'utf8'), '{"EDITED":true}\n');
  const [backup] = fs.readdirSync(s.p('home/.omnikey')).filter((f) => f.startsWith('.config-backup'));
  assert.equal(fs.readFileSync(s.p('home/.omnikey', backup, 'config.json'), 'utf8'), original);
});

test('an app that changes during the run is never retired by the swap', opts, () => {
  const s = configured().installApp('1.0.0', '10').state('swap_race', 'v3');
  const r = s.run();
  assert.equal(r.code, 0, r.out);
  assert.match(r.out, /changed while the installer ran; it was left in place/);
  assert.equal(s.appVersion(), '3.0.0');
  assert.deepEqual(apps(s), ['OmniKeyAI.app']);
});
