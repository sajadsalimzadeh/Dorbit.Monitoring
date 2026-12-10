import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import { existsSync, readdirSync, readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { setTimeout } from 'node:timers/promises';

const directory = resolve(process.argv[2] ?? ('../../artifacts/publish/' + (process.platform === 'win32' ? 'win-x64' : 'linux-x64')));
const dataDirectory = resolve(directory, '..', `react-publish-smoke-${Date.now()}`);
const executable = resolve(directory, process.platform === 'win32' ? 'Dorbit.Monitoring.exe' : 'Dorbit.Monitoring');
assert(existsSync(executable), 'Publish the compact server for this platform first.');
assert.equal(readdirSync(directory).filter(file => file.endsWith('.dll')).length, 0);
assert(existsSync(resolve(directory, 'wwwroot/index.html')), 'The independently built frontend must be in wwwroot.');
const child = spawn(executable, ['--contentRoot=' + directory,
  '--urls=http://127.0.0.1:5197', '--Users:StoragePath=' + resolve(dataDirectory, 'users.db'),
  '--ApiKeys:StoragePath=' + resolve(dataDirectory, 'api-keys.json'),
  '--Providers:0:Enabled=false', '--Providers:1:Enabled=false', '--Providers:2:Enabled=false', '--Checks:0:Enabled=false',
], { windowsHide: true, stdio: ['ignore', 'pipe', 'pipe'] });
let output = ''; child.stdout.on('data', data => { output += data; }); child.stderr.on('data', data => { output += data; });
try {
  let ready = false;
  for (let attempt = 0; attempt < 40; attempt++) {
    try { if ((await fetch('http://127.0.0.1:5197/health', { signal: AbortSignal.timeout(1000) })).ok) { ready = true; break; } } catch { /* Wait for Kestrel. */ }
    await setTimeout(200);
  }
  assert(ready, output);
  const settingsFile = JSON.parse(readFileSync(resolve(directory, 'appsettings.json'), 'utf8'));
  if (!existsSync(resolve(directory, 'appsettings.custom.json')) && settingsFile.Jwt.SigningKey.includes('THIS IS THE PLACE')) {
    assert(output.includes('Jwt:SigningKey uses the public default'), 'Default JWT key must emit a startup warning.');
    assert(output.includes('No account Sms provider'), 'Missing SMS settings must emit a startup warning.');
    assert(output.includes('No account Email provider'), 'Missing email settings must emit a startup warning.');
  }
  const base = 'http://127.0.0.1:5197';
  const html = await (await fetch(base + '/dashboard/users')).text();
  assert(html.includes('id="root"'));
  for (const route of ['account', 'recovery', 'login', 'password', 'overview', 'queue', 'services', 'tests', 'keys', 'users', 'roles']) {
    const response = await fetch(`${base}/dashboard/${route}`); assert.equal(response.status, 200); assert.equal(await response.text(), html);
  }
  const assets = [...html.matchAll(/\/dashboard\/assets\/index-[a-zA-Z0-9_-]+\.(?:js|css)/g)].map(match => match[0]);
  assert.equal(assets.length, 2);
  for (const path of [...assets, '/dashboard/Vazirmatn.woff2']) assert.equal((await fetch(base + path)).status, 200);
  assert.equal((await fetch(base + '/dashboard/assets/missing.js')).status, 404);
  assert.equal((await fetch(base + '/api/dashboard/users')).status, 401);
  const settings = await fetch(base + '/dashboard/default.appsettings.json');
  assert(settings.headers.get('cache-control').includes('no-store'));
  assert.equal(typeof (await settings.json()).ApiBaseUrl, 'string');
  assert.equal((await fetch(base + '/dashboard/missing.example.appsettings.json')).status, 404);
  const session = await fetch(base + '/api/dashboard/session');
  assert.equal(session.status, 200); assert((await session.json()).csrfToken);
  console.log('Compact publish smoke passed: executable without loose DLLs, 11 routes, wwwroot JS/CSS/font, uncached runtime settings and protected API.');
} finally { child.kill(); }
