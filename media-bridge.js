(() => {
  'use strict';
  if (!['suno.com', 'www.suno.com'].includes(location.hostname) || window.SunoMiniMedia) return;
  const cache = new Map();
  let authBlocked = false;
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
    if (value.id === id && Object.hasOwn(value, 'video_cover_url')) return value;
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
      if (!line.includes('video_cover_url') || !line.includes(id)) continue;
      try { const clip = findClip(JSON.parse(line.slice(line.indexOf(':') + 1)), id); if (clip) return clip; } catch {}
    }
    return null;
  }
  const timing = item => item && Number.isFinite(item.start_s) && Number.isFinite(item.end_s) &&
    item.start_s >= 0 && item.end_s > item.start_s && item.end_s <= 86400;
  function normalizeLyrics(data) {
    if (Array.isArray(data?.aligned_lyrics)) {
      const lines = data.aligned_lyrics.filter(line => timing(line) && typeof line.text === 'string' && line.text.trim())
        .slice(0, 2000).map(line => ({text: line.text.slice(0, 500), start: line.start_s, end: line.end_s,
          words: (Array.isArray(line.words) ? line.words : []).filter(word => timing(word) && typeof word.text === 'string')
            .slice(0, 300).map(word => ({text: word.text.slice(0, 200), start: word.start_s, end: word.end_s}))}));
      if (lines.length) return lines.sort((a, b) => a.start - b.start);
    }
    // Older responses retain newlines in aligned_words. Preserve their measured times.
    const lines = []; let pending = null;
    for (const word of (Array.isArray(data?.aligned_words) ? data.aligned_words : []).slice(0, 10000)) {
      if (!timing(word) || word.success === false || typeof word.word !== 'string') continue;
      const text = word.word.replace(/\r/g, '').replace(/\n/g, '');
      if (!pending) pending = {text: '', start: word.start_s, end: word.end_s, words: []};
      pending.text += text; pending.end = Math.max(pending.end, word.end_s);
      pending.words.push({text, start: word.start_s, end: word.end_s});
      if (word.word.includes('\n')) { if (pending.text.trim()) lines.push(pending); pending = null; }
    }
    if (pending?.text.trim()) lines.push(pending);
    return lines.sort((a, b) => a.start - b.start).slice(0, 2000);
  }
  async function loadCover(id, entry) {
    try {
      const response = await fetch('/song/' + id, {signal: AbortSignal.timeout(15000)});
      if (!response.ok) throw Error('page');
      const clip = clipFromPage(await response.text(), id);
      entry.video = safeMedia(clip?.video_cover_url);
      entry.image = safeMedia(clip?.image_large_url || clip?.image_url);
      entry.coverStatus = entry.video ? 'video' : 'static';
    } catch { entry.coverStatus = 'unavailable'; }
  }
  async function loadLyrics(id, entry) {
    if (authBlocked) { entry.lyricsStatus = 'login'; return; }
    try {
      for (let tries = 0; !window.Clerk?.session && tries < 15; tries++) await new Promise(resolve => setTimeout(resolve, 1000));
      if (!window.Clerk?.session?.getToken) { entry.lyricsStatus = 'login'; return; }
      // Authentication stays in the SUNO page; only sanitized media and timing data reach the app.
      const token = await window.Clerk.session.getToken();
      if (!token) { entry.lyricsStatus = 'login'; return; }
      const response = await fetch('https://studio-api-prod.suno.com/api/gen/' + id + '/aligned_lyrics/v2/', {
        headers: {Authorization: 'Bearer ' + token}, signal: AbortSignal.timeout(15000)
      });
      if (!response.ok) {
        if ([401, 403, 429].includes(response.status)) authBlocked = true;
        entry.lyricsStatus = [401, 403].includes(response.status) ? 'login' : 'unavailable'; return;
      }
      entry.lines = normalizeLyrics(await response.json());
      entry.lyricsStatus = entry.lines.length ? 'ready' : 'unavailable';
    } catch { entry.lyricsStatus = 'unavailable'; }
  }
  function ensure(id) {
    if (!validId(id)) return null;
    if (!cache.has(id)) {
      const entry = {id, video: '', image: '', coverStatus: 'loading', lyricsStatus: 'loading', lines: []};
      cache.set(id, entry);
      while (cache.size > 24) cache.delete(cache.keys().next().value);
      void Promise.allSettled([loadCover(id, entry), loadLyrics(id, entry)]);
    }
    return cache.get(id);
  }
  window.SunoMiniMedia = {ensure};
})();
