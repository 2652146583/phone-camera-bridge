// Run while the .NET bridge is listening. Exercises the WebRTC signaling relay.
'use strict';

const assert = require('node:assert/strict');
const https = require('node:https');

async function connect(url) {
  const socket = new WebSocket(url);
  const messages = [];
  const waiters = [];
  socket.addEventListener('message', event => {
    const data = JSON.parse(event.data);
    const index = waiters.findIndex(waiter => waiter.predicate(data));
    if (index >= 0) waiters.splice(index, 1)[0].resolve(data);
    else messages.push(data);
  });
  await new Promise((resolve, reject) => {
    socket.addEventListener('open', resolve, { once: true });
    socket.addEventListener('error', () => reject(new Error('WebSocket failed')), { once: true });
  });
  return {
    socket,
    next(predicate) {
      const index = messages.findIndex(predicate);
      if (index >= 0) return Promise.resolve(messages.splice(index, 1)[0]);
      return new Promise((resolve, reject) => {
        const waiter = { predicate, resolve };
        waiters.push(waiter);
        setTimeout(() => {
          const i = waiters.indexOf(waiter);
          if (i >= 0) { waiters.splice(i, 1); reject(new Error('Signal timed out')); }
        }, 3000);
      });
    }
  };
}

async function main() {
  const dashboard = await (await fetch('http://127.0.0.1:8765/')).text();
  const match = dashboard.match(/https:\/\/[^"<> ]+\/send\?token=[A-Za-z0-9_-]+/);
  assert.ok(match);
  const phoneUrl = new URL(match[0]);
  const viewer = await connect('ws://127.0.0.1:8765/signal');
  const welcome = await viewer.next(data => data.type === 'welcome');
  assert.equal(welcome.senderReady, false);
  assert.ok(welcome.viewerId);

  const senderUrl = new URL('/signal' + phoneUrl.search, phoneUrl);
  senderUrl.protocol = 'wss:';
  process.env.NODE_TLS_REJECT_UNAUTHORIZED = '0';
  const sender = await connect(senderUrl);
  await viewer.next(data => data.type === 'sender-ready');
  viewer.socket.send(JSON.stringify({ type: 'offer', description: { type: 'offer', sdp: 'test-offer' } }));
  const offer = await sender.next(data => data.type === 'offer');
  assert.equal(offer.viewerId, welcome.viewerId);
  assert.equal(offer.description.sdp, 'test-offer');
  sender.socket.send(JSON.stringify({ type: 'answer', viewerId: welcome.viewerId, description: { type: 'answer', sdp: 'test-answer' } }));
  const answer = await viewer.next(data => data.type === 'answer');
  assert.equal(answer.description.sdp, 'test-answer');
  const state = await (await fetch('http://127.0.0.1:8765/status')).json();
  assert.equal(state.webrtcViewers, 1);
  assert.equal(state.active, true);
  sender.socket.close();
  viewer.socket.close();
  console.log('WebRTC signaling smoke test passed.');
}

main().catch(error => { console.error(error); process.exitCode = 1; });
