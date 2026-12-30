const test = require('node:test');
const assert = require('assert');
const { createWorld, deferred, session, sleep, until } = require('./world.cjs');

function withWorld(name, run) {
  test(name, async () => {
    const world = createWorld();
    try {
      await run(world, world.load('state/launch'));
    } finally {
      world.close();
    }
  });
}

const GUID = /^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/;
const phase = launch => launch.launch.get().phase;
/** The PC answers every start with a session that is ready to stream, then keeps reporting it. */
function readyAtOnce(world) {
  let current = { state: 'none' };
  let count = 0;
  world.pc.start_play = (gameId, _action, requestId) => {
    count += 1;
    current = session({ sessionId: `s${count}`, requestId, gameId, state: 'ready', streamApp: `Desktop ${gameId}` });
    return current;
  };
  world.pc.get_play = () => current;
}
const options = game => `run moonlight stream pc "Desktop ${game}"`;

// 1. Cancel and "Stream now" before the PC has answered the start.

withWorld('cancel before the start is answered cancels that start on the PC', async (world, launch) => {
  const reply = deferred();
  world.pc.start_play = () => reply.promise;
  const playing = launch.play('game', 'Game', null);
  await launch.cancel();
  const [, , , requestId] = world.called('start_play')[0];
  assert.match(requestId ?? '', GUID, 'the start carries a GUID made without randomUUID');
  assert.deepStrictEqual(world.called('cancel_play'), [['cancel_play', requestId]]);
  reply.resolve(session({ requestId, state: 'ready' }));
  await playing;
  assert.strictEqual(phase(launch), 'idle');
  assert.strictEqual(world.steam.runs.length, 0);
});

withWorld('stream now before the start is answered names the start, and an early "none" changes nothing', async (world, launch) => {
  const reply = deferred();
  world.pc.start_play = () => reply.promise;
  const playing = launch.play('game', 'Game', null);
  await launch.streamNow();
  const requestId = world.called('start_play')[0][3];
  assert.ok(requestId, 'the start carries a request id');
  assert.deepStrictEqual(world.called('stream_now'), [['stream_now', requestId]]);
  assert.strictEqual(phase(launch), 'preparing');
  // Once the start is answered the PC knows it, and says so when asked again.
  world.pc.stream_now = () => session({ requestId });
  reply.resolve(session({ requestId }));
  await playing;
  assert.strictEqual(phase(launch), 'preparing');
});

// 2. A stream attempt that has been overtaken.

withWorld('cancel while the shortcut is being set up never starts Moonlight', async (world, launch) => {
  readyAtOnce(world);
  world.steam.holdOptions = deferred();
  await launch.play('a', 'A', null);
  await until(() => world.called('get_launch_options').length && world.steam.apps.size, 'the shortcut');
  await sleep(500);
  const cancelled = launch.cancel();
  world.steam.holdOptions.resolve();
  await cancelled;
  await sleep(5000);
  assert.strictEqual(world.steam.runs.length, 0);
  assert.strictEqual(phase(launch), 'idle');
});

withWorld('an overtaken attempt does not stop or replace the new stream', async (world, launch) => {
  readyAtOnce(world);
  world.steam.appearDelay = 3000;
  await launch.play('a', 'A', null);
  await until(() => world.steam.runs.length === 1, 'the first launch');
  await launch.cancel();
  await launch.play('b', 'B', null);
  await until(() => phase(launch) === 'streaming', 'the second stream');
  await sleep(30000);
  const [appid] = world.steam.running;
  assert.strictEqual(world.steam.running.size, 1, 'the new stream is still running');
  assert.strictEqual(world.steam.apps.get(appid).options, options('b'));
  assert.strictEqual(world.steam.runs.at(-1).options, options('b'));
  assert.ok(world.steam.terminations.every(entry => entry.options === options('a')), 'only the first stream was closed');
  assert.strictEqual(phase(launch), 'streaming');
});

for (const [label, stop, after] of [['stop streaming', 'stopStreaming', 'detached'], ['cancel', 'cancel', 'idle']]) {
  withWorld(`${label} while Moonlight is still starting closes it once it appears`, async (world, launch) => {
    readyAtOnce(world);
    world.steam.appearDelay = 5000;
    await launch.play('a', 'A', null);
    await until(() => world.steam.runs.length === 1, 'the launch');
    await launch[stop]();
    await sleep(30000);
    assert.strictEqual(world.steam.running.size, 0);
    assert.strictEqual(phase(launch), after);
  });
}

// 3. Which shortcuts may be touched.

withWorld('a shortcut that only shares the name is left alone', async (world, launch) => {
  const theirs = world.steam.add('Playnite Stream', '"/home/deck/something"', 'keep me');
  readyAtOnce(world);
  await launch.play('a', 'A', null);
  await until(() => phase(launch) === 'streaming', 'the stream');
  assert.strictEqual(world.steam.apps.get(theirs).options, 'keep me');
  assert.notStrictEqual(world.steam.runs[0].appid, theirs);
});

withWorld('a shortcut Steam will not describe is not used, and the user is told', async (world, launch) => {
  const unknown = world.steam.add('Playnite Stream', '"/usr/bin/flatpak"', 'keep me');
  world.steam.silentDetails.add(unknown);
  Object.assign(world.shortcut, { appId: unknown });
  readyAtOnce(world);
  await launch.play('a', 'A', null);
  await until(() => world.toasts.length || world.steam.runs.length, 'an answer');
  assert.strictEqual(world.steam.apps.get(unknown).options, 'keep me');
  assert.strictEqual(world.steam.runs.length, 0);
  assert.strictEqual(world.steam.apps.size, 1, 'no second shortcut');
  assert.match(world.toasts.at(-1), /Steam did not answer/);
});

withWorld('a half-made shortcut is finished on the next try instead of duplicated', async (world, launch) => {
  world.steam.overviewDelay = 6000;
  readyAtOnce(world);
  await launch.play('a', 'A', null);
  await until(() => world.toasts.length, 'the first failure');
  await sleep(6000);
  await launch.openStream();
  await until(() => phase(launch) === 'streaming', 'the stream');
  assert.strictEqual(world.steam.apps.size, 1);
  assert.strictEqual(world.shortcut.pending, false);
  assert.strictEqual(world.shortcut.appId, [...world.steam.apps.keys()][0]);
});

// 5. After a plugin reload.

function leftRunning(world, sessionId = 's1') {
  const appid = world.steam.add('Playnite Stream');
  Object.assign(world.shortcut, { appId: appid, sessionId });
  world.steam.running.add(appid);
  return appid;
}

for (const [label, report] of [
  ['ended', session({ state: 'stopped' })], ['gone', { state: 'none' }], ['replaced', session({ sessionId: 's2' })],
]) {
  withWorld(`a stream whose session has ${label} is closed after a reload`, async (world, launch) => {
    leftRunning(world);
    world.pc.get_play = () => report;
    await launch.recover();
    await until(() => !world.steam.running.size, 'the stream to close');
    // The other session is still starting, so it is waited for.
    assert.strictEqual(phase(launch), label === 'replaced' ? 'preparing' : 'idle');
  });
}

withWorld('a stream is left alone while the PC is unreachable, and closed once it says the session is over', async (world, launch) => {
  leftRunning(world);
  world.pc.get_play = () => { throw new Error('unreachable'); };
  await launch.recover();
  await sleep(10000);
  assert.strictEqual(phase(launch), 'streaming');
  assert.strictEqual(world.steam.terminations.length, 0);
  world.pc.get_play = () => ({ state: 'none' });
  await until(() => !world.steam.running.size, 'the stream to close');
  assert.strictEqual(phase(launch), 'idle');
});

withWorld('a stream whose session is still going is taken up again', async (world, launch) => {
  leftRunning(world);
  world.pc.get_play = () => session({ state: 'ready' });
  await launch.recover();
  assert.strictEqual(phase(launch), 'streaming');
  assert.strictEqual(world.steam.terminations.length, 0);
});

// Second review round.

for (const state of ['starting', 'waitingForWindow', 'preparingStream']) {
  withWorld(`a session still ${state} after a reload is waited for, then streamed`, async (world, launch) => {
    let report = session({ state });
    world.pc.get_play = () => report;
    await launch.recover();
    assert.strictEqual(phase(launch), 'preparing');
    assert.strictEqual(world.steam.runs.length, 0);
    report = session({ state: 'ready' });
    await until(() => phase(launch) === 'streaming', 'the stream');
  });
}

withWorld('resume waits for the PC when it is not ready to stream', async (world, launch) => {
  let report;
  world.pc.start_play = (gameId, _action, requestId) => (report = session({ gameId, requestId, state: 'choosingOnPc' }));
  world.pc.get_play = () => report;
  await launch.play('a', 'A', null);
  await until(() => phase(launch) === 'streaming', 'the stream');
  await launch.stopStreaming();
  report = { ...report, state: 'waitingForWindow' };
  await sleep(10000);
  world.pc.stream_now = () => report;
  await launch.streamNow();
  await sleep(5000);
  assert.strictEqual(world.called('stream_now').length, 1);
  assert.strictEqual(world.steam.runs.length, 1, 'Moonlight is not opened yet');
  assert.strictEqual(phase(launch), 'preparing');
  report = { ...report, state: 'ready' };
  await until(() => world.steam.runs.length === 2, 'the resumed stream');
});

async function launchSlowly(world, launch) {
  readyAtOnce(world);
  world.steam.appearDelay = 40000;
  await launch.play('a', 'A', null);
  await until(() => world.toasts.includes('Moonlight did not start.'), 'the timeout');
}

withWorld('Moonlight that turns up late is closed if the user had given up on it', async (world, launch) => {
  await launchSlowly(world, launch);
  await launch.cancel();
  await sleep(40000);
  assert.strictEqual(world.steam.running.size, 0);
  assert.strictEqual(phase(launch), 'idle');
});

withWorld('Moonlight that turns up late is taken up if it is still wanted', async (world, launch) => {
  await launchSlowly(world, launch);
  await until(() => world.steam.running.size, 'Moonlight');
  await sleep(1000);
  assert.strictEqual(phase(launch), 'streaming');
  assert.strictEqual(world.steam.terminations.length, 0);
});

withWorld('a late start does not touch a newer attempt', async (world, launch) => {
  await launchSlowly(world, launch);
  world.steam.appearDelay = 500;
  await launch.play('b', 'B', null);
  await until(() => phase(launch) === 'streaming', 'the new stream');
  await sleep(60000);
  assert.strictEqual(world.steam.running.size, 1);
  assert.strictEqual(phase(launch), 'streaming');
});

for (const [label, appearDelay] of [['during', 25000], ['after', 40000]]) {
  withWorld(`Moonlight that turns up late is closed if a retry was cancelled, ${label} its setup`, async (world, launch) => {
    readyAtOnce(world);
    world.steam.appearDelay = appearDelay;
    await launch.play('a', 'A', null);
    await until(() => world.toasts.includes('Moonlight did not start.'), 'the timeout');
    const setup = deferred();
    world.pc.set_stream_session = () => setup.promise;
    const retrying = launch.openStream();
    await sleep(8000);
    const cancelled = launch.cancel();
    setup.resolve();
    await Promise.all([cancelled, retrying]);
    await sleep(60000);
    assert.strictEqual(world.steam.runs.length, 1, 'the retry never opened Moonlight');
    assert.strictEqual(world.steam.running.size, 0);
    assert.strictEqual(phase(launch), 'idle');
  });
}

withWorld('Moonlight that turns up during a retry makes way for it', async (world, launch) => {
  readyAtOnce(world);
  world.steam.appearDelay = 25000;
  await launch.play('a', 'A', null);
  await until(() => world.toasts.includes('Moonlight did not start.'), 'the timeout');
  const setup = deferred();
  world.pc.set_stream_session = () => setup.promise;
  world.steam.appearDelay = 500;
  const retrying = launch.openStream();
  await until(() => world.steam.running.size, 'the late one');
  setup.resolve();
  await retrying;
  await sleep(30000);
  assert.strictEqual(world.steam.runs.length, 2);
  assert.strictEqual(world.steam.running.size, 1);
  assert.strictEqual(phase(launch), 'streaming');
});

withWorld('a late "none" to an early stream now does not end the session', async (world, launch) => {
  const start = deferred(), first = deferred();
  let report;
  world.pc.start_play = () => start.promise;
  world.pc.stream_now = () => first.promise;
  world.pc.get_play = () => report;
  const playing = launch.play('game', 'Game', null);
  const pressing = launch.streamNow();
  await sleep(100);
  const requestId = world.called('start_play')[0][3];
  report = session({ requestId, gameId: 'game' });
  world.pc.stream_now = () => report;
  start.resolve(report);
  await playing;
  first.resolve({ state: 'none' });
  await pressing;
  assert.strictEqual(phase(launch), 'preparing');
  assert.strictEqual(launch.launch.get().session?.sessionId, 's1');
  report = { ...report, state: 'ready' };
  await until(() => phase(launch) === 'streaming', 'the stream');
});

withWorld('a late reply to stream now does not bring back a replaced session', async (world, launch) => {
  const first = deferred();
  let report;
  world.pc.start_play = (gameId, _action, requestId) => (report = session({ gameId, requestId }));
  world.pc.get_play = () => report;
  world.pc.stream_now = () => first.promise;
  await launch.play('a', 'A', null);
  const ours = report;
  const pressing = launch.streamNow();
  report = { ...ours, state: 'ready' };
  await until(() => phase(launch) === 'streaming', 'the stream');
  report = session({ sessionId: 's2', requestId: 'other', gameId: 'b', state: 'ready' });
  await until(() => !launch.launch.get().session, 'the replacement');
  first.resolve(ours);
  await pressing;
  assert.strictEqual(launch.launch.get().session, null);
  assert.strictEqual(phase(launch), 'streaming');
});

async function endGame(world, launch, before = () => {}) {
  let report;
  world.pc.start_play = (gameId, _action, requestId) => (report = session({ gameId, requestId, state: 'ready' }));
  world.pc.get_play = () => report;
  await launch.play('a', 'A', null);
  await until(() => phase(launch) === 'streaming', 'the stream');
  before();
  report = { ...report, state: 'stopped' };
  await until(() => !world.steam.running.size, 'Moonlight to close');
  await sleep(10000);
  assert.strictEqual(phase(launch), 'idle');
}

withWorld('when the game ends Moonlight is asked to finish, not killed', async (world, launch) => {
  world.pc.quit_stream = () => {
    setImmediate(() => { for (const id of [...world.steam.running]) world.steam.setRunning(id, false); });
    return true;
  };
  await endGame(world, launch);
  assert.strictEqual(world.called('quit_stream').length, 1);
  assert.strictEqual(world.steam.terminations.length, 0);
  assert.deepStrictEqual(world.steam.navigations, [], 'Steam came back by itself');
});

withWorld('Moonlight that does not finish is closed by Steam', async (world, launch) => {
  world.pc.quit_stream = () => true;
  await endGame(world, launch);
  assert.strictEqual(world.steam.terminations.length, 1);
});

withWorld('a page Steam left open for the closed Moonlight is left', async (world, launch) => {
  await endGame(world, launch, () => { world.steam.history = ['/playnite-decky']; world.steam.page = '/apprunning'; });
  assert.strictEqual(world.steam.page, '/playnite-decky');
  assert.deepStrictEqual(world.steam.navigations, ['back']);
});

withWorld('going back from such a page to another one ends in the library', async (world, launch) => {
  await endGame(world, launch, () => {
    const [id] = world.steam.running;
    world.steam.history = [`/library/app/${id}`]; world.steam.page = '/apprunning';
  });
  assert.strictEqual(world.steam.page, '/playnite-decky');
});

withWorld('the page of another running game is left alone', async (world, launch) => {
  await endGame(world, launch, () => {
    const close = world.steam.setRunning;
    world.steam.page = '/apprunning';
    // The other game shows up as Moonlight closes, so that the helper's own wait still sees Moonlight end.
    world.steam.setRunning = (id, running) => { close(id, running); if (!running) world.steam.others = [4242]; };
  });
  assert.deepStrictEqual(world.steam.navigations, []);
});

withWorld('a stream taken up after a reload also leaves the page behind', async (world, launch) => {
  const id = leftRunning(world);
  world.pc.get_play = () => session({ state: 'ready' });
  await launch.recover();
  world.steam.history = ['/playnite-decky'];
  world.steam.page = '/apprunning';
  world.steam.setRunning(id, false);
  await sleep(10000);
  assert.strictEqual(world.steam.page, '/playnite-decky');
});

withWorld('a late start during a retry is asked to finish only once', async (world, launch) => {
  readyAtOnce(world);
  world.steam.appearDelay = 25000;
  await launch.play('a', 'A', null);
  await until(() => world.toasts.includes('Moonlight did not start.'), 'the timeout');
  const setup = deferred();
  world.pc.set_stream_session = () => setup.promise;
  // Takes a while to finish.
  world.pc.quit_stream = () => {
    const [id] = world.steam.running;
    sleep(3000).then(() => world.steam.setRunning(id, false));
    return true;
  };
  world.steam.appearDelay = 500;
  const retrying = launch.openStream();
  await until(() => world.steam.running.size, 'the late one');
  setup.resolve();
  await retrying;
  assert.strictEqual(world.called('quit_stream').length, 1);
  assert.strictEqual(world.steam.terminations.length, 0);
  assert.strictEqual(phase(launch), 'streaming');
});

withWorld('another Steam page is left alone', async (world, launch) => {
  await endGame(world, launch, () => { world.steam.page = '/library/home'; });
  assert.deepStrictEqual(world.steam.navigations, []);
});

withWorld('a shortcut that is slow to be listed is waited for, not replaced', async (world, launch) => {
  world.steam.overviewDelay = 12000;
  readyAtOnce(world);
  await launch.play('a', 'A', null);
  await until(() => world.toasts.length, 'the first failure');
  await launch.openStream();
  await sleep(30000);
  assert.strictEqual(world.steam.apps.size, 1);
  assert.strictEqual(phase(launch), 'streaming');
});

withWorld('a shortcut that was never made is replaced once that is certain', async (world, launch) => {
  Object.assign(world.shortcut, { appId: 999999, pending: true });
  readyAtOnce(world);
  await launch.play('a', 'A', null);
  await until(() => phase(launch) === 'streaming', 'the stream');
  assert.strictEqual(world.steam.apps.size, 1);
  assert.strictEqual(world.shortcut.pending, false);
});

withWorld('"stream now" pressed before the start was answered is sent again afterwards', async (world, launch) => {
  const reply = deferred();
  world.pc.start_play = () => reply.promise;
  const playing = launch.play('game', 'Game', null);
  await launch.streamNow();
  const requestId = world.called('start_play')[0][3];
  reply.resolve(session({ requestId }));
  await playing;
  assert.deepStrictEqual(world.called('stream_now'), [['stream_now', requestId], ['stream_now', requestId]]);
});

// 6 and 9.

withWorld('waking from sleep closes the dead stream and offers to resume', async (world, launch) => {
  const { onResume } = world.load('steam/resume');
  const off = onResume(() => void launch.resumed());
  readyAtOnce(world);
  await launch.play('a', 'A', null);
  await until(() => phase(launch) === 'streaming', 'the stream');
  world.steam.resume();
  await until(() => !world.steam.running.size, 'the stream to close');
  assert.strictEqual(phase(launch), 'detached');
  assert.strictEqual(launch.launch.get().visible, true);
  off();
  assert.strictEqual(world.steam.resume, null);
});

withWorld('a failed session can be tried again', async (world, launch) => {
  world.pc.start_play = (gameId, _action, requestId) =>
    session({ requestId, gameId, state: 'failed', message: 'Sunshine did not come back.' });
  await launch.play('a', 'A', 2);
  assert.strictEqual(phase(launch), 'failed');
  assert.strictEqual(launch.launch.get().error, 'Sunshine did not come back.');
  await launch.retry();
  assert.deepStrictEqual(world.called('start_play').map(call => call.slice(1, 3)), [['a', 2], ['a', 2]]);
});

// Quitting the game, and waking the PC.

withWorld('a game is asked first, and force is offered after that', async (world, launch) => {
  readyAtOnce(world);
  world.pc.quit_game = () => {};
  await launch.play('a', 'A', null);
  await until(() => phase(launch) === 'streaming', 'the stream');
  assert.deepStrictEqual(world.called('get_launch_options')[0].slice(1), ['Desktop a', 'a', null, null], 'the stream uses the settings of the game');
  await launch.quit('a', 'run1', false);
  assert.deepStrictEqual(world.called('quit_game'), [['quit_game', 'a', 'run1', false]]);
  assert.strictEqual(launch.launch.get().quitAsked, 'run1');
  assert.strictEqual(phase(launch), 'streaming', 'the stream stays for a question that the game may ask');
  const session = world.pc.get_play();
  world.pc.get_play = () => ({ ...session, state: 'stopped' });
  await until(() => phase(launch) === 'idle' && !world.steam.running.size, 'the end of the stream');
  assert.strictEqual(launch.launch.get().quitAsked, '');
});

withWorld('a game that cannot be asked can still be forced', async (world, launch) => {
  world.pc.quit_game = () => { throw new Error('No window'); };
  await launch.quit('a', 'run1', false);
  assert.strictEqual(launch.launch.get().quitAsked, 'run1');
  assert.deepStrictEqual(world.toasts, ['No window']);
});

for (const wakes of [true, false]) {
  test(`waking a PC that ${wakes ? 'comes back' : 'stays away'}`, async () => {
    const world = createWorld();
    let tries = 0;
    world.pc.get_profiles = () => [{ id: 'p', name: 'PC', active: true }];
    world.pc.connect_saved_profile = () => { throw new Error('No answer'); };
    world.pc.fetch_status = () => {
      if (wakes && ++tries > 6) return { status: 'ok' };
      throw new Error('No answer');
    };
    world.pc.can_wake = () => true;
    world.pc.wake_pc = () => {};
    const { connection, restoreConnection, wake } = world.load('state/connection');
    await restoreConnection();
    assert.ok(connection.get().wakeable);
    // The clock of this world does not move Date.
    const realNow = Date.now;
    let clock = 0;
    Date.now = () => (clock += 1000);
    try {
      await Promise.all([wake(), wake()]);
    } finally {
      Date.now = realNow;
    }
    const state = connection.get();
    assert.strictEqual(state.waking, false);
    assert.strictEqual(Boolean(state.status), wakes);
    assert.ok(wakes ? state.error === '' && !state.wakeable : state.error.includes('did not wake up'), state.error);
    assert.ok(world.called('wake_pc').length >= 2, 'the packet is sent more than once');
    world.close();
  });
}

// A virtual display: the PC waits for the stream before it starts the game.

async function waitingForStream(world, launch) {
  let report;
  world.pc.start_play = (gameId, _action, requestId) => (report = session({ gameId, requestId, state: 'waitingForStream' }));
  world.pc.get_play = () => report;
  await launch.play('a', 'A', null);
  await until(() => phase(launch) === 'streaming', 'the stream');
  return state => { report = { ...report, state }; world.pc.get_play = () => report; };
}

withWorld('a PC waiting for the stream gets Moonlight opened, once', async (world, launch) => {
  const move = await waitingForStream(world, launch);
  move('waitingForWindow');
  await sleep(5000);
  move('ready');
  await sleep(5000);
  assert.strictEqual(world.steam.runs.length, 1);
  assert.strictEqual(phase(launch), 'streaming');
});

withWorld('Moonlight closed while the PC waits for it can be opened again', async (world, launch) => {
  await waitingForStream(world, launch);
  const [id] = world.steam.running;
  world.steam.setRunning(id, false);
  assert.strictEqual(phase(launch), 'detached');
  await launch.streamNow();
  await until(() => phase(launch) === 'streaming', 'the stream');
  assert.strictEqual(world.steam.runs.length, 2);
  assert.strictEqual(world.called('stream_now').length, 0);
});

withWorld('the wait for the virtual display can be skipped without opening Moonlight again', async (world, launch) => {
  await waitingForStream(world, launch);
  assert.ok(launch.waitsForDisplay(launch.launch.get()));
  world.pc.stream_now = () => ({ ...world.pc.get_play(), state: 'ready' });
  await launch.streamNow();
  assert.strictEqual(world.called('stream_now').length, 1);
  assert.ok(!launch.waitsForDisplay(launch.launch.get()));
  assert.strictEqual(phase(launch), 'streaming');
  assert.strictEqual(world.steam.runs.length, 1);
});

withWorld('a session waiting for the stream after a reload is offered to resume', async (world, launch) => {
  world.pc.get_play = () => session({ state: 'waitingForStream' });
  await launch.recover();
  assert.strictEqual(phase(launch), 'detached');
  await launch.streamNow();
  await until(() => phase(launch) === 'streaming', 'the stream');
});

// Another program for Moonlight.

const FLATPAK = '/usr/bin/flatpak';
const APPIMAGE = '/home/deck/Apps/Moonlight x86.AppImage';
const OTHER = '/home/deck/moonlight';

async function streamOnce(world, launch, game) {
  await launch.play(game, game, null);
  await until(() => phase(launch) === 'streaming' && world.steam.runs.at(-1).options === options(game), `the stream of ${game}`);
}

withWorld('the shortcut follows the chosen program without being replaced', async (world, launch) => {
  readyAtOnce(world);
  await streamOnce(world, launch, 'a');
  const [appid] = world.steam.apps.keys();
  for (const [game, program] of [['b', APPIMAGE], ['c', OTHER], ['d', FLATPAK]]) {
    world.pc.executable = program;
    await streamOnce(world, launch, game);
    assert.strictEqual(world.steam.apps.get(appid).exe, `"${program}"`);
    assert.strictEqual(world.shortcut.executable, program);
  }
  assert.strictEqual(world.steam.apps.size, 1);
  assert.ok(world.steam.exeChanges.every(([, , running]) => !running), 'never changed while running');
});

withWorld('a shortcut left halfway through a change is still ours', async (world, launch) => {
  readyAtOnce(world);
  world.pc.executable = APPIMAGE;
  await streamOnce(world, launch, 'a');
  await launch.cancel();
  await sleep(5000);
  world.steam.ignoreExe = true;
  const [appid] = world.steam.apps.keys();
  // The new program is recorded, and Steam stopped before taking it.
  world.steam.apps.get(appid).exe = `"${FLATPAK}"`;
  world.shortcut.executable = OTHER;
  world.pc.executable = OTHER;
  await launch.play('b', 'b', null);
  await until(() => world.toasts.some(text => /did not change/.test(text)), 'the failure');
  assert.strictEqual(world.steam.runs.length, 1, 'not started with the wrong program');
  world.steam.ignoreExe = false;
  await streamOnce(world, launch, 'c');
  assert.strictEqual(world.steam.apps.size, 1);
  assert.strictEqual(world.steam.apps.get(appid).exe, `"${OTHER}"`);
});

withWorld('a shortcut with the recorded program is closed after a reload', async (world, launch) => {
  const id = leftRunning(world);
  world.steam.apps.get(id).exe = `"${APPIMAGE}"`;
  world.shortcut.executable = APPIMAGE;
  world.pc.get_play = () => ({ state: 'none' });
  await launch.recover();
  await until(() => !world.steam.running.size, 'the stream to close');
});

withWorld('a namesake with a program that was never recorded is left alone', async (world, launch) => {
  const theirs = world.steam.add('Playnite Stream', `"${OTHER}"`, 'keep me');
  Object.assign(world.shortcut, { appId: theirs, executable: APPIMAGE });
  readyAtOnce(world);
  world.pc.executable = APPIMAGE;
  await streamOnce(world, launch, 'a');
  assert.strictEqual(world.steam.apps.get(theirs).options, 'keep me');
  assert.strictEqual(world.steam.apps.get(theirs).exe, `"${OTHER}"`);
  assert.strictEqual(world.steam.apps.size, 2);
});

withWorld('a custom Moonlight that is gone is named', async (world, launch) => {
  readyAtOnce(world);
  world.pc.get_moonlight = () => ({ installed: false, paired: null, path: APPIMAGE });
  await launch.play('a', 'A', null);
  await until(() => world.toasts.length, 'the message');
  assert.match(world.toasts[0], /Moonlight was not found at \/home\/deck\/Apps/);
});

// Deleting a saved PC.

const PCS = [{ id: 'p', name: 'PC', host: 'one', active: true }, { id: 'q', name: 'Other', host: 'two', active: false }];

function savedPcs(world) {
  let profiles = PCS;
  world.pc.get_profiles = () => profiles;
  world.pc.connect_saved_profile = () => profiles[0];
  world.pc.fetch_status = () => ({ status: 'ok' });
  world.pc.fetch_library = () => new Promise(() => {});
  world.pc.delete_profile = id => (profiles = profiles.filter(profile => profile.id !== id));
  return world.load('state/connection');
}

withWorld('a list read before another PC was deleted does not bring it back', async world => {
  const { connection, restoreConnection, refreshStatus, removeProfile } = savedPcs(world);
  await restoreConnection();
  const before = world.pc.get_profiles();
  const read = deferred();
  world.pc.get_profiles = () => read.promise;
  const refreshing = refreshStatus();
  await sleep(100);
  await removeProfile('q');
  read.resolve(before);
  await refreshing;
  assert.deepStrictEqual(connection.get().profiles.map(profile => profile.id), ['p']);
});

withWorld('deletes and status checks that are answered out of order leave the newest state', async world => {
  const { connection, restoreConnection, refreshStatus, removeProfile } = savedPcs(world);
  world.pc.can_wake = () => true;
  await restoreConnection();
  connection.set({ profiles: [...connection.get().profiles, { id: 'r', name: 'Third', host: 'three', active: false }] });
  const slow = deferred();
  world.pc.delete_profile = id => id === 'q' ? slow.promise : [];
  const first = removeProfile('q');
  await removeProfile('r');
  slow.resolve([{ id: 'p' }, { id: 'r' }]);
  await first;
  assert.deepStrictEqual(connection.get().profiles.map(profile => profile.id), ['p']);

  const old = deferred();
  world.pc.fetch_status = () => old.promise;
  const checking = refreshStatus();
  await sleep(50);
  world.pc.fetch_status = () => ({ status: 'ok' });
  await refreshStatus();
  old.reject(new Error('no answer'));
  await checking;
  assert.deepStrictEqual([connection.get().status, connection.get().error, connection.get().wakeable], [{ status: 'ok' }, '', false]);
});

withWorld('a restore that fails after another PC was selected leaves that one alone', async world => {
  const { connection, restoreConnection, setProfile } = savedPcs(world);
  const reply = deferred();
  world.pc.connect_saved_profile = () => reply.promise;
  const restoring = restoreConnection();
  await sleep(100);
  setProfile({ ...connection.get().profiles.find(profile => profile.id === 'q'), active: true });
  await sleep(100);
  reply.reject(new Error('p is off'));
  await restoring;
  assert.strictEqual(connection.get().profile.id, 'q');
  assert.strictEqual(connection.get().error, '');
});

withWorld('deleting the PC in use leaves none, and another can be connected', async (world, launch) => {
  const { connection, restoreConnection, removeProfile, setProfile } = savedPcs(world);
  const { library } = world.load('state/library');
  await restoreConnection();
  library.set({ openGameId: 'game' });
  world.pc.get_play = () => session({ state: 'ready' });
  await launch.recover();
  await removeProfile('p');
  const state = connection.get();
  assert.deepStrictEqual([state.profile, state.status, state.restored, state.profiles.map(p => p.id)], [null, null, true, ['q']]);
  assert.strictEqual(library.get().openGameId, null);
  assert.strictEqual(phase(launch), 'idle');
  await restoreConnection();
  setProfile(PCS[1]);
  assert.strictEqual(connection.get().profile.id, 'q');
});

withWorld('a PC cannot be deleted while it is streaming, and another one can', async (world, launch) => {
  const { connection, restoreConnection, removeProfile } = savedPcs(world);
  await restoreConnection();
  readyAtOnce(world);
  await streamOnce(world, launch, 'a');
  await assert.rejects(removeProfile('p'), /Stop the stream/);
  assert.strictEqual(world.called('delete_profile').length, 0);
  await removeProfile('q');
  assert.strictEqual(connection.get().profile.id, 'p');
  assert.strictEqual(phase(launch), 'streaming');
});

withWorld('a connection still being set up to a deleted PC is dropped', async world => {
  const { connection, restoreConnection, removeProfile } = savedPcs(world);
  const answer = deferred();
  world.pc.connect_saved_profile = () => answer.promise;
  const restoring = restoreConnection();
  await sleep(100);
  await removeProfile('p');
  answer.reject(new Error('No answer'));
  await restoring;
  assert.deepStrictEqual([connection.get().profile, connection.get().error], [null, '']);
});

withWorld('a new address is picked up after connecting', async world => {
  const { connection, restoreConnection } = savedPcs(world);
  await restoreConnection();
  world.pc.get_profiles = () => [{ ...PCS[0], host: 'moved', secure: true }];
  await world.load('state/connection').refreshStatus();
  assert.strictEqual(connection.get().profile.host, 'moved');
  assert.strictEqual(connection.get().profiles[0].secure, true);
});
