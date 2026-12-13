(() => {
  'use strict';

  const rate = 44100;
  const frames = 4096;
  const blockBytes = frames * 4;
  // Cover the measured 145-194 ms capture stalls and one 93 ms PCM block.
  const initialLead = 0.32;
  const maxLead = 0.8;
  const sounds = new Set();
  let context = null;
  let nextAt = 0;
  let session = null;
  let polling = false;

  function stop() {
    if (session) session.abort.abort();
    session = null;
    for (const source of sounds) {
      source.onended = null;
      try { source.stop(); } catch {}
      source.disconnect();
    }
    sounds.clear();
    nextAt = 0;
  }

  function schedule(bytes) {
    const now = context.currentTime;
    if (nextAt === 0) nextAt = now + initialLead;
    else if (nextAt < now) nextAt = now + 0.006;
    const buffer = context.createBuffer(2, frames, rate);
    const pcm = new DataView(bytes.buffer);
    for (let channel = 0; channel < 2; channel++) {
      const data = buffer.getChannelData(channel);
      for (let i = 0; i < frames; i++) data[i] = pcm.getInt16(i * 4 + channel * 2, true) / 32768;
    }
    const source = context.createBufferSource();
    source.buffer = buffer;
    source.connect(context.destination);
    sounds.add(source);
    source.onended = () => { sounds.delete(source); source.disconnect(); };
    source.start(nextAt);
    nextAt += frames / rate;
  }

  async function receive(active) {
    await context.resume();
    if (session !== active) return;
    const response = await fetch('/obs-audio-stream?token=' + active.token, {
      cache:'no-store', signal:active.abort.signal
    });
    if (!response.ok || !response.body) throw new Error('Local audio is unavailable');
    const stream = response.body.getReader();
    const packet = new Uint8Array(blockBytes);
    let filled = 0;
    while (session === active) {
      const {value, done} = await stream.read();
      if (done || session !== active) break;
      for (let offset = 0; offset < value.length;) {
        const count = Math.min(blockBytes - filled, value.length - offset);
        packet.set(value.subarray(offset, offset + count), filled);
        filled += count;
        offset += count;
        if (filled === blockBytes) {
          // A delayed read can deliver several blocks at once. Preserve their
          // order and limit the scheduled queue without discarding samples.
          while (nextAt > context.currentTime + maxLead) {
            await new Promise(resolve => setTimeout(resolve, 100));
            if (session !== active) return;
          }
          schedule(packet);
          filled = 0;
        }
      }
    }
  }

  async function poll() {
    if (polling) return;
    polling = true;
    const control = new AbortController();
    const timeout = setTimeout(() => control.abort(), 650);
    try {
      const response = await fetch('/obs-audio-state?listen=1', {cache:'no-store', signal:control.signal});
      if (!response.ok) throw new Error('Local player is unavailable');
      const state = await response.json();
      if (!state.playing || !/^[a-f0-9]{32}$/.test(state.token ?? '')) {
        if (session) stop();
      } else if (session?.token !== state.token) {
        stop();
        if (!context) context = new AudioContext({sampleRate:rate});
        const active = {token:state.token, abort:new AbortController()};
        session = active;
        void receive(active).catch(() => {}).finally(() => {
          if (session === active) stop();
        });
      }
    } catch {
      // A failed status request does not revoke a healthy PCM stream. The
      // server closes that stream on pause, seek or reader expiry.
    } finally {
      clearTimeout(timeout);
      polling = false;
    }
  }

  window.addEventListener('pagehide', () => {
    stop();
    if (context) void context.close().catch(() => {});
  });
  setInterval(() => { void poll(); }, 250);
  void poll();
})();
