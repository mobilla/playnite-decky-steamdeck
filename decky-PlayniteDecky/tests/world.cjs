// A stand-in for Decky, the Steam client and the PC, for testing the logic that lives outside React.
// Sources are transpiled with the project's own TypeScript; timers run on a virtual clock.
const fs = require('fs');
const path = require('path');
const ts = require('typescript');

const SRC = process.env.PND_SRC || path.join(__dirname, '..', 'src');
// Time jumps to the next timer once pending promises have run, so order depends only on the delays.
let now = 0;
let order = 0;
let pumping = false;
const timers = new Map();

function pump() {
  let next;
  for (const [id, timer] of timers) if (!next || timer.at < next[1].at) next = [id, timer];
  if (!next) {
    pumping = false;
    return;
  }
  timers.delete(next[0]);
  now = next[1].at;
  next[1].callback();
  setImmediate(pump);
}

function fast(callback, delay = 0) {
  timers.set(++order, { at: now + delay, callback });
  if (!pumping) {
    pumping = true;
    setImmediate(pump);
  }
  return order;
}
const cancelTimer = id => timers.delete(id);
const sleep = milliseconds => new Promise(resolve => fast(resolve, milliseconds));

async function until(test, message = 'condition', timeout = 60000) {
  for (let waited = 0; !test(); waited += 100) {
    if (waited > timeout) throw new Error(`Timed out waiting for ${message}`);
    await sleep(100);
  }
}

function deferred() {
  let resolve, reject;
  const promise = new Promise((yes, no) => { resolve = yes; reject = no; });
  return { promise, resolve, reject };
}

function createWorld() {
  const calls = [];
  const toasts = [];
  const lifetime = new Set();
  const apps = new Map();
  const steam = {
    apps, running: new Set(), runs: [], terminations: [], removed: [], optionChanges: [], exeChanges: [], nextId: 1000,
    /** Where Steam's window is, and what was asked of it. */
    page: '/playnite-decky', history: ['/library/home'], navigations: [],
    /** Test hooks. */
    overviewDelay: 0, appearDelay: 500, silentDetails: new Set(), holdOptions: null, resume: null,
    add(name, exe = '"/usr/bin/flatpak"', options = '') {
      const appid = steam.nextId++;
      apps.set(appid, { appid, gameid: `g${appid}`, display_name: name, exe, options });
      return appid;
    },
    setRunning(appid, running) {
      running ? steam.running.add(appid) : steam.running.delete(appid);
      lifetime.forEach(listener => listener({ unAppID: appid, bRunning: running }));
    },
  };
  const byGameId = gameid => [...apps.values()].find(app => app.gameid === gameid);

  const SteamClient = {
    Apps: {
      async AddShortcut(_name, exe) {
        const appid = steam.nextId++;
        fast(() => apps.set(appid, { appid, gameid: `g${appid}`, display_name: 'flatpak', exe: `"${exe}"`, options: '' }),
          steam.overviewDelay);
        steam.overviewDelay = 0;
        return appid;
      },
      SetShortcutName(appid, name) { if (apps.has(appid)) apps.get(appid).display_name = name; },
      SetShortcutExe(appid, path) {
        if (steam.ignoreExe) return;
        // Steam refuses nothing here; a test asserts that a running shortcut is never changed.
        steam.exeChanges.push([appid, path, steam.running.has(appid)]);
        apps.get(appid).exe = path;
      },
      RemoveShortcut(appid) { steam.removed.push(appid); apps.delete(appid); },
      async SetAppLaunchOptions(appid, options) {
        if (steam.holdOptions) await steam.holdOptions.promise;
        steam.optionChanges.push([appid, options]);
        apps.get(appid).options = options;
      },
      RegisterForAppDetails(appid, callback) {
        let live = true;
        const send = () => {
          const app = apps.get(appid);
          if (live && app && !steam.silentDetails.has(appid)) {
            callback({ strDisplayName: app.display_name, strShortcutExe: app.exe, strLaunchOptions: app.options });
          }
          if (live) fast(send, 100);
        };
        fast(send, 10);
        return { unregister() { live = false; } };
      },
      RunGame(gameid) {
        const app = byGameId(gameid);
        steam.runs.push({ appid: app.appid, options: app.options });
        fast(() => steam.setRunning(app.appid, true), steam.appearDelay);
      },
      TerminateApp(gameid) {
        const app = byGameId(gameid);
        steam.terminations.push({ appid: app.appid, options: app.options });
        fast(() => steam.setRunning(app.appid, false), 100);
      },
    },
    GameSessions: {
      RegisterForAppLifetimeNotifications(listener) {
        lifetime.add(listener);
        return { unregister: () => lifetime.delete(listener) };
      },
    },
  };

  const shortcut = { appId: 0, pending: false, sessionId: '', executable: '/usr/bin/flatpak' };
  /** What the backend answers. A test replaces entries, and may return promises to delay them. */
  const pc = {
    get_play: () => ({ state: 'none' }),
    start_play: (gameId, _action, requestId) => session({ gameId, requestId }),
    cancel_play: () => ({ state: 'none' }),
    stream_now: () => ({ state: 'none' }),
    get_moonlight: () => ({ installed: true, paired: true, path: '' }),
    /** The program the backend says Moonlight is. */
    executable: '/usr/bin/flatpak',
    get_launch_options: app => ({
      executable: pc.executable, options: app === null ? 'run moonlight' : `run moonlight stream pc "${app}"`,
    }),
    get_profiles: () => [],
    get_shortcut: () => ({ ...shortcut }),
    set_shortcut: (appId, pending, executable) => { Object.assign(shortcut, { appId, pending, executable }); },
    quit_stream: () => false,
    get_stream_settings: () => ({
      width: 1920, height: 1080, fps: 60, hdr: null, bitrate: 0, audio: '', audioOnPc: null, screenMode: 'resize',
    }),
    set_stream_settings: value => value,
    set_stream_session: sessionId => { shortcut.sessionId = sessionId; },
    get_saved_filters: () => [],
    fetch_presets: () => [], fetch_filters: () => [], fetch_sorts: () => [],
  };

  const react = { useState: () => [], useEffect: () => {}, useSyncExternalStore: (_subscribe, get) => get() };
  const stubs = {
    '@decky/api': {
      callable: name => async (...args) => {
        calls.push([name, ...args]);
        if (!pc[name]) throw new Error(`No stub for ${name}`);
        return pc[name](...args);
      },
      toaster: { toast: ({ body }) => toasts.push(body) },
    },
    '@decky/ui': {
      Router: {
        WindowStore: {
          GamepadUIMainWindowInstance: {
            get m_locationPathname() { return steam.page; },
            NavigateBack() { steam.navigations.push('back'); steam.page = steam.history.pop() ?? steam.page; },
            Navigate(path) { steam.navigations.push(path); steam.page = path; },
          },
        },
        get RunningApps() { return [...steam.running, ...(steam.others ?? [])].map(appid => ({ appid: String(appid) })); } },
      findModuleExport: () => ({
        RegisterForNotifyResumeFromSuspend: callback => { steam.resume = callback; return { unregister() { steam.resume = null; } }; },
        RegisterForNotifyRequestSuspend: () => ({ unregister() {} }),
      }),
    },
    react,
  };
  const window = {
    appStore: { m_mapApps: apps },
    setTimeout: fast,
    clearTimeout: cancelTimer,
  };
  // Not a secure context: no randomUUID.
  const crypto = { getRandomValues: bytes => require('crypto').randomFillSync(bytes) };

  const modules = new Map();
  function load(file) {
    const full = [file, `${file}.ts`, `${file}.tsx`].find(name => fs.existsSync(name) && fs.statSync(name).isFile());
    if (!full) throw new Error(`Cannot find ${file}`);
    if (modules.has(full)) return modules.get(full).exports;
    const module = { exports: {} };
    modules.set(full, module);
    const { outputText } = ts.transpileModule(fs.readFileSync(full, 'utf8'), {
      compilerOptions: { module: ts.ModuleKind.CommonJS, target: ts.ScriptTarget.ES2020, jsx: ts.JsxEmit.ReactJSX },
    });
    const require_ = name => name.startsWith('.') ? load(path.resolve(path.dirname(full), name)) : stubs[name];
    new Function('require', 'module', 'exports', 'window', 'SteamClient', 'setTimeout', 'clearTimeout', 'crypto', outputText)(
      require_, module, module.exports, window, SteamClient, fast, cancelTimer, crypto);
    return module.exports;
  }

  return {
    calls, toasts, steam, pc, shortcut, react,
    load: name => load(path.join(SRC, name)),
    called: name => calls.filter(call => call[0] === name),
    /** Drops every timer so the next test starts clean and the process can exit. */
    close() { timers.clear(); },
  };
}

function session(patch) {
  return {
    sessionId: 's1', requestId: 'r', gameId: 'game', gameName: 'Game', state: 'starting',
    monitor: null, monitorMatch: null, message: null, streamApp: 'Desktop', ...patch,
  };
}

module.exports = { createWorld, deferred, session, sleep, until };
