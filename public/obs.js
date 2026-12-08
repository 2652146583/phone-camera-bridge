'use strict';

const video = document.getElementById('video');
const fallback = document.getElementById('fallback');
const message = document.getElementById('message');
let socket = null;
let pc = null;
let viewerId = null;
let pendingCandidates = [];
let playing = false;
let offerStartedAt = 0;

function showWaiting(text = '等待手机画面…') {
  if (playing) return;
  message.textContent = text;
  message.style.display = 'grid';
  video.style.display = 'none';
}

function send(value) {
  if (socket?.readyState === WebSocket.OPEN) socket.send(JSON.stringify(value));
}

function closePeer() {
  playing = false;
  pc?.close();
  pc = null;
  video.pause();
  video.srcObject = null;
  video.style.display = 'none';
  pendingCandidates = [];
}

async function startPeer() {
  if (!viewerId || !('RTCPeerConnection' in window) || pc) return;
  const current = new RTCPeerConnection({ iceServers: [] });
  pc = current;
  offerStartedAt = Date.now();
  current.addTransceiver('video', { direction: 'recvonly' });
  current.onicecandidate = event => {
    if (event.candidate) send({ type: 'candidate', viewerId, candidate: event.candidate });
  };
  current.ontrack = async event => {
    video.srcObject = event.streams[0] || new MediaStream([event.track]);
    try { await video.play(); }
    catch { showWaiting('无法自动播放画面，请刷新 OBS 浏览器来源。'); }
  };
  current.onconnectionstatechange = () => {
    if (current.connectionState === 'failed') {
      closePeer();
      showWaiting('连接中断，正在重试…');
      setTimeout(startPeer, 1000);
    } else if (current.connectionState === 'disconnected') {
      setTimeout(() => {
        if (pc === current && current.connectionState === 'disconnected') {
          closePeer();
          setTimeout(startPeer, 500);
        }
      }, 3000);
    }
  };
  try {
    await current.setLocalDescription(await current.createOffer());
    send({ type: 'offer', viewerId, description: current.localDescription });
  } catch (error) {
    closePeer();
    showWaiting('WebRTC 启动失败：' + error.message);
  }
}

async function answerReceived(description) {
  if (!pc || !description) return;
  try {
    await pc.setRemoteDescription(description);
    for (const candidate of pendingCandidates) await pc.addIceCandidate(candidate);
    pendingCandidates = [];
  } catch (error) {
    closePeer();
    showWaiting('视频协商失败：' + error.message);
  }
}

async function candidateReceived(candidate) {
  if (!pc || !candidate) return;
  if (!pc.remoteDescription) { pendingCandidates.push(candidate); return; }
  try { await pc.addIceCandidate(candidate); } catch {}
}

function connectSignal() {
  const url = new URL('/signal', location.href);
  url.protocol = location.protocol === 'https:' ? 'wss:' : 'ws:';
  socket = new WebSocket(url);
  socket.onmessage = event => {
    try {
      const data = JSON.parse(event.data);
      if (data.type === 'welcome') {
        viewerId = data.viewerId;
        if (data.senderReady) startPeer();
      } else if (data.type === 'sender-ready') {
        closePeer();
        startPeer();
      } else if (data.type === 'sender-gone') {
        closePeer();
        showWaiting();
      } else if (data.type === 'answer') answerReceived(data.description);
      else if (data.type === 'candidate') candidateReceived(data.candidate);
      else if (data.type === 'mirror') video.style.transform = data.value ? 'scaleX(-1)' : '';
      else if (data.type === 'bye') { closePeer(); setTimeout(startPeer, 500); }
    } catch {}
  };
  socket.onclose = () => {
    closePeer();
    viewerId = null;
    showWaiting('连接接收端中…');
    setTimeout(connectSignal, 1000);
  };
}

video.addEventListener('playing', () => {
  playing = true;
  video.style.display = 'block';
  fallback.style.display = 'none';
  message.style.display = 'none';
});
video.addEventListener('ended', () => { playing = false; showWaiting(); });

async function update() {
  try {
    const data = await (await fetch('/status', { cache: 'no-store' })).json();
    if (playing) return;
    if (data.active && Date.now() - offerStartedAt > 4000) {
      if (!fallback.src) fallback.src = '/stream';
      fallback.style.display = 'block';
      message.style.display = 'none';
    } else if (!data.active) {
      fallback.style.display = 'none';
      showWaiting();
    }
  } catch { showWaiting('接收端已断开'); }
}

connectSignal();
update();
setInterval(update, 1000);
