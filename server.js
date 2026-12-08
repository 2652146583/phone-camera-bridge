'use strict';

const fs = require('node:fs');
const http = require('node:http');
const https = require('node:https');
const os = require('node:os');
const path = require('node:path');
const crypto = require('node:crypto');

const ROOT = __dirname;
const MAX_FRAME_BYTES = 4 * 1024 * 1024;
function persistentToken() {
  const folder = path.join(process.env.LOCALAPPDATA || path.join(ROOT, '.local'), 'PhoneCameraBridge');
  const filename = path.join(folder, 'pairing-token.txt');
  fs.mkdirSync(folder, { recursive: true });
  if (fs.existsSync(filename)) {
    const existing = fs.readFileSync(filename, 'utf8').trim();
    if (/^[A-Za-z0-9_-]{24,128}$/.test(existing)) return existing;
  }
  const value = crypto.randomBytes(24).toString('base64url');
  fs.writeFileSync(filename, value, { mode: 0o600 });
  return value;
}
const streams = new Set();
let latestFrame = null;
let lastFrameAt = 0;
let frameCount = 0;
let senderAddress = null;

function json(res, code, data) {
  const body = JSON.stringify(data);
  res.writeHead(code, { 'Content-Type': 'application/json; charset=utf-8', 'Content-Length': Buffer.byteLength(body), 'Cache-Control': 'no-store' });
  res.end(body);
}

function page(res, filename, replacements = {}) {
  let body = fs.readFileSync(path.join(ROOT, 'public', filename), 'utf8');
  for (const [key, value] of Object.entries(replacements)) body = body.replaceAll(`{{${key}}}`, String(value));
  res.writeHead(200, { 'Content-Type': 'text/html; charset=utf-8', 'Cache-Control': 'no-store', 'X-Content-Type-Options': 'nosniff' });
  res.end(body);
}

function script(res, filename) {
  const body = fs.readFileSync(path.join(ROOT, 'public', filename));
  res.writeHead(200, { 'Content-Type': 'text/javascript; charset=utf-8', 'Content-Length': body.length, 'Cache-Control': 'no-store' });
  res.end(body);
}

function writeFrame(res, frame) {
  if (res.destroyed || res.writableNeedDrain) return;
  res.write(`--camera-frame\r\nContent-Type: image/jpeg\r\nContent-Length: ${frame.length}\r\n\r\n`);
  res.write(frame);
  res.write('\r\n');
}

function handleStream(req, res) {
  res.writeHead(200, {
    'Content-Type': 'multipart/x-mixed-replace; boundary=camera-frame',
    'Cache-Control': 'no-store, no-cache, must-revalidate',
    'Connection': 'keep-alive',
    'X-Content-Type-Options': 'nosniff'
  });
  res.flushHeaders();
  streams.add(res);
  if (latestFrame && Date.now() - lastFrameAt < 3000) writeFrame(res, latestFrame);
  req.on('close', () => streams.delete(res));
}

function handleFrame(req, res) {
  const declared = Number(req.headers['content-length']);
  if (Number.isFinite(declared) && declared > MAX_FRAME_BYTES) {
    req.resume();
    return json(res, 413, { error: 'Frame exceeds 4 MB' });
  }
  const chunks = [];
  let size = 0;
  let tooLarge = false;
  req.on('data', chunk => {
    if (tooLarge) return;
    size += chunk.length;
    if (size > MAX_FRAME_BYTES) {
      tooLarge = true;
      chunks.length = 0;
    } else chunks.push(chunk);
  });
  req.on('end', () => {
    if (tooLarge) return json(res, 413, { error: 'Frame exceeds 4 MB' });
    const frame = Buffer.concat(chunks);
    if (frame.length < 4 || frame[0] !== 0xff || frame[1] !== 0xd8 || frame.at(-2) !== 0xff || frame.at(-1) !== 0xd9) {
      return json(res, 415, { error: 'JPEG image required' });
    }
    latestFrame = frame;
    lastFrameAt = Date.now();
    frameCount += 1;
    senderAddress = req.socket.remoteAddress;
    for (const stream of streams) writeFrame(stream, frame);
    json(res, 200, { ok: true });
  });
}

function createHandlers({ ip, phonePort, obsPort, authToken = persistentToken() }) {
  const phoneUrl = `https://${ip}:${phonePort}/send?token=${authToken}`;
  const obsUrl = `http://127.0.0.1:${obsPort}/obs`;
  const phone = (req, res) => {
    let url;
    try { url = new URL(req.url, `https://${ip}:${phonePort}`); } catch { return json(res, 400, { error: 'Bad URL' }); }
    res.setHeader('Referrer-Policy', 'no-referrer');
    if (req.method === 'GET' && url.pathname === '/send.js') return script(res, 'send.js');
    if (url.searchParams.get('token') !== authToken) return json(res, 403, { error: 'Invalid link' });
    if (req.method === 'GET' && url.pathname === '/send') return page(res, 'send.html');
    if (req.method === 'POST' && url.pathname === '/frame') return handleFrame(req, res);
    json(res, 404, { error: 'Not found' });
  };
  const local = (req, res) => {
    let url;
    try { url = new URL(req.url, obsUrl); } catch { return json(res, 400, { error: 'Bad URL' }); }
    if (req.method !== 'GET') return json(res, 405, { error: 'Method not allowed' });
    if (url.pathname === '/') return page(res, 'index.html', { PHONE_URL: phoneUrl, OBS_URL: obsUrl });
    if (url.pathname === '/obs') return page(res, 'obs.html');
    if (url.pathname === '/obs.js') return script(res, 'obs.js');
    if (url.pathname === '/stream') return handleStream(req, res);
    if (url.pathname === '/status') return json(res, 200, { active: Date.now() - lastFrameAt < 3000, lastFrameAt, frameCount, senderAddress, viewers: streams.size });
    json(res, 404, { error: 'Not found' });
  };
  return { phone, local, phoneUrl, obsUrl };
}

function start() {
  const ip = process.env.PHONE_CAMERA_IP;
  const phonePort = Number(process.env.PHONE_CAMERA_PORT || 8443);
  const obsPort = Number(process.env.PHONE_CAMERA_OBS_PORT || 8765);
  const certPath = path.join(ROOT, '.local', 'phone-camera.pfx');
  const metaPath = path.join(ROOT, '.local', 'cert-info.json');
  if (!ip || !fs.existsSync(certPath) || !fs.existsSync(metaPath)) {
    console.error('Run .\\Start-Bridge.ps1 in PowerShell first to create the local HTTPS certificate.');
    process.exitCode = 1;
    return;
  }
  const meta = JSON.parse(fs.readFileSync(metaPath, 'utf8').replace(/^\uFEFF/, ''));
  if (meta.ip !== ip) throw new Error('Certificate IP differs from current IP. Run Start-Bridge.ps1 again.');
  const handlers = createHandlers({ ip, phonePort, obsPort });
  const localServer = http.createServer(handlers.local);
  const phoneServer = https.createServer({ pfx: fs.readFileSync(certPath), passphrase: meta.password }, handlers.phone);
  phoneServer.listen(phonePort, '0.0.0.0', () => {
    localServer.listen(obsPort, '127.0.0.1', () => {
      console.log(`Desktop: http://127.0.0.1:${obsPort}/`);
      console.log(`Phone:   ${handlers.phoneUrl}`);
      console.log(`OBS:     ${handlers.obsUrl}`);
      console.log('Keep this terminal open while using the camera.');
    });
  });
  for (const server of [localServer, phoneServer]) server.on('error', error => { console.error(error.message); process.exitCode = 1; });
}

if (require.main === module) start();
module.exports = { createHandlers, MAX_FRAME_BYTES };
