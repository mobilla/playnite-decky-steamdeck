const assert = require('assert');
const fs = require('fs');
const path = require('path');

const baseDir = path.join(__dirname, '..', '..');

// Test 1: Verify project files exist
const requiredFiles = [
  'PlayniteDeckyExtension/PlayniteDeckyExtension.csproj',
  'PlayniteDeckyExtension/Plugin.cs',
  'PlayniteDeckyExtension/PluginSettings.cs',
  'PlayniteDeckyExtension/Services/ApiServer.cs',
  'PlayniteDeckyExtension/Services/FilterMapper.cs',
  'PlayniteDeckyExtension/Services/PresetMapper.cs',
  'PlayniteDeckyExtension/Services/GameMapper.cs',
  'PlayniteDeckyExtension/Models/GameDto.cs',
  'PlayniteDeckyExtension/Models/FilterRequestDto.cs',
  'playnite-decky/main.py',
  'playnite-decky/plugin.json',
  'playnite-decky/package.json',
  'playnite-decky/backend/src/main.py',
  'playnite-decky/src/backend/api.ts',
  'playnite-decky/src/backend/filters.ts',
  'playnite-decky/src/backend/presets.ts',
  'playnite-decky/src/components/App.tsx',
  'playnite-decky/src/components/ConnectionScreen.tsx',
  'playnite-decky/src/components/LibraryGrid.tsx',
  'playnite-decky/src/components/GameDetail.tsx',
  'playnite-decky/src/components/FilterPanel.tsx',
  'playnite-decky/src/components/PresetSelector.tsx',
  'playnite-decky/src/components/FilterChip.tsx',
];

console.log('Testing project structure...');
requiredFiles.forEach(file => {
  const fullPath = path.join(baseDir, file);
  assert(fs.existsSync(fullPath), `Missing file: ${file}`);
});
console.log(`✓ All ${requiredFiles.length} required files exist`);

// Test 2: Verify Playnite extension csproj content
const csproj = fs.readFileSync(path.join(baseDir, 'PlayniteDeckyExtension/PlayniteDeckyExtension.csproj'), 'utf8');
assert(csproj.includes('net462'), 'TargetFramework should be net462');
assert(csproj.includes('PlayniteSDK'), 'Should reference PlayniteSDK');
assert(!csproj.includes('Playnite.Common'), 'Should not reference Playnite.Common');
console.log('✓ Playnite extension project file is valid');

// Test 3: Verify FilterMapper contains supported fields whitelist
const filterMapper = fs.readFileSync(path.join(baseDir, 'PlayniteDeckyExtension/Services/FilterMapper.cs'), 'utf8');
const supportedFields = ['platforms', 'genres', 'installstatus', 'favorite', 'name', 'source', 'playtime', 'releaseyear', 'rating'];
supportedFields.forEach(field => {
  assert(filterMapper.toLowerCase().includes(`"${field}"`) || filterMapper.includes(field), 
    `FilterMapper should support field: ${field}`);
});
console.log('✓ FilterMapper contains all 9 supported fields');

// Test 4: Verify PresetMapper returns read-only in v1 (POST returns 501)
const apiServer = fs.readFileSync(path.join(baseDir, 'PlayniteDeckyExtension/Services/ApiServer.cs'), 'utf8');
assert(apiServer.includes('NotImplementedException'), 'API server should throw NotImplementedException for unsupported endpoints');
assert(apiServer.includes('Bearer'), 'API server should check Bearer token');
console.log('✓ ApiServer has auth and Phase 4 placeholder');

// Test 4b: Verify default port in settings
const pluginSettings = fs.readFileSync(path.join(baseDir, 'PlayniteDeckyExtension/PluginSettings.cs'), 'utf8');
assert(pluginSettings.includes('19821'), 'PluginSettings should have default port 19821');
console.log('✓ PluginSettings has default port 19821');

// Test 5: Verify plugin.yaml structure
const extensionYaml = fs.readFileSync(path.join(baseDir, 'PlayniteDeckyExtension/extension.yaml'), 'utf8');
assert(extensionYaml.includes('GenericPlugin'), 'extension.yaml should specify GenericPlugin');
assert(/^Module: PlayniteDeckyExtension\.dll\r?$/m.test(extensionYaml), 'Playnite loads the DLL named by Module');
console.log('✓ extension.yaml is valid');

// Test 6: Verify Decky plugin.json structure
const pluginJson = JSON.parse(fs.readFileSync(path.join(baseDir, 'playnite-decky/plugin.json'), 'utf8'));
const packageJson = JSON.parse(fs.readFileSync(path.join(baseDir, 'playnite-decky/package.json'), 'utf8'));
assert.strictEqual(pluginJson.api_version, 1, 'Decky positional RPC requires API version 1');
assert(Array.isArray(pluginJson.flags), 'Decky requires the flags array');
assert.strictEqual(packageJson.type, 'module', 'Decky needs the ESM loader for definePlugin');
console.log('✓ Decky plugin.json is valid');

// Test 7: Verify Python backend exports all required methods
const mainPy = fs.readFileSync(path.join(baseDir, 'playnite-decky/main.py'), 'utf8');
const requiredMethods = [
  'connect_profile', 'connect_saved_profile', 'get_profiles',
  'fetch_status', 'fetch_library', 'fetch_game', 'fetch_filters',
  'fetch_presets', 'fetch_settings', 'fetch_platforms', 'fetch_launchers',
  'get_install_command', 'get_launch_command', 'stream_launch'
];
requiredMethods.forEach(method => {
  assert(mainPy.includes(method), `main.py should export method: ${method}`);
});
console.log('✓ Python backend exposes all required methods');

// Check the Decky entry point and RPC registration.
const apiTs = fs.readFileSync(path.join(baseDir, 'playnite-decky/src/backend/api.ts'), 'utf8');
const entry = fs.readFileSync(path.join(baseDir, 'playnite-decky/src/index.tsx'), 'utf8');
assert(entry.includes('export default definePlugin('), 'Decky entry point should export the plugin factory');
assert(apiTs.includes('callable<'), 'Decky API layer should use callable');
console.log('✓ Decky frontend API layer uses correct RPC pattern');

// Test 9: Verify filter whitelist in TypeScript frontend (check camelCase variants used in TS)
const filtersTs = fs.readFileSync(path.join(baseDir, 'playnite-decky/src/backend/filters.ts'), 'utf8');
const tsFieldNames = ['platforms', 'genres', 'installStatus', 'favorite', 'name', 'source', 'playtime', 'releaseYear', 'rating'];
tsFieldNames.forEach(field => {
  assert(filtersTs.includes(field), `TypeScript filters.ts should reference field: ${field}`);
});
console.log('✓ TypeScript frontend filter whitelist matches server');

console.log('\n✅ All project structure and content tests passed');
