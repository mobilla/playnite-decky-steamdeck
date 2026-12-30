const assert = require('assert');
const fs = require('fs');
const path = require('path');

const root = path.join(__dirname, '..');
const read = file => fs.readFileSync(path.join(root, file), 'utf8');
const sources = dir => fs.readdirSync(path.join(root, dir), { withFileTypes: true }).flatMap(entry =>
  entry.isDirectory() ? sources(`${dir}/${entry.name}`) : [`${dir}/${entry.name}`]);

const pluginJson = JSON.parse(read('plugin.json'));
const packageJson = JSON.parse(read('package.json'));
assert.strictEqual(pluginJson.api_version, 1, 'Decky positional RPC requires API version 1');
assert(Array.isArray(pluginJson.flags), 'Decky requires the flags array');
assert.strictEqual(packageJson.type, 'module', 'Decky needs the ESM loader for definePlugin');
console.log('✓ Decky plugin.json is valid');

const entry = read('src/index.tsx');
assert(entry.includes('export default definePlugin('), 'Decky entry point should export the plugin factory');
assert(entry.includes('addRoute') && entry.includes('removeRoute'), 'The library route must be added and removed');
console.log('✓ Entry point registers the plugin and its route');

// Every RPC the frontend calls must exist on the Plugin class with the same number of arguments.
const mainPy = read('main.py');
const apiTs = read('src/backend/api.ts');
const calls = [...apiTs.matchAll(/callable<\s*\[([^\]]*(?:\[\])?[^\]]*)\][^;]*?>\(\s*"(\w+)"\s*\)/g)];
assert(calls.length >= 25, `Expected the RPC list in api.ts, found ${calls.length}`);
for (const [, args, name] of calls) {
  const method = mainPy.match(new RegExp(`async def ${name}\\(self(.*?)\\) ->`));
  assert(method, `main.py should export method: ${name}`);
  const count = text => text.trim() ? text.split(/,(?![^\[<{]*[\]>}])/).filter(part => part.trim()).length : 0;
  assert.strictEqual(count(method[1].replace(/^,/, '')), count(args), `${name} takes a different number of arguments`);
}
console.log(`✓ All ${calls.length} RPCs match main.py`);

for (const removed of ['fetch_launchers', 'get_install_command', 'get_launch_command', 'stream_launch']) {
  assert(!mainPy.includes(removed) && !apiTs.includes(removed), `${removed} was removed from the API`);
}
console.log('✓ Removed prototype RPCs are gone');

// package.sh and deploy-decky.ps1 only ship these, so Python must stay under backend/ or in main.py.
const stray = sources('.').filter(file => file.endsWith('.py')
  && !/^\.\/(main\.py|backend\/|tests\/|node_modules\/)/.test(file));
assert.deepStrictEqual(stray, [], 'Python files outside the packaged paths');
console.log('✓ All Python is in the packaged paths');
