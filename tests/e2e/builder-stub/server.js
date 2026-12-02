// A stand-in for MatAi in the browser checks of the App Builder (run.js, MATOS_E2E_ONLY=builder): an app of the platform contract that provides ai.openai
// exactly as MatAi does (GET /api, PUT/DELETE /api/bindings/ai.openai/<consumer> with MAT_API_KEY, a binding is MATAI_URL/MATAI_KEY/MATAI_MODEL), and a
// /v1/chat/completions that streams canned answers in the App Builder's format instead of asking a model:
//   - a plan, an answer, a slow answer (Stop), a new app refused and failing its smoke test, a change (see answerFor);
// No dependency: node:http only. Never use it for anything but a test.
import http from 'node:http';
import crypto from 'node:crypto';

const PORT = Number(process.env.PORT || 8080);
const API_KEY = process.env.MAT_API_KEY || '';
const MODEL_KEY = 'stub-' + crypto.randomBytes(12).toString('hex');
let calls = 0;

const definition = {
  contract: 2,
  app: { id: 'aistub', name: 'AI stub', description: 'Plays MatAi for the App Builder checks.', version: '1.0.0', home: '/' },
  auth: { apiKey: true },
  pages: [],
  state: [],
  configure: [],
  actions: [],
  provides: [{ capability: 'ai.openai', version: 1, label: 'AI (stub)' }],
  consumes: [],
};

const icon = '<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 128 128"><rect width="128" height="128" rx="28" fill="#2f855a"/><path d="M40 64h48M64 40v48" stroke="#ffffff" stroke-width="10" stroke-linecap="round" fill="none"/></svg>';
const dockerfile = 'FROM nginxinc/nginx-unprivileged:1.27-alpine\nCOPY site/ /usr/share/nginx/html/\nEXPOSE 8080\n';
const page = word => `<!DOCTYPE html>\n<html lang="en">\n<head><meta charset="utf-8"><title>Stub page</title><link rel="icon" href="/icon.svg"></head>\n<body><h1>${word}</h1></body>\n</html>\n`;
const manifest = summary => JSON.stringify({
  name: 'Stub Page', tagline: 'A page of the checks', description: 'A static page.', category: 'Tools', accent: '#2f855a', stack: 'static', port: 8080, dataPath: '/data',
  healthPath: '/healthz',
  options: [{ key: 'GREETING', label: 'Greeting', type: 'text', default: 'Hello', help: 'Not read by a static page; it is there for the checks.' }],
  volumes: [{ name: 'notes', path: '/notes', label: 'Notes' }],
  companions: [],
  summary,
});
const file = (path, content) => `<<<FILE ${path}\n${content}${content.endsWith('\n') ? '' : '\n'}FILE>>>\n`;

// What the stub is asked, by the instructions (the system message) and the person's side (the user message). Each answer is canned:
//   - a plan: a reply with a question of two suggested answers (streamed slowly, so the page shows it live);
//   - a question: a reply with a suggestion to build; a question with SLOW in it is answered very slowly (the check stops it);
//   - a new app: a static page WITHOUT icon.svg and WITHOUT site/healthz: MatOS refuses it (the icon), then the smoke test fails (the health path), so both fixes run;
//   - a change: the page says what the request names ("say Version two").
function answerFor(system, text) {
  if (system.includes('# The task: plan a new app')) {
    return { slow: 80, text: '<<<REPLY\nI would build one page that says which version it is:\n\n- the start page with the word\n- an icon\n\nIt keeps nothing.\nREPLY>>>\n'
      + '<<<QUESTION How should the page greet?\n- Plainly\n- With a big heading\nQUESTION>>>\n' };
  }

  if (system.includes('# The task: answer a question')) {
    if (text.includes('SLOW')) {
      return { slow: 1500, text: '<<<REPLY\n' + 'This answer takes a long time to write. '.repeat(20) + '\nREPLY>>>\n' };
    }

    return { slow: 40, text: '<<<REPLY\nThe text of the page is in `site/index.html`.\n\n- Change the heading there.\nREPLY>>>\n<<<SUGGEST Make the page say Version two.>>>\n' };
  }

  if (text.includes('MatOS refused the source')) {
    return { text: `<<<MANIFEST\n${manifest('Fixed.')}\nMANIFEST>>>\n` + file('icon.svg', icon) + file('site/icon.svg', icon) };
  }

  if (text.includes('The log of the app when MatOS started it')) {
    return { text: `<<<MANIFEST\n${manifest('Fixed.')}\nMANIFEST>>>\n` + file('site/healthz', 'ok') };
  }

  if (text.includes('The change the person asks for')) {
    const asked = text.slice(text.lastIndexOf('The change the person asks for'));
    const word = (asked.match(/say (Version \w+)/) || [null, 'Version two'])[1];
    const remembered = text.includes('The conversation so far') ? ' (I remember the conversation.)' : '';
    return { text: `Here is the change.\n<<<MANIFEST\n${manifest(`The page says ${word} now.${remembered}`)}\nMANIFEST>>>\n` + file('site/index.html', page(word)) };
  }

  const planned = text.includes('Their answers to your questions') ? ' as planned, with your answers' : '';
  return { text: `<<<MANIFEST\n${manifest(`Built a static page that says Version one${planned}.`)}\nMANIFEST>>>\n`
    + file('Dockerfile', dockerfile) + file('.dockerignore', 'README.md\n') + file('README.md', '# Stub Page\n\nA page of the checks.\n') + file('site/index.html', page('Version one')) };
}

function json(res, status, body) {
  res.writeHead(status, { 'Content-Type': 'application/json' });
  res.end(JSON.stringify(body));
}

function keyOk(req) {
  const given = Buffer.from(String(req.headers['x-api-key'] || ''));
  const want = Buffer.from(API_KEY);
  return API_KEY.length > 0 && given.length === want.length && crypto.timingSafeEqual(given, want);
}

function body(req) {
  return new Promise(resolve => {
    const chunks = [];
    req.on('data', c => chunks.push(c));
    req.on('end', () => resolve(Buffer.concat(chunks).toString('utf8')));
  });
}

const server = http.createServer(async (req, res) => {
  const url = new URL(req.url, 'http://stub');
  if (req.method === 'GET' && (url.pathname === '/healthz' || url.pathname === '/api/health')) {
    return json(res, 200, { status: 'ok', app: 'aistub', version: '1.0.0', time: new Date().toISOString(), checks: [] });
  }

  if (req.method === 'GET' && url.pathname === '/api') {
    return json(res, 200, definition);
  }

  if (req.method === 'GET' && url.pathname === '/') {
    res.writeHead(200, { 'Content-Type': 'text/plain' });
    return res.end(`AI stub: ${calls} call(s).`);
  }

  const binding = url.pathname.match(/^\/api\/bindings\/ai\.openai\/([a-z0-9-]+)$/);
  if (binding) {
    if (!keyOk(req)) { return json(res, 401, { error: 'key' }); }
    if (req.method === 'DELETE') { res.writeHead(204); return res.end(); }
    const request = JSON.parse((await body(req)) || '{}');
    const self = (request.provider && request.provider.internalUrl) || `http://localhost:${PORT}`;
    return json(res, 200, { variables: { MATAI_URL: self.replace(/\/$/, '') + '/v1', MATAI_KEY: MODEL_KEY, MATAI_MODEL: 'stub' } });
  }

  if (req.method === 'GET' && url.pathname === '/v1/models') {
    if (req.headers.authorization !== 'Bearer ' + MODEL_KEY) { return json(res, 401, { error: { message: 'Invalid key.', code: 'invalid_api_key' } }); }
    return json(res, 200, { object: 'list', data: [{ id: 'stub', object: 'model' }, { id: 'stub-large', object: 'model' }] });
  }

  if (req.method === 'POST' && url.pathname === '/v1/chat/completions') {
    if (req.headers.authorization !== 'Bearer ' + MODEL_KEY) { return json(res, 401, { error: { message: 'Invalid key.', code: 'invalid_api_key' } }); }
    const request = JSON.parse((await body(req)) || '{}');
    calls++;
    const last = (request.messages || []).filter(m => m.role === 'user').map(m => m.content).pop() || '';
    const system = (request.messages || []).filter(m => m.role === 'system').map(m => m.content).join('\n');
    const { text, slow } = answerFor(system, last);
    const step = slow ? 12 : 120;
    let closed = false;
    req.on('close', () => { closed = true; });
    res.writeHead(200, { 'Content-Type': 'text/event-stream', 'Cache-Control': 'no-cache' });
    for (let i = 0; i < text.length && !closed; i += step) {
      res.write(`data: ${JSON.stringify({ choices: [{ index: 0, delta: { content: text.slice(i, i + step) } }] })}\n\n`);
      await new Promise(r => setTimeout(r, slow || 5));
    }

    res.write(`data: ${JSON.stringify({ choices: [{ index: 0, delta: {}, finish_reason: 'stop' }] })}\n\n`);
    res.write(`data: ${JSON.stringify({ choices: [], usage: { prompt_tokens: 1000, completion_tokens: 200, total_tokens: 1200 } })}\n\n`);
    res.write('data: [DONE]\n\n');
    return res.end();
  }

  json(res, 404, { error: 'not found' });
});

server.listen(PORT, '0.0.0.0');
process.on('SIGTERM', () => server.close(() => process.exit(0)));
