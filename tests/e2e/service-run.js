// A local `dotnet run` of MatOS Services for the browser checks (services.js, and the link of run.js): Development, a data folder of its own in the temp
// folder, free ports (the edge and the DNS on ports of the system's choice). Its mails land as .eml files in <data>/mail (Development without an SMTP
// host); mailFor() reads the newest one to an address and gives its text, so a check can open the link of a confirmation.
const { spawn, execSync } = require('child_process');
const fs = require('fs');
const net = require('net');
const os = require('os');
const path = require('path');

const ROOT = path.resolve(__dirname, '..', '..');

function freePort() {
  return new Promise((resolve, reject) => {
    const server = net.createServer();
    server.once('error', reject);
    server.listen(0, '127.0.0.1', () => { const { port } = server.address(); server.close(() => resolve(port)); });
  });
}

// listen: the address Kestrel binds (0.0.0.0 so a MatOS in Docker reaches it through host.docker.internal); publicUrl: what the service names itself.
async function startService({ listen = '127.0.0.1', port: fixed = 0, extra = [] } = {}) {
  const port = fixed || await freePort();
  const data = fs.mkdtempSync(path.join(os.tmpdir(), 'matos-services-e2e-'));
  const base = `http://127.0.0.1:${port}`;
  const child = spawn('dotnet', [
    'run', '--project', path.join(ROOT, 'src', 'MatOS.Services'), '--no-launch-profile', '--',
    `--urls=http://${listen}:${port}`, `--Services:DataPath=${data}`, `--Services:PublicUrl=${base}`, '--Services:ListenAddress=127.0.0.1',
    '--Services:Edge:HttpsPort=0', '--Services:Edge:HttpPort=0', '--Services:Dns:Port=0', '--Logging:LogLevel:Default=Warning', ...extra,
  ], { cwd: ROOT, env: { ...process.env, ASPNETCORE_ENVIRONMENT: 'Development', DOTNET_ENVIRONMENT: 'Development' }, stdio: ['ignore', 'pipe', 'pipe'] });
  let log = '';
  child.stdout.on('data', d => { log += d; });
  child.stderr.on('data', d => { log += d; });
  const stop = async () => {
    try {
      if (process.platform === 'win32') { execSync(`taskkill /PID ${child.pid} /T /F`, { stdio: 'ignore' }); } else { child.kill('SIGTERM'); }
    } catch { /* gone already */ }
    // the database may still be open for a moment
    for (let i = 0; i < 10 && fs.existsSync(data); i++) {
      await new Promise(r => setTimeout(r, 300));
      try { fs.rmSync(data, { recursive: true, force: true }); } catch { /* try again */ }
    }
  };
  const until = Date.now() + 180000;
  while (Date.now() < until) {
    if (child.exitCode !== null) { throw new Error('the service stopped:\n' + log); }
    try {
      const r = await fetch(base + '/healthz');
      if (r.ok) { return { base, port, data, stop, mail: path.join(data, 'mail') }; }
    } catch { /* not yet */ }
    await new Promise(r => setTimeout(r, 500));
  }
  await stop();
  throw new Error('the service did not answer in time:\n' + log);
}

// The text of an .eml of System.Net.Mail's pickup folder (the body base64 or quoted-printable).
function bodyOf(eml) {
  const split = eml.indexOf('\r\n\r\n');
  const head = eml.slice(0, split);
  const body = eml.slice(split + 4);
  if (/content-transfer-encoding:\s*base64/i.test(head)) { return Buffer.from(body.replace(/\s+/g, ''), 'base64').toString('utf8'); }
  if (/content-transfer-encoding:\s*quoted-printable/i.test(head)) {
    return Buffer.from(body.replace(/=\r?\n/g, '').replace(/=([0-9A-F]{2})/gi, (_, h) => String.fromCharCode(parseInt(h, 16))), 'latin1').toString('utf8');
  }
  return body;
}

// Waits for a mail to <to> whose subject contains <subject>, newer than <since> (ms); returns its text.
async function mailFor(folder, to, subject, since = 0, timeout = 15000) {
  const until = Date.now() + timeout;
  while (Date.now() < until) {
    if (fs.existsSync(folder)) {
      const files = fs.readdirSync(folder).map(f => path.join(folder, f)).filter(f => fs.statSync(f).mtimeMs >= since)
        .sort((a, b) => fs.statSync(b).mtimeMs - fs.statSync(a).mtimeMs);
      for (const file of files) {
        const eml = fs.readFileSync(file, 'utf8');
        const head = eml.slice(0, eml.indexOf('\r\n\r\n'));
        if (new RegExp('^To:.*' + to.replace(/[.*+?^${}()|[\]\\]/g, '\\$&'), 'mi').test(head) && head.includes(subject)) { return bodyOf(eml); }
      }
    }
    await new Promise(r => setTimeout(r, 300));
  }
  throw new Error(`no mail "${subject}" to ${to} arrived`);
}

// A code of an authenticator app (RFC 6238: HMAC-SHA1, six digits, 30 seconds) for a Base32 secret.
function totp(secret, time = Date.now()) {
  const alphabet = 'ABCDEFGHIJKLMNOPQRSTUVWXYZ234567';
  let bits = '';
  for (const c of secret.replace(/\s+/g, '').toUpperCase()) { bits += alphabet.indexOf(c).toString(2).padStart(5, '0'); }
  const key = Buffer.from(bits.match(/.{8}/g).map(b => parseInt(b, 2)));
  const counter = Buffer.alloc(8);
  counter.writeBigUInt64BE(BigInt(Math.floor(time / 30000)));
  const hash = require('crypto').createHmac('sha1', key).update(counter).digest();
  const offset = hash[hash.length - 1] & 15;
  return String((hash.readUInt32BE(offset) & 0x7fffffff) % 1000000).padStart(6, '0');
}

module.exports = { startService, mailFor, totp, freePort, ROOT };
