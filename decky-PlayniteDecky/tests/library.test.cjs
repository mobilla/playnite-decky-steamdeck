const test = require('node:test');
const assert = require('assert');
const { createWorld, deferred, sleep } = require('./world.cjs');

const PRESET = 'aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee';

async function open() {
  const world = createWorld();
  world.pc.fetch_presets = () => [{ id: PRESET, name: 'P', sortOrder: 'Name', sortAscending: true, count: 1 }];
  const asked = [];
  world.pc.fetch_library = query => {
    const reply = deferred();
    const answer = (...ids) => reply.resolve({
      items: ids.map(id => ({ id })), total: 100, page: query.page, pageSize: 60, sort: 'Name', sortAscending: true,
    });
    asked.push({ query, answer, fail: reply.reject });
    return reply.promise;
  };
  const library = world.load('state/library');
  await library.loadMeta();
  library.syncResults();
  const shown = () => library.library.get().results.items.map(game => game.id);
  return { library, asked, shown };
}

// 4. The same query asked twice.

test('a late reply to an earlier visit of the same tab is ignored', async () => {
  const { library, asked, shown } = await open();
  library.selectTab(`preset:${PRESET}`);
  library.selectTab('all');
  asked[2].answer('new');
  await sleep(100);
  asked[0].answer('old');
  await sleep(100);
  assert.deepStrictEqual(shown(), ['new']);
});

test('an old next page is not appended to a refreshed first page', async () => {
  const { library, asked, shown } = await open();
  asked[0].answer('a1');
  await sleep(100);
  library.loadMore();
  library.syncResults(true);
  asked[2].answer('fresh');
  await sleep(100);
  asked[1].answer('stale2');
  await sleep(100);
  assert.deepStrictEqual(shown(), ['fresh']);
});

// Saved filters read before a change must not undo it.

for (const [label, change, expected] of [
  ['a save', library => library.storeFilter({ name: 'New' }), ['old', 'new']],
  ['a delete', library => library.removeFilter('old'), []],
]) {
  test(`a list read before ${label} does not replace the newer one`, async () => {
    const world = createWorld();
    const old = { id: 'old', name: 'Old', presetId: null, installed: false, conditions: [], sort: '', sortAscending: true };
    world.pc.get_saved_filters = () => [old];
    world.pc.fetch_library = () => new Promise(() => {});
    world.pc.save_filter = filter => ({ ...old, ...filter, id: 'new' });
    world.pc.delete_filter = () => [];
    const library = world.load('state/library');
    await library.loadMeta();
    const read = deferred();
    world.pc.get_saved_filters = () => read.promise;
    const reading = library.loadMeta();
    await change(library);
    read.resolve([old]);
    await reading;
    assert.deepStrictEqual(library.library.get().saved.map(filter => filter.id), expected);
    world.close();
  });
}

for (const [label, call, change] of [
  ['save', 'save_filter', library => library.storeFilter({ name: 'New' })],
  ['delete', 'delete_filter', library => library.removeFilter('old')],
]) {
  test(`a ${label} answered after the PC was changed leaves the new PC's filters alone`, async () => {
    const world = createWorld();
    const reply = deferred();
    world.pc.fetch_library = () => new Promise(() => {});
    world.pc[call] = () => reply.promise;
    const library = world.load('state/library');
    await library.loadMeta();
    const changing = change(library);
    library.resetLibrary();
    world.pc.get_saved_filters = () => [{ id: 'theirs' }];
    await library.loadMeta();
    reply.resolve(label === 'save' ? { id: 'new' } : []);
    await changing;
    assert.deepStrictEqual(library.library.get().saved.map(filter => filter.id), ['theirs']);
    assert.strictEqual(library.library.get().tabId, 'all');
    world.close();
  });
}

// 7. Covers asked for before the PC was changed.

test('an image still on its way from the previous PC does not reach the new cache', async () => {
  const world = createWorld();
  const replies = [];
  world.pc.fetch_image = () => { const reply = deferred(); replies.push(reply); return reply.promise; };
  let effect, value;
  const react = { useState: initial => [value ?? initial, next => { value = typeof next === 'function' ? next(value ?? initial) : next; }], useEffect: run => { effect = run; } };
  Object.assign(world.react, react);
  const covers = world.load('covers');
  const render = () => { const url = covers.useImage('g', 'cover', 'c', 320, true); effect(); return url; };
  render();
  covers.setImageScope('other-pc');
  render();
  assert.strictEqual(replies.length, 2, 'the new PC is asked itself');
  replies[0].resolve('data:old');
  await sleep(100);
  replies[1].resolve('data:new');
  await sleep(100);
  assert.strictEqual(render(), 'data:new');
});

// The filter page.

test('quick changes are one request, and closing does not wait for it', async () => {
  const { library, asked } = await open();
  asked[0].answer('a');
  await sleep(100);
  const change = patch => library.changeCriteria({ ...library.EMPTY_CRITERIA, ...patch });
  library.openFilters();
  change({ installed: true });
  assert.ok(library.isPending(library.library.get()));
  change({ installed: true, sort: 'Playtime' });
  await sleep(1000);
  assert.strictEqual(asked.length, 2);
  assert.strictEqual(asked[1].query.sort, 'Playtime');
  change({});
  library.closeFilters();
  assert.strictEqual(asked.length, 3);
  await sleep(1000);
  assert.strictEqual(asked.length, 3, 'the delayed request is dropped');
  assert.deepStrictEqual(library.library.get().overrides, {}, 'back to nothing is no change');
});

test('a slow save leaves alone what the user did meanwhile', async () => {
  const world = createWorld();
  const reply = deferred();
  world.pc.fetch_presets = () => [{ id: PRESET, name: 'P', sortOrder: 'Name', sortAscending: true, count: 1 }];
  world.pc.fetch_library = () => new Promise(() => {});
  world.pc.save_filter = () => reply.promise;
  const library = world.load('state/library');
  await library.loadMeta();
  library.changeCriteria({ ...library.EMPTY_CRITERIA, installed: true });
  const saving = library.storeFilter({ name: 'New' });
  library.selectTab(`preset:${PRESET}`);
  library.changeCriteria({ ...library.EMPTY_CRITERIA, sort: 'Playtime' });
  reply.resolve({ id: 'new', name: 'New' });
  await saving;
  const state = library.library.get();
  assert.strictEqual(state.tabId, `preset:${PRESET}`);
  assert.deepStrictEqual(Object.keys(state.overrides), [`preset:${PRESET}`]);
  assert.strictEqual(state.saved.length, 1);
  world.close();
});

test('each filter, value and the order can be turned off without the others', async () => {
  const { library } = await open();
  const genres = { field: 'genres', operator: 'any', value: ['RPG', 'Action'] };
  const favorite = { field: 'favorite', operator: 'eq', value: true };
  const all = { installed: true, conditions: [genres, favorite], sort: 'Playtime', sortAscending: false };
  const { activeFilters } = createWorld().load('format');
  const criteria = () => library.criteriaFor(library.library.get());
  const turnOff = label => library.turnOff(activeFilters(criteria(), [], []).find(filter => filter.label.startsWith(label)).key);
  const after = label => {
    library.changeCriteria(all);
    turnOff(label);
    return library.criteriaFor(library.library.get());
  };
  assert.deepStrictEqual(after('Sort'), { ...all, sort: '', sortAscending: true });
  assert.deepStrictEqual(after('Installed'), { ...all, installed: false });
  assert.deepStrictEqual(after('favorite'), { ...all, conditions: [genres] });
  assert.deepStrictEqual(after('genres: RPG'), { ...all, conditions: [{ ...genres, value: ['Action'] }, favorite] });
  turnOff('genres: Action');
  assert.deepStrictEqual(library.criteriaFor(library.library.get()), { ...all, conditions: [favorite] });
  library.turnOff('gone');
  for (const label of ['favorite', 'Installed', 'Sort']) turnOff(label);
  assert.deepStrictEqual(library.library.get().overrides, {}, 'all of them off is the default');

  // Leftovers that this PC does not know, or that say nothing, can be turned off too.
  const odd = [{ field: 'sort', operator: 'eq', value: 'x' }, { field: 'tags', operator: 'any', value: [] },
    { field: 'tags', operator: 'any', value: ['A'] }, { field: 'tags', operator: 'any', value: ['A'] }];
  library.changeCriteria({ ...all, conditions: odd });
  const keys = activeFilters(criteria(), [], []).map(filter => filter.key);
  assert.strictEqual(new Set(keys).size, 6);
  library.turnOff(keys[2]);
  assert.deepStrictEqual(criteria(), { ...all, conditions: odd.slice(1) });
  library.turnOff(keys[3]);
  assert.deepStrictEqual(criteria().conditions, odd.slice(2));
  library.turnOff(keys[4]);
  library.turnOff(keys[4]);
  assert.deepStrictEqual(criteria(), { ...all, conditions: [] });
});

test('turning a filter off again while it is being saved stays that way', async () => {
  const world = createWorld();
  const reply = deferred();
  const saved = { id: 'f', name: 'F', presetId: null, installed: false, conditions: [], sort: '', sortAscending: true };
  world.pc.get_saved_filters = () => [saved];
  world.pc.fetch_library = () => new Promise(() => {});
  world.pc.save_filter = () => reply.promise;
  const library = world.load('state/library');
  await library.loadMeta();
  library.selectTab('saved:f');
  library.changeCriteria({ ...library.EMPTY_CRITERIA, installed: true });
  const saving = library.storeFilter({ ...saved, installed: true });
  library.turnOff('installed');
  reply.resolve({ ...saved, installed: true });
  await saving;
  const state = library.library.get();
  assert.strictEqual(library.criteriaFor(state).installed, false);
  assert.strictEqual(library.savedFor(state).installed, true);
  world.close();
});

test('a saved filter with the same choices in another order counts as unchanged', async () => {
  const world = createWorld();
  const genres = { field: 'genres', operator: 'any', value: ['RPG', 'Action'] };
  const favorite = { field: 'favorite', operator: 'eq', value: true };
  world.pc.get_saved_filters = () => [
    { id: 'f', name: 'F', presetId: null, installed: false, conditions: [genres, favorite], sort: '', sortAscending: false }];
  world.pc.fetch_library = () => new Promise(() => {});
  const library = world.load('state/library');
  await library.loadMeta();
  library.selectTab('saved:f');
  library.changeCriteria({ installed: false, conditions: [favorite], sort: '', sortAscending: true });
  assert.deepStrictEqual(Object.keys(library.library.get().overrides), ['saved:f']);
  library.changeCriteria({ installed: false, conditions: [favorite, { ...genres, value: ['Action', 'RPG'] }], sort: '', sortAscending: true });
  assert.deepStrictEqual(library.library.get().overrides, {});
  world.close();
});

test('filters are described in words, and long lists start with the most common values', () => {
  const format = createWorld().load('format');
  const field = (name, type, extra) => ({ field: name, label: name[0].toUpperCase() + name.slice(1), type, operators: ['any', 'all', 'not_any', 'eq'], ...extra });
  const genres = field('genres', 'enum', { values: ['A', 'B', 'C'], counts: [1, 5, 9] });
  const conditions = [
    { field: 'genres', operator: 'not_any', value: ['A', 'B', 'C'] }, { field: 'favorite', operator: 'eq', value: true },
    { field: 'playtime', operator: 'between', value: 7200, value2: 36000 }, { field: 'rating', operator: 'gte', value: 61 },
  ];
  const fields = [genres, field('favorite', 'bool'), field('playtime', 'number'), field('rating', 'number')];
  const criteria = { installed: true, conditions, sort: 'Playtime', sortAscending: false };
  assert.deepStrictEqual(format.activeFilters(criteria, fields, [{ id: 'Playtime', label: 'Time played' }]).map(filter => filter.label),
    ['Sort: Time played, highest first', 'Installed', 'Genres: not A', 'Genres: not B', 'Genres: not C', 'Favorite', 'Playtime in hours: 2 to 10 hours', 'Rating: From 61']);
  const names = (first, long) => format.choicesFor(genres, first, long).map(choice => choice.value).join('');
  assert.strictEqual(names([], 10), 'ABC');
  assert.strictEqual(names(['B', 'Gone'], 1), 'BGoneCA');
  for (const [name, presets] of Object.entries(format.NUMBER_PRESETS)) {
    for (const preset of presets) {
      assert.deepStrictEqual(format.range(format.withRange([], name, ...preset.range), name), preset.range, preset.label);
    }
  }
});

// Settings for one game, and rapid changes to settings.

test('each setting of a game is reset without the others', () => {
  const { STREAM_FIELDS, withChoice, optionsFor, idOf } = createWorld().load('streamOptions');
  const by = key => STREAM_FIELDS.find(field => field.keys[0] === key);
  let own = {};
  for (const [key, id] of [['width', '1280x800'], ['fps', '90'], ['hdr', 'false'], ['bitrate', '20000'], ['audio', 'default'],
    ['audioOnPc', 'true'], ['screenMode', 'virtual']]) own = withChoice(own, by(key), id);
  const all = { width: 1280, height: 800, fps: 90, hdr: false, bitrate: 20000, audio: '', audioOnPc: true, screenMode: 'virtual' };
  assert.deepStrictEqual(own, all);
  const { width, height, ...rest } = all;
  assert.deepStrictEqual(withChoice(own, by('width'), ''), rest, 'the refresh rate stays');
  const { fps, ...others } = all;
  assert.deepStrictEqual(withChoice(own, by('fps'), ''), others, 'the resolution stays');
  assert.deepStrictEqual(withChoice(own, by('hdr'), 'null'), { ...all, hdr: null }, '"Moonlight\'s own" is a choice');
  const odd = { width: 800, height: 600, bitrate: 12345 };
  assert.strictEqual(idOf(by('width'), odd), 'custom');
  assert.deepStrictEqual(optionsFor(by('bitrate'), odd).at(-1), { data: 'custom', label: '12.345 Mbps' });
  assert.strictEqual(withChoice(own, by('width'), 'custom'), own);
});

test('rapid changes are all kept, and a late failure does not undo a newer one', async () => {
  const { createSaver } = createWorld().load('state/saver');
  const sent = [];
  let shown;
  const change = createSaver({ a: 0 }, value => {
    const reply = deferred();
    sent.push({ value, reply });
    return reply.promise;
  }, value => { shown = value; });
  const first = change(value => ({ ...value, a: 1 }));
  const second = change(value => ({ ...value, b: 2 }));
  await sleep(100);
  sent[0].reply.reject(new Error('no'));
  await assert.rejects(first);
  assert.deepStrictEqual(shown, { a: 1, b: 2 });
  await sleep(100);
  assert.deepStrictEqual(sent[1].value, { a: 1, b: 2 });
  sent[1].reply.resolve();
  await second;
  const third = change(value => ({ ...value, a: 3 }));
  await sleep(100);
  sent[2].reply.reject(new Error('no'));
  await assert.rejects(third);
  assert.deepStrictEqual(shown, { a: 1, b: 2 });
});

test('an edit still being stored for the previous PC lands before a newer one', async () => {
  const world = createWorld();
  const first = deferred();
  const stored = [];
  world.pc.set_stream_settings = value => { stored.push(value); return stored.length === 1 ? first.promise : value; };
  const { connection, loadStreamSettings, changeStreamSettings } = world.load('state/connection');
  connection.set({ profile: { id: 'p' } });
  await loadStreamSettings();
  const edits = [changeStreamSettings({ hdr: true }), changeStreamSettings({ screenMode: 'leave' })];
  connection.set({ profile: { id: 'q' } });
  const loading = loadStreamSettings();
  await sleep(50);
  assert.strictEqual(world.called('get_stream_settings').length, 1, 'the next PC is read once everything is stored');
  first.resolve();
  await Promise.all([...edits, loading]);
  await changeStreamSettings({ bitrate: 20000 });
  assert.deepStrictEqual(world.called('set_stream_settings').map(call => call.slice(1)), [
    [{ hdr: true }, 'p'], [{ screenMode: 'leave' }, 'p'], [{ bitrate: 20000 }, 'q']]);
  world.close();
});

test('settings read for the previous PC are not shown for the next', async () => {
  const world = createWorld();
  const replies = [];
  world.pc.get_stream_settings = () => { const reply = deferred(); replies.push(reply); return reply.promise; };
  const { connection, loadStreamSettings, changeStreamSettings } = world.load('state/connection');
  const first = loadStreamSettings();
  await sleep(50);
  const second = loadStreamSettings();
  await sleep(50);
  replies[1].resolve({ screenMode: 'virtual' });
  await second;
  replies[0].resolve({ screenMode: 'leave' });
  await first;
  assert.strictEqual(connection.get().stream.screenMode, 'virtual');
  await changeStreamSettings({ fps: 30 });
  assert.deepStrictEqual(world.called('set_stream_settings'), [['set_stream_settings', { fps: 30 }, null]], 'only what changed is sent');
  world.close();
});
