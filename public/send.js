'use strict';

const preview = document.getElementById('preview');
const canvas = document.getElementById('canvas');
const ctx = canvas.getContext('2d', { alpha: false });
const status = document.getElementById('status');
const mode = document.getElementById('mode');
const token = new URL(location.href).searchParams.get('token');
const peers = new Map();
const pendingCandidates = new Map();
let cameraStream = null;
let socket = null;
let running = false;
let runId = 0;
let facing = 'environment';
let sent = 0;
let wakeLock = null;

const wait = ms => new Promise(resolve => setTimeout(resolve, ms));
const setStatus = text => { status.textContent = text; };
const signal = message => { if (socket?.readyState === WebSocket.OPEN) socket.send(JSON.stringify(message)); };

async function camera() {
  if (!navigator.mediaDevices?.getUserMedia)
    throw new Error('浏览器没有提供摄像头权限。请确认 HTTPS 地址和摄像头授权。');
  if (cameraStream) cameraStream.getTracks().forEach(track => track.stop());
  const max = Number(document.getElementById('width').value);
  cameraStream = await navigator.mediaDevices.getUserMedia({
    audio: false,
    video: {
      facingMode: { ideal: facing },
      width: { ideal: max },
      height: { ideal: Math.round(max * 9 / 16) },
      frameRate: { ideal: Number(document.getElementById('fps').value), max: 30 }
    }
  });
  preview.srcObject = cameraStream;
  await preview.play();
}

async function keepAwake() {
  if ('wakeLock' in navigator && document.visibilityState === 'visible') {
    try { wakeLock = await navigator.wakeLock.request('screen'); } catch {}
  }
}

async function captureJpeg(max, quality) {
  if (!cameraStream || preview.readyState < HTMLMediaElement.HAVE_CURRENT_DATA) return null;
  const scale = Math.min(1, max / Math.max(preview.videoWidth, preview.videoHeight));
  canvas.width = Math.max(1, Math.round(preview.videoWidth * scale));
  canvas.height = Math.max(1, Math.round(preview.videoHeight * scale));
  ctx.save();
  if (document.getElementById('mirror').checked) { ctx.translate(canvas.width, 0); ctx.scale(-1, 1); }
  ctx.drawImage(preview, 0, 0, canvas.width, canvas.height);
  ctx.restore();
  return await new Promise(resolve => canvas.toBlob(resolve, 'image/jpeg', quality));
}

async function postFrame(blob) {
  const response = await fetch('/frame?token=' + encodeURIComponent(token), {
    method: 'POST', headers: { 'Content-Type': 'image/jpeg' }, body: blob, cache: 'no-store'
  });
  if (!response.ok) throw new Error('传输失败：HTTP ' + response.status);
}

async function thumbnailLoop(id) {
  while (running && id === runId && mode.value === 'webrtc') {
    try {
      const blob = await captureJpeg(480, 0.5);
      if (blob && running && id === runId) await postFrame(blob);
    } catch { /* The real-time track can continue if a preview frame fails. */ }
    await wait(1000);
  }
}

async function jpegLoop(id) {
  let lastReport = performance.now();
  let reportCount = 0;
  while (running && id === runId && mode.value === 'mjpeg') {
    const started = performance.now();
    try {
      if (document.visibilityState !== 'visible') { await wait(300); continue; }
      const blob = await captureJpeg(Number(document.getElementById('width').value), 0.62);
      if (!blob || !running || id !== runId) { await wait(100); continue; }
      await postFrame(blob);
      sent++;
      reportCount++;
      if (performance.now() - lastReport > 2000) {
        const fps = Math.round(reportCount * 1000 / (performance.now() - lastReport));
        setStatus(`兼容模式 · 实际 ${fps} FPS · 已发送 ${sent} 帧`);
        lastReport = performance.now();
        reportCount = 0;
      }
    } catch (error) {
      setStatus(error.message + '；正在重试…');
      await wait(1000);
    }
    await wait(Math.max(0, 1000 / Number(document.getElementById('fps').value) - (performance.now() - started)));
  }
}

function closePeer(id) {
  peers.get(id)?.pc.close();
  peers.delete(id);
  pendingCandidates.delete(id);
}

async function offerReceived(message) {
  const id = message.viewerId;
  if (!id || !message.description || !cameraStream || !running) return;
  closePeer(id);
  const pc = new RTCPeerConnection({ iceServers: [] });
  const track = cameraStream.getVideoTracks()[0];
  const sender = pc.addTrack(track, cameraStream);
  peers.set(id, { pc, sender });
  pc.onicecandidate = event => { if (event.candidate) signal({ type: 'candidate', viewerId: id, candidate: event.candidate }); };
  pc.onconnectionstatechange = () => {
    if (pc.connectionState === 'connected') setStatus('WebRTC 已连接 · 正在实时传输画面');
    if (pc.connectionState === 'failed') { closePeer(id); signal({ type: 'bye', viewerId: id }); }
  };
  try {
    await pc.setRemoteDescription(message.description);
    for (const candidate of pendingCandidates.get(id) || []) await pc.addIceCandidate(candidate);
    pendingCandidates.delete(id);
    await pc.setLocalDescription(await pc.createAnswer());
    signal({ type: 'answer', viewerId: id, description: pc.localDescription });
    signal({ type: 'mirror', viewerId: id, value: document.getElementById('mirror').checked });
  } catch (error) {
    closePeer(id);
    setStatus('WebRTC 协商失败：' + error.message);
  }
}

async function candidateReceived(message) {
  const id = message.viewerId;
  if (!id || !message.candidate) return;
  const peer = peers.get(id);
  if (peer?.pc.remoteDescription) {
    try { await peer.pc.addIceCandidate(message.candidate); } catch {}
  } else {
    const pending = pendingCandidates.get(id) || [];
    pending.push(message.candidate);
    pendingCandidates.set(id, pending);
  }
}

function connectSignal(id) {
  if (!running || id !== runId || mode.value !== 'webrtc') return;
  const url = new URL('/signal?token=' + encodeURIComponent(token), location.href);
  url.protocol = 'wss:';
  socket = new WebSocket(url);
  socket.onopen = () => { setStatus('摄像头已启动，等待电脑观看端连接…'); };
  socket.onmessage = event => {
    try {
      const message = JSON.parse(event.data);
      if (message.type === 'offer') offerReceived(message);
      else if (message.type === 'candidate') candidateReceived(message);
      else if (message.type === 'bye') closePeer(message.viewerId);
    } catch {}
  };
  socket.onclose = () => {
    for (const viewerId of peers.keys()) closePeer(viewerId);
    if (!running || id !== runId || mode.value !== 'webrtc') return;
    setStatus('电脑连接已断开，正在自动重连…');
    setTimeout(() => connectSignal(id), 1000);
  };
}

async function supportsWebRtc() {
  if (!('RTCPeerConnection' in window)) return false;
  try {
    const response = await fetch('/capabilities?token=' + encodeURIComponent(token), { cache: 'no-store' });
    if (!response.ok) return false;
    return (await response.json()).webrtc === true;
  } catch {
    // The computer may be restarting; keep WebRTC mode and reconnect later.
    return true;
  }
}

async function start() {
  if (running) return;
  if (!token) return setStatus('手机链接缺少访问密钥，请从电脑软件中复制完整地址。');
  document.getElementById('start').disabled = true;
  setStatus('正在打开摄像头…');
  try {
    await camera();
    running = true;
    runId++;
    sent = 0;
    mode.disabled = true;
    document.getElementById('stop').disabled = false;
    await keepAwake();
    if (mode.value === 'webrtc' && await supportsWebRtc()) {
      connectSignal(runId);
      thumbnailLoop(runId);
    } else {
      mode.value = 'mjpeg';
      setStatus('接收端不支持 WebRTC，正在使用 JPEG 兼容模式…');
      jpegLoop(runId);
    }
  } catch (error) {
    document.getElementById('start').disabled = false;
    setStatus('无法打开摄像头：' + error.message);
  }
}

function stop() {
  running = false;
  runId++;
  socket?.close();
  socket = null;
  for (const viewerId of peers.keys()) closePeer(viewerId);
  if (cameraStream) cameraStream.getTracks().forEach(track => track.stop());
  cameraStream = null;
  preview.srcObject = null;
  wakeLock?.release().catch(() => {});
  mode.disabled = false;
  document.getElementById('start').disabled = false;
  document.getElementById('stop').disabled = true;
  setStatus('已停止');
}

document.getElementById('start').addEventListener('click', start);
document.getElementById('stop').addEventListener('click', stop);
document.getElementById('switch').addEventListener('click', async () => {
  facing = facing === 'environment' ? 'user' : 'environment';
  if (!running) return;
  try {
    await camera();
    const next = cameraStream.getVideoTracks()[0];
    for (const [id, peer] of peers) {
      try { await peer.sender.replaceTrack(next); }
      catch { closePeer(id); signal({ type: 'bye', viewerId: id }); }
    }
  } catch (error) { stop(); setStatus('切换摄像头失败：' + error.message); }
});
document.getElementById('fullscreen').addEventListener('click', () => preview.requestFullscreen?.());
document.getElementById('mirror').addEventListener('change', event => {
  preview.style.transform = event.target.checked ? 'scaleX(-1)' : '';
  for (const viewerId of peers.keys()) signal({ type: 'mirror', viewerId, value: event.target.checked });
});
document.addEventListener('visibilitychange', () => { if (document.visibilityState === 'visible' && running) keepAwake(); });
window.addEventListener('pagehide', stop);
