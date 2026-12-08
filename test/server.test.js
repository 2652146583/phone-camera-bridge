'use strict';

const test = require('node:test');
const assert = require('node:assert/strict');
const http = require('node:http');
const { once } = require('node:events');
const { createHandlers } = require('../server');

test('phone authentication, JPEG upload, local status, and OBS stream', async () => {
  const handlers = createHandlers({ ip: '192.168.1.2', phonePort: 8443, obsPort: 8765, authToken: 'test-token' });
  const phone = http.createServer(handlers.phone).listen(0, '127.0.0.1');
  const local = http.createServer(handlers.local).listen(0, '127.0.0.1');
  await Promise.all([once(phone, 'listening'), once(local, 'listening')]);
  const phoneBase = `http://127.0.0.1:${phone.address().port}`;
  const localBase = `http://127.0.0.1:${local.address().port}`;
  const abort = new AbortController();
  try {
    assert.equal((await fetch(`${phoneBase}/send`)).status, 403);
    assert.equal((await fetch(`${phoneBase}/send?token=test-token`)).status, 200);
    assert.equal((await fetch(`${localBase}/obs`)).status, 200);
    assert.equal((await fetch(`${localBase}/status`).then(r => r.json())).active, false);

    const stream = await fetch(`${localBase}/stream`, { signal: abort.signal });
    assert.match(stream.headers.get('content-type'), /multipart\/x-mixed-replace/);
    const frame = Buffer.from([0xff, 0xd8, 0xff, 0xd9]);
    assert.equal((await fetch(`${phoneBase}/frame?token=test-token`, { method: 'POST', body: frame })).status, 200);
    const chunk = (await stream.body.getReader().read()).value;
    assert.ok(Buffer.from(chunk).includes(frame));
    const status = await fetch(`${localBase}/status`).then(r => r.json());
    assert.equal(status.active, true);
    assert.equal(status.frameCount >= 1, true);
    assert.equal((await fetch(`${phoneBase}/frame?token=test-token`, { method: 'POST', body: Buffer.from('bad') })).status, 415);
  } finally {
    abort.abort();
    phone.closeAllConnections();
    local.closeAllConnections();
    phone.close();
    local.close();
  }
});
