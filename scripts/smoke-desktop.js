// Run while the .NET bridge is listening. This verifies the packaged HTTP/HTTPS flow.
'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const http = require('node:http');
const https = require('node:https');
const path = require('node:path');

function request(url, options = {}, body) {
  return new Promise((resolve, reject) => {
    const agent = url.protocol === 'https:' ? https : http;
    const req = agent.request(url, { rejectUnauthorized: false, timeout: 4000, ...options }, res => {
      const chunks = [];
      res.on('data', chunk => chunks.push(chunk));
      res.on('end', () => resolve({ status: res.statusCode, body: Buffer.concat(chunks) }));
    });
    req.on('error', reject);
    req.on('timeout', () => req.destroy(new Error('Request timed out')));
    req.end(body);
  });
}

async function main() {
  const dashboard = await request(new URL('http://127.0.0.1:8765/'));
  assert.equal(dashboard.status, 200);
  const match = dashboard.body.toString().match(/https:\/\/[^"<> ]+\/send\?token=[A-Za-z0-9_-]+/);
  assert.ok(match, 'desktop page should contain phone URL');
  const phone = new URL(match[0]);
  const sender = await request(phone);
  assert.equal(sender.status, 200);
  assert.match(sender.body.toString(), /开始发送/);

  const frameUrl = new URL('/frame' + phone.search, phone);
  const frame = fs.readFileSync(path.join(__dirname, '..', 'test', 'fixture.jpg'));
  const upload = await request(frameUrl, { method: 'POST', headers: { 'Content-Type': 'image/jpeg' } }, frame);
  assert.equal(upload.status, 200);

  const status = await request(new URL('http://127.0.0.1:8765/status'));
  const data = JSON.parse(status.body);
  assert.equal(data.active, true);
  assert.ok(data.frameCount >= 1);

  const snapshot = await request(new URL('http://127.0.0.1:8765/snapshot'));
  assert.equal(snapshot.status, 200);
  assert.deepEqual(snapshot.body, frame);

  const stream = await new Promise((resolve, reject) => {
    const req = http.get('http://127.0.0.1:8765/stream', res => {
      const chunks = [];
      res.on('data', chunk => {
        chunks.push(chunk);
        if (Buffer.concat(chunks).includes(frame)) {
          res.destroy();
          resolve(Buffer.concat(chunks));
        }
      });
    });
    req.setTimeout(4000, () => req.destroy(new Error('Stream timed out')));
    req.on('error', reject);
  });
  assert.ok(stream.includes(Buffer.from('--camera-frame')));
  assert.ok(stream.includes(frame));
  console.log('Desktop bridge smoke test passed.');
}

main().catch(error => { console.error(error); process.exitCode = 1; });
