const { spawnSync } = require('node:child_process');

const python = process.platform === 'win32' ? 'python' : 'python3';
const test = spawnSync(python, ['-m', 'unittest', 'discover', '-s', 'tests'], { stdio: 'inherit' });
if (test.error) throw test.error;
process.exitCode = test.status ?? 1;
