(() => {
  'use strict';
  if (!['suno.com', 'www.suno.com'].includes(location.hostname) || window.SunoMiniMedia || (window.top && window !== window.top)) return;
  const entries = new Map();
  let pathname = location.pathname;
  let generation = Math.floor(Math.random() * 2147483647);
  let lyricsRevision = 0;
  let timingRequest = null;
  let rateLimitedUntil = 0;
  function cancelTiming() {
    const pending = timingRequest;
    timingRequest = null;
    if (pending) pending.abort();
  }
  function advanceGeneration() { generation = (generation + 1) % 2147483647; }
  function observationToken() {
    if (location.pathname !== pathname) {
      cancelTiming();
      pathname = location.pathname;
      advanceGeneration();
      entries.clear();
    }
    return generation;
  }
  const validId = id => typeof id === 'string' && /^[a-f\d]{8}(?:-[a-f\d]{4}){3}-[a-f\d]{12}$/i.test(id);
  function safeMedia(value) {
    try {
      const url = new URL(value);
      return url.protocol === 'https:' && !url.username && !url.password && !url.port &&
        (url.hostname.endsWith('.suno.ai') || url.hostname.endsWith('.suno.com')) ? url.href : '';
    } catch { return ''; }
  }
  function findClip(value, id, depth = 0) {
    if (!value || typeof value !== 'object' || depth > 30) return null;
    if (value.id === id && ['video_cover_url', 'image_large_url', 'image_url'].some(key => Object.hasOwn(value, key))) return value;
    for (const child of Object.values(value)) {
      const clip = findClip(child, id, depth + 1);
      if (clip) return clip;
    }
    return null;
  }
  function clipFromPage(html, id) {
    const page = new DOMParser().parseFromString(html, 'text/html');
    let frames = '';
    for (const script of page.scripts) {
      const match = script.textContent.match(/^self\.__next_f\.push\((\[.*\])\);?$/s);
      if (!match) continue;
      try { const frame = JSON.parse(match[1]); if (frame[0] === 1 && typeof frame[1] === 'string') frames += frame[1]; } catch {}
    }
    for (const line of frames.split('\n')) {
      if (!line.includes(id) || !['video_cover_url', 'image_large_url', 'image_url'].some(key => line.includes(key))) continue;
      try { const clip = findClip(JSON.parse(line.slice(line.indexOf(':') + 1)), id); if (clip) return clip; } catch {}
    }
    return null;
  }
  const timing = item => item && Number.isFinite(item.start_s) && Number.isFinite(item.end_s) &&
    item.start_s >= 0 && item.end_s > item.start_s && item.end_s <= 86400;
  function normalizeLyrics(data) {
    if (Array.isArray(data?.aligned_lyrics)) {
      let wordsRemaining = 10000;
      const lines = [];
      for (const line of data.aligned_lyrics.slice(0, 2000)) {
        if (!timing(line) || typeof line.text !== 'string') continue;
        const text = line.text.slice(0, 500);
        if (!text.trim()) continue;
        const words = [];
        for (const word of (Array.isArray(line.words) ? line.words : []).slice(0, Math.min(300, wordsRemaining))) {
          if (timing(word) && typeof word.text === 'string') {
            words.push({text: word.text.slice(0, 200), start: word.start_s, end: word.end_s});
          }
        }
        wordsRemaining -= words.length;
        lines.push({text, start: line.start_s, end: line.end_s, words});
      }
      if (lines.length) return lines.sort((a, b) => a.start - b.start);
    }
    // Older responses retain newlines in aligned_words. Preserve their measured times.
    const lines = []; let pending = null;
    for (const word of (Array.isArray(data?.aligned_words) ? data.aligned_words : []).slice(0, 10000)) {
      if (!timing(word) || word.success === false || typeof word.word !== 'string') continue;
      const token = word.word.slice(0, 200);
      const text = token.replace(/[\r\n]/g, '');
      if (!pending) pending = {text: '', start: word.start_s, end: word.end_s, words: []};
      pending.text += text.slice(0, 500 - pending.text.length);
      pending.end = Math.max(pending.end, word.end_s);
      if (pending.words.length < 300) pending.words.push({text, start: word.start_s, end: word.end_s});
      if (token.includes('\n')) { if (pending.text.trim()) lines.push(pending); pending = null; }
    }
    if (pending?.text.trim()) lines.push(pending);
    return lines.sort((a, b) => a.start - b.start).slice(0, 2000);
  }
  async function loadCover(id, entry) {
    try {
      const response = await window.fetch('/song/' + id, {credentials: 'omit', signal: AbortSignal.timeout(15000)});
      if (!response.ok) throw Error('page');
      const html = await response.text();
      if (html.length > 10000000) throw Error('page size');
      const clip = clipFromPage(html, id);
      entry.video = safeMedia(clip?.video_cover_url);
      entry.image = safeMedia(clip?.image_large_url || clip?.image_url);
      entry.coverStatus = entry.video ? 'video' : entry.image ? 'static' : 'unavailable';
    } catch { entry.coverStatus = 'unavailable'; }
  }
  function entryFor(id) {
    if (entries.has(id)) {
      const entry = entries.get(id);
      entries.delete(id);
      entries.set(id, entry);
      return entry;
    }
    const entry = {id, video: '', image: '', coverStatus: 'waiting', lyricsStatus: 'waiting', lyricsHttpStatus: 0, lyricsSource: '', lyricsRevision: 0, lines: []};
    entries.set(id, entry);
    if (entries.size > 24) entries.delete(entries.keys().next().value);
    return entry;
  }
  function ensure(id) {
    if (!validId(id)) return null;
    observationToken();
    const entry = entryFor(id.toLowerCase());
    if (entry.coverStatus === 'waiting') {
      entry.coverStatus = 'loading';
      void loadCover(entry.id, entry);
    }
    return entry;
  }
  function observeLyrics(id, data, status, token, source) {
    if (source !== 'webview' || !validId(id) || token !== observationToken() || !Number.isInteger(status)) return false;
    id = id.toLowerCase();
    for (const key of ['clip_id', 'song_id']) {
      const value = data?.[key];
      if (value != null && (!validId(value) || value.toLowerCase() !== id)) return false;
    }
    let lyricsStatus;
    let lines = [];
    if (status === 202) lyricsStatus = 'waiting';
    else if (status >= 200 && status < 300) {
      if (!Array.isArray(data?.aligned_lyrics) && !Array.isArray(data?.aligned_words)) return false;
      lines = normalizeLyrics(data);
      lyricsStatus = lines.length ? 'ready' : 'unavailable';
    } else if (status === 401) lyricsStatus = 'auth';
    else if (status === 403) lyricsStatus = 'forbidden';
    else if (status === 404) lyricsStatus = 'unavailable';
    else if (status === 429) lyricsStatus = 'rate-limited';
    else if (status >= 500 && status <= 599) lyricsStatus = 'error';
    else return false;
    const entry = entryFor(id);
    // Overlapping responses from Suno can finish after the one with usable lyrics.
    if (!lines.length && entry.lyricsStatus === 'ready') return false;
    entry.lines = lines;
    entry.lyricsStatus = lyricsStatus;
    entry.lyricsHttpStatus = status;
    entry.lyricsSource = 'webview';
    if (lines.length) entry.lyricsRevision = ++lyricsRevision;
    return true;
  }
  // Explicitly dispatched by the opted-in native player, never by ensure().
  // WebView2 observes the response with the same ID checks and bounded parser as
  // the site's own requests. The browser alone handles its same-origin session.
  function requestTiming(id) {
    if (!validId(id) || location.origin !== 'https://suno.com' ||
        !/^\/(album|playlist)\/[a-f\d-]{36}\/?$/i.test(location.pathname) ||
        window.SunoMini?.expectsLyrics(id) !== true || Date.now() < rateLimitedUntil) return false;
    observationToken();
    cancelTiming();
    const job = new AbortController();
    timingRequest = job;
    const timeout = setTimeout(() => job.abort(), 12000);
    void (async () => {
      try {
        const response = await window.fetch('/a/api/gen/' + id + '/aligned_lyrics/v2/', {
          method: 'GET', credentials: 'same-origin', redirect: 'error', mode: 'same-origin',
          cache: 'no-store', signal: job.signal
        });
        // WebView2 GetContentAsync can wait forever if the initiator leaves
        // its response stream unread. Drain without storing or decoding a copy.
        if (response.ok && response.body) {
          const stream = response.body.getReader();
          let received = 0;
          try {
            for (;;) {
              const {done, value} = await stream.read();
              if (done) break;
              received += value.byteLength;
              if (received > 2000000) { job.abort(); break; }
            }
          } finally { stream.releaseLock(); }
        }
        if (response.status === 429) {
          const hint = response.headers?.get('Retry-After');
          const wait = /^\d+$/.test(hint || '') ? Number(hint) * 1000 : Date.parse(hint) - Date.now();
          rateLimitedUntil = Date.now() + Math.max(60000, Number.isFinite(wait) ? wait : 0);
        }
      } catch { /* An unavailable endpoint must leave the public page and MCP usable. */ }
      finally {
        clearTimeout(timeout);
        if (timingRequest === job) timingRequest = null;
      }
    })();
    return true;
  }
  function clearLyrics() {
    cancelTiming();
    advanceGeneration();
    for (const entry of entries.values()) {
      entry.lines = [];
      entry.lyricsStatus = 'waiting';
      entry.lyricsHttpStatus = 0;
      entry.lyricsSource = '';
      entry.lyricsRevision = 0;
    }
  }
  window.SunoMiniMedia = {ensure, observationToken, observeLyrics, clearLyrics, requestTiming, cancelTiming};
})();
