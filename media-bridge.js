(() => {
  'use strict';
  if (!['suno.com', 'www.suno.com'].includes(location.hostname) || window.SunoMiniMedia) return;
  const cache = new Map();
  const nativeFetch = window.fetch.bind(window);
  let rateLimitedUntil = 0, lyricsBusy = false, sessionIdentity, sessionGeneration = 0;
  const createdAt = Date.now();
  let requestAuth = null, authRequestSerial = 0, latestAuthRequest = 0, nativeAuthObserved = false;
  function currentSession() { return window.Clerk?.session || null; }
  function identity() { const session = currentSession(); return session ? (session.id || session) : window.Clerk ? null : requestAuth; }
  function officialApiBase(url) {
    if (url.protocol !== 'https:' || url.username || url.password || url.port) return '';
    if (url.hostname === 'studio-api-prod.suno.com' && url.pathname.startsWith('/api/')) return 'https://studio-api-prod.suno.com';
    if (url.hostname === 'suno.com' && url.pathname.startsWith('/a/api/')) return 'https://suno.com/a';
    return '';
  }
  // This context stays in this document's closure. It is never returned by the bridge.
  function officialRequest(input, init) {
    try {
      const url = new URL(typeof input === 'string' || input instanceof URL ? input : input?.url, location.href);
      const apiBase = officialApiBase(url);
      if (!apiBase) return null;
      // fetch init.headers replaces Request.headers; inspect only headers actually sent.
      const headers = new Headers(init?.headers !== undefined ? init.headers :
        typeof Request !== 'undefined' && input instanceof Request ? input.headers : undefined);
      const authorization = headers.get('Authorization');
      if (!authorization || authorization.length > 16384 || !/^Bearer [A-Za-z0-9._~+\/-]+=*$/i.test(authorization)) return {headers: null, serial: 0};
      const approved = {Authorization: authorization};
      for (const [key, limit] of [['Device-Id', 256], ['Browser-Token', 4096]]) {
        const value = headers.get(key);
        if (value && value.length <= limit && !/[\r\n]/.test(value)) approved[key] = value;
      }
      const serial = ++authRequestSerial; latestAuthRequest = serial;
      return {headers: approved, serial, apiBase};
    } catch { return null; }
  }
  // SUNO regenerates Browser-Token from the current timestamp on normal requests.
  // It is an auxiliary header, not an account/session identity change.
  function sameAuth(a, b) { return !!a && !!b && a.apiBase === b.apiBase && ['Authorization', 'Device-Id'].every(key => a.headers[key] === b.headers[key]); }
  function invalidateRequestAuth(context) {
    if (!requestAuth || context && requestAuth !== context) return;
    requestAuth = null; latestAuthRequest = ++authRequestSerial; syncSession();
  }
  function acceptRequestAuth(request, response) {
    if (!request?.headers || request.serial !== latestAuthRequest) return false;
    if (window.Clerk && !currentSession()) return false;
    if (response.status === 401 || response.status === 403) {
      invalidateRequestAuth(requestAuth);
      return false;
    }
    if (!response.ok) return false;
    if (!window.Clerk) nativeAuthObserved = true;
    if (!sameAuth(request, requestAuth)) {
      requestAuth = {headers: request.headers, apiBase: request.apiBase}; syncSession();
    } else requestAuth.headers = request.headers;
    return true;
  }
  // Private bookkeeping never leaves this page. No tokens/cookies enter /state or disk.
  function syncSession() {
    // An exposed, signed-out Clerk session is explicit evidence, unlike a missing library.
    if (window.Clerk && !currentSession()) requestAuth = null;
    const next = identity();
    if (next === sessionIdentity) return;
    const previous = sessionIdentity; sessionIdentity = next;
    if (previous === undefined) return;
    sessionGeneration++;
    for (const record of cache.values()) {
      record.revision++; record.retryAt = 0; record.failures = 0;
      record.entry.lines = []; record.entry.lyricsStatus = 'loading'; record.entry.lyricsHttpStatus = 0; record.entry.lyricsSource = '';
    }
  }
  async function bounded(promise, timeout = 15000) {
    let timer;
    try { return await Promise.race([promise, new Promise((_, reject) => {timer = setTimeout(() => reject(Error('timeout')), timeout);})]); }
    finally {clearTimeout(timer);}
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
    return lines.sort((a, b) => a.start - b.start).slice(0, 2000)
      .map(line => ({...line, text: line.text.slice(0, 500), words: line.words.slice(0, 300)}));
  }
  async function loadCover(id, entry) {
    try {
      const response = await nativeFetch('/song/' + id, {signal: AbortSignal.timeout(15000)});
      if (!response.ok) throw Error('page');
      const clip = clipFromPage(await response.text(), id);
      entry.video = safeMedia(clip?.video_cover_url);
      entry.image = safeMedia(clip?.image_large_url || clip?.image_url);
      entry.coverStatus = entry.video ? 'video' : entry.image ? 'static' : 'unavailable';
    } catch { entry.coverStatus = 'unavailable'; }
  }
  function recordFor(id) {
    if (!cache.has(id)) {
      const entry = {id, video: '', image: '', coverStatus: 'loading', lyricsStatus: 'loading', lyricsHttpStatus: 0, lyricsSource: '', lines: []};
      const record = {entry, revision: 0, pending: false, retryAt: 0, failures: 0, lastAttempt: -Infinity};
      cache.set(id, record);
      while (cache.size > 24) cache.delete(cache.keys().next().value);
      void loadCover(id, entry);
    }
    return cache.get(id);
  }
  function delayFor(response) {
    const raw = response.headers?.get('Retry-After');
    const seconds = raw === null || raw === undefined || raw === '' ? NaN : Number(raw);
    const milliseconds = Number.isFinite(seconds) ? seconds * 1000 : Date.parse(raw) - Date.now();
    // Never shorten a server-supplied Retry-After delay. Use 60s when it is absent.
    return Math.max(1000, Number.isFinite(milliseconds) && milliseconds > 0 ? milliseconds : 60000);
  }
  function fail(record, status, delay, http = 0) {
    record.entry.lyricsStatus = status; record.entry.lyricsHttpStatus = http;
    record.retryAt = Date.now() + delay; record.failures++;
  }
  async function loadLyrics(id, record) {
    if (record.pending || lyricsBusy || Date.now() < record.retryAt) return;
    if (Date.now() < rateLimitedUntil) {
      fail(record, 'rate-limited', rateLimitedUntil - Date.now(), 429); return;
    }
    const session = currentSession(), context = !window.Clerk ? requestAuth : null;
    if (!session?.getToken && !context) {
      const status = !window.Clerk ? (Date.now() - createdAt < 15000 ? 'loading' : 'session-unavailable') :
        window.Clerk.loaded === false ? 'loading' : 'login';
      fail(record, status, status === 'loading' ? 1000 : 5000); return;
    }
    const startedSession = identity(), revision = record.revision;
    const valid = () => record.revision === revision && identity() === startedSession;
    record.pending = true; lyricsBusy = true; record.lastAttempt = Date.now();
    record.entry.lyricsStatus = 'loading'; record.entry.lyricsHttpStatus = 0;
    try {
      let response;
      for (let attempt = 0; attempt < 2; attempt++) {
        const token = context ? null : await bounded(session.getToken(attempt ? {skipCache: true} : undefined));
        if (!valid()) return;
        if (!context && !token) { fail(record, 'auth', 15000); return; }
        // Replay approved headers only to the same approved base that supplied them.
        response = await nativeFetch((context ? context.apiBase : 'https://studio-api-prod.suno.com') + '/api/gen/' + id + '/aligned_lyrics/v2/', {
          headers: context ? {...context.headers} : {Authorization: 'Bearer ' + token}, signal: AbortSignal.timeout(15000)
        });
        if (!valid()) return;
        if (context && (response.status === 401 || response.status === 403)) {
          invalidateRequestAuth(context);
          fail(record, response.status === 401 ? 'auth' : 'forbidden', 5000, response.status); return;
        }
        if (response.status === 401 && attempt === 0) {record.entry.lyricsStatus = 'refreshing';continue;}
        break;
      }
      if (!response.ok) {
        if (response.status === 429) {
          rateLimitedUntil = Date.now() + delayFor(response);
          fail(record, 'rate-limited', rateLimitedUntil - Date.now(), 429);
        } else if (response.status === 401) fail(record, 'auth', 30000, 401);
        else if (response.status === 403) fail(record, 'forbidden', 120000, 403);
        else if (response.status === 404) fail(record, 'unavailable', 300000, 404);
        else fail(record, 'error', Math.min(120000, 10000 * 2 ** Math.min(record.failures, 4)), response.status);
        return;
      }
      if (response.status === 202) { fail(record, 'loading', 5000, 202); return; }
      const data = await response.json();
      if (!valid()) return;
      const lines = normalizeLyrics(data);
      record.entry.lines = lines;
      record.entry.lyricsStatus = lines.length ? 'ready' : 'unavailable';
      record.entry.lyricsHttpStatus = response.status;
      record.entry.lyricsSource = 'api';
      record.failures = 0;record.retryAt = lines.length ? Infinity : Date.now() + 300000;
    } catch {
      if (valid()) fail(record, 'error', Math.min(120000, 10000 * 2 ** Math.min(record.failures, 4)));
    } finally {
      record.pending = false; lyricsBusy = false;
      if (!valid() && record.entry.lyricsStatus !== 'ready') record.retryAt = 0;
    }
  }
  function ensure(id) {
    if (!validId(id)) return null;
    syncSession();
    const record = recordFor(id);
    record.entry.authLibraryExposed = !!window.Clerk;
    record.entry.authRequestContextAvailable = !window.Clerk && !!requestAuth;
    const clerkAccessor = typeof currentSession()?.getToken === 'function';
    record.entry.authAccessorAvailable = clerkAccessor || record.entry.authRequestContextAvailable;
    record.entry.authSource = clerkAccessor ? 'clerk' : record.entry.authRequestContextAvailable ? 'native-request' : 'none';
    if (record.entry.lyricsStatus !== 'ready' && !record.pending && Date.now() >= record.retryAt) void loadLyrics(id, record);
    return record.entry;
  }
  function retry(id) {
    if (!validId(id)) return null;
    syncSession();
    const record = recordFor(id);
    if (record.pending || Date.now() - record.lastAttempt < 3000) return record.entry;
    if (Date.now() < rateLimitedUntil) {
      fail(record, 'rate-limited', rateLimitedUntil - Date.now(), 429);return record.entry;
    }
    record.revision++;record.retryAt = 0;record.failures = 0;record.entry.lyricsStatus = 'loading';
    void loadLyrics(id, record);
    return record.entry;
  }
  function lyricsRequestId(input) {
    try {
      const url = new URL(typeof input === 'string' || input instanceof URL ? input : input?.url, location.href);
      const apiBase = officialApiBase(url);
      if (!apiBase) return '';
      const route = apiBase === 'https://suno.com/a' ? url.pathname.slice(2) : url.pathname;
      const match = route.match(/^\/api\/gen\/([a-f\d-]{36})\/aligned_lyrics(?:\/v2)?\/?$/i);
      return match && validId(match[1]) ? match[1] : '';
    } catch {return '';}
  }
  function observationToken() { syncSession(); return sessionGeneration; }
  function observeLyrics(id, data, status, token, source = 'native-fetch') {
    if (!validId(id) || token !== observationToken()) return false;
    // Host observations sample generation at response time. Once official fetch auth
    // is observed, use its request-time generation instead of an unassociated duplicate.
    if (source === 'webview' && nativeAuthObserved) return false;
    for (const key of ['clip_id', 'song_id']) {
      if (data?.[key] && String(data[key]).toLowerCase() !== id.toLowerCase()) return false;
    }
    const record = recordFor(id);
    // The host also sees our automatic request. Leave its 401 retry and cooldown
    // handling to loadLyrics, rather than invalidating that request mid-flight.
    if (source === 'webview' && record.pending) return false;
    if (status === 202) {
      if (record.entry.lyricsStatus === 'ready') return false;
      fail(record, 'loading', 5000, 202); return true;
    }
    if (status >= 200 && status < 300) {
      if (!Array.isArray(data?.aligned_lyrics) && !Array.isArray(data?.aligned_words)) return false;
      const lines = normalizeLyrics(data);
      record.revision++; record.entry.lines = lines;
      record.entry.lyricsStatus = lines.length ? 'ready' : 'unavailable';
      record.entry.lyricsHttpStatus = status; record.entry.lyricsSource = source;
      record.retryAt = lines.length ? Infinity : Date.now() + 300000; record.failures = 0;
      return true;
    }
    // A delayed failing request must not replace lyrics already received for this
    // song. SUNO can issue overlapping requests, including an automatic 401 retry.
    if (record.entry.lyricsStatus === 'ready') return false;
    if (status === 404) {record.revision++;record.entry.lines = [];fail(record, 'unavailable', 300000, 404);}
    else if (status === 401) fail(record, 'auth', 30000, 401);
    else if (status === 403) fail(record, 'forbidden', 120000, 403);
    else return false;
    record.entry.lyricsSource = source; return true;
  }
  // Original requests are dispatched unchanged. Only approved auth headers remain
  // privately in this document; only aligned lyric fields leave the response observer.
  // The WebView response observer additionally covers XHR and pre-captured fetch.
  window.fetch = function(...args) {
    const request = officialRequest(args[0], args[1]);
    const id = lyricsRequestId(args[0]), token = observationToken(), result = nativeFetch(...args);
    if (!id && !request?.headers) return result;
    return result.then(response => {
      const acceptedAuth = acceptRequestAuth(request, response);
      const responseToken = acceptedAuth ? observationToken() : token;
      if (!id) return response;
      if (request?.headers && window.Clerk && !currentSession()) return response;
      // A superseded credential must not seed lyrics under the newer identity.
      if (request?.headers && request.serial !== latestAuthRequest) return response;
      if (response.ok) {
        try {
          void response.clone().json().then(data => {
            observeLyrics(id, data, response.status, responseToken);
          }).catch(() => {});
        } catch {}
      } else observeLyrics(id, null, response.status, responseToken);
      return response;
    });
  };
  window.SunoMiniMedia = {ensure, retry, observationToken, observeLyrics};
})();
