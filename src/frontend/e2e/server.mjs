import { createServer } from 'node:http';
import { spawn } from 'node:child_process';
import { resolve, extname, sep } from 'node:path';
import { cp, mkdir, readFile, writeFile } from 'node:fs/promises';

const root = resolve('../..');
const backend = resolve('../backend');
const dist = resolve('dist');
const run = resolve(root, 'artifacts', 'react-e2e-' + Date.now());
const webRoot = resolve(run, 'wwwroot');
const apiOrigin = 'http://127.0.0.1:' + (process.env.DORBIT_E2E_PORT ?? '5199');
const frontendPort = Number(process.env.DORBIT_FRONTEND_E2E_PORT ?? '5300');
await mkdir(run, { recursive: true });
await cp(dist, webRoot, { recursive: true });
await writeFile(resolve(webRoot, '127.0.0.1.appsettings.json'), JSON.stringify({ ApiBaseUrl: '' }));
const destination = createServer((request, response) => { request.resume(); response.writeHead(200, { 'Content-Type': 'application/json' }); response.end('{"ok":true}'); });
await new Promise(resolve => destination.listen(0, '127.0.0.1', resolve));
const destinationPort = destination.address().port;

// A separate static frontend exercises runtime configuration and credentialed CORS without a dev proxy.
const frontend = createServer(async (request, response) => {
  const pathname = new URL(request.url, 'http://localhost').pathname;
  response.setHeader('Cache-Control', 'no-store');
  response.setHeader('Content-Security-Policy', "default-src 'self'; connect-src 'self' " + apiOrigin + "; script-src 'self'; style-src 'self'; font-src 'self'; frame-ancestors 'none'");
  if (pathname === '/dashboard/127.0.0.1.appsettings.json') {
    response.writeHead(200, { 'Content-Type': 'application/json' }); response.end(JSON.stringify({ ApiBaseUrl: apiOrigin })); return;
  }
  if (!pathname.startsWith('/dashboard')) { response.writeHead(404); response.end(); return; }
  const relative = decodeURIComponent(pathname.replace(/^\/dashboard\/?/, ''));
  const path = resolve(dist, relative || 'index.html');
  if (!path.startsWith(dist + sep)) { response.writeHead(404); response.end(); return; }
  const types = { '.html': 'text/html', '.js': 'text/javascript', '.css': 'text/css', '.json': 'application/json', '.woff2': 'font/woff2' };
  try { const body = await readFile(extname(path) ? path : resolve(dist, 'index.html')); response.writeHead(200, { 'Content-Type': types[extname(path)] ?? 'text/html' }); response.end(body); }
  catch { response.writeHead(404); response.end(); }
});
await new Promise(resolve => frontend.listen(frontendPort, '127.0.0.1', resolve));
const child = spawn('dotnet', [resolve(backend, 'bin/Debug/net10.0/Dorbit.Monitoring.dll'),
  '--contentRoot=' + backend, '--webroot=' + webRoot, '--urls=' + apiOrigin,
  '--Cors:AllowedOrigins:2=http://127.0.0.1:' + frontendPort,
  '--Users:StoragePath=' + resolve(run, 'users.db'), '--ApiKeys:StoragePath=' + resolve(run, 'api-keys.json'),
  '--Jwt:SigningKey=e2e-signing-key-not-for-production-1234567890',
  '--Providers:0:Enabled=true', '--Providers:0:Retry:Delay=00:00:00', '--Providers:0:Settings:Url=http://127.0.0.1:' + destinationPort + '/alerts',
  '--Providers:1:Enabled=false', '--Providers:2:Enabled=false', '--Checks:0:Enabled=false',
  ...['Ingestion:Grafana:Types', 'Checks:0:Settings:Types'].flatMap(key => [0, 1, 2].map(index => '--' + key + ':' + index + '=http')),
], { stdio: 'inherit', windowsHide: true });
function stop() { child.kill(); destination.close(); frontend.close(); }
process.on('SIGINT', stop); process.on('SIGTERM', stop);
child.on('exit', code => { destination.close(); frontend.close(); process.exit(code ?? 0); });
