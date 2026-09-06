(() => {
  if (location.hostname !== 'suno.com' && location.hostname !== 'www.suno.com') return;
  if (window.SunoMini) return;
  const clean = value => typeof value === 'string' ? value.trim() : '';
  const bar = part => document.querySelector(`[aria-label^="Playbar: ${part}"]`);
  const audio = () => document.querySelector('audio#active-audio-play');
  const validId = value => /^[a-f\d-]{36}$/i.test(value);
  const songId = url => { try { const path = new URL(url, location.href).pathname; const id = path.split('/song/')[1]; return validId(id) ? id : ''; } catch { return ''; } };
  const currentId = () => songId(bar('Title for ')?.getAttribute('href') || '');
  let queue = [];
  let expected = 0;
  let managed = false;
  let repeatMode = 'all';
  let shuffle = false;
  let remaining = [], history = [], cursor = -1, queueSignature = '';
  let requestedId = '', pausedRequestId = '', requestVersion = 0, exhausted = false, wantsPaused = false;
  let requestAttempts = 0, lastRequestAt = 0;
  let volume = 0.5;
  let error = '';
  let transition = 0;
  let lastAudio = null;
  let playlistId = location.pathname;
  function collect() {
    if (playlistId !== location.pathname) {
      queue = []; expected = 0; managed = false; requestedId = ''; pausedRequestId = ''; exhausted = false;
      remaining = []; history = []; cursor = -1; queueSignature = ''; error = '';
      requestVersion++; playlistId = location.pathname;
    }
    const list = [...document.querySelectorAll('main ul[aria-label]')].find(e => /\d/.test(e.getAttribute('aria-label')));
    // Hydration can briefly replace the list node. Keep the last complete queue
    // on this same playlist until a new list is present; navigation resets it above.
    if (!list) return;
    expected = Number((list.getAttribute('aria-label') || '').match(/\d+/)?.[0]) || 0;
    const rows = [...list.querySelectorAll('[role="group"][data-clip-status]')];
    const tracks = rows.map(row => {
      const link = row.querySelector('a[href^="/song/"]');
      const image = row.querySelector('img');
      const durationText = row.innerText.match(/(?:^|\n)(\d+:\d{2})(?:\n|$)/)?.[1] || '0:00';
      const durationParts = durationText.split(':').map(Number);
      const duration = durationParts[0] * 60 + durationParts[1];
      return { id: songId(link?.href), title: clean(link?.textContent), artist: clean(row.querySelector('a[href^="/@"]')?.textContent), cover: image?.getAttribute('data-src') || image?.src || '', duration };
    }).filter(track => track.id && track.title);
    // A complete visible list is authoritative, including its ordering.
    if (expected > 0 && tracks.length === expected) queue = tracks;
    else for (const track of tracks) if (!queue.some(t => t.id === track.id)) queue.push(track);
    const signature = queue.map(t => t.id).join('|');
    if (signature !== queueSignature) { queueSignature = signature; resetOrder(logicalId()); exhausted = false; }
    if (expected > 0 && queue.length < expected) rows.at(-1)?.scrollIntoView({block: 'end'});
  }
  function button(action) {
    return document.querySelector(`[aria-label="Playbar: ${action === 'play' ? 'Play' : 'Pause'} button"]`);
  }
  function available() { return expected > 0 && queue.length === expected; }
  const logicalId = () => requestedId || currentId();
  function mixed(ids) {
    const result = [...ids];
    for (let i = result.length - 1; i > 0; i--) { const j = Math.floor(Math.random() * (i + 1)); [result[i], result[j]] = [result[j], result[i]]; }
    return result;
  }
  function resetOrder(seed) {
    const known = queue.some(t => t.id === seed);
    history = known ? [seed] : []; cursor = history.length - 1;
    remaining = shuffle ? mixed(queue.map(t => t.id).filter(id => !known || id !== seed)) : [];
  }
  function ensureOrder() { if (shuffle && history[cursor] !== logicalId()) resetOrder(logicalId()); }
  function nextCycle() {
    const result = mixed(queue.map(t => t.id));
    if (result.length > 1 && result[0] === logicalId()) [result[0], result[1]] = [result[1], result[0]];
    return result;
  }
  function firstIndex() { const id = shuffle ? nextCycle()[0] : queue[0]?.id; return queue.findIndex(t => t.id === id); }
  function rowButton(id) {
    const link = [...document.querySelectorAll('main ul a[href^="/song/"]')].find(e => songId(e.href) === id);
    return link?.closest('[role="group"]')?.querySelector('[aria-label^="Play "]');
  }
  function playIndex(index) {
    collect();
    if (!available()) { error = 'プレイリストの全曲を読み込み中です。SUNO画面を確認してください。'; return false; }
    if (!Number.isInteger(index) || index < 0 || index >= queue.length) return false;
    const target = queue[index];
    const element = audio();
    const same = currentId() === target.id && element && (!requestedId || requestedId === target.id);
    const trigger = same ? null : rowButton(target.id);
    const triggerReady = trigger && trigger.getAttribute('aria-disabled') !== 'true';
    if (!same && !triggerReady && element?.currentSrc) { error = '曲の再生ボタンが見つかりません。SUNO画面を確認してください。'; return false; }
    error = ''; exhausted = false; wantsPaused = false; pausedRequestId = '';
    const version = ++requestVersion;
    requestedId = target.id;
    requestAttempts = 0; lastRequestAt = Date.now();
    managed = true;
    transition = Date.now() + 8000;
    if (same) {
      element.currentTime = 0;
      element.volume = volume;
      element.play().catch(() => { if (version === requestVersion) { requestedId = ''; error = 'SUNO画面で再生ボタンを一度押してください。'; } });
    } else if (triggerReady) {
      trigger.click();
    }
    return true;
  }
  function start(index) { if (!playIndex(index)) return false; resetOrder(queue[index].id); return true; }
  function pause() { wantsPaused = true; pausedRequestId = requestedId; const control = button('pause'); if (control) control.click(); else audio()?.pause(); }
  async function resume() {
    collect();
    if (!available()) return false;
    const index = queue.findIndex(t => t.id === currentId());
    if (index < 0 || exhausted) return start(firstIndex());
    if (audio()?.ended) return start(index);
    ensureOrder();
    managed = true; wantsPaused = false; pausedRequestId = '';
    const control = button('play');
    if (control) { control.click(); return true; }
    try { await audio()?.play(); return true; } catch { error = 'SUNO画面で再生を開始してください。'; return false; }
  }
  function move(delta) {
    collect();
    if (!available()) return false;
    if (delta !== 1 && delta !== -1) return false;
    const index = queue.findIndex(t => t.id === logicalId());
    if (index < 0) return start(firstIndex());
    if (!shuffle) {
      const target = index + delta;
      if ((target < 0 || target >= queue.length) && repeatMode === 'off') return false;
      return playIndex((target + queue.length) % queue.length);
    }
    ensureOrder();
    if (delta < 0 || cursor < history.length - 1) {
      const target = cursor + delta;
      if (target < 0) return false;
      if (!playIndex(queue.findIndex(t => t.id === history[target]))) return false;
      cursor = target; return true;
    }
    const candidates = remaining.length ? remaining : repeatMode !== 'off' ? nextCycle() : [];
    if (!candidates.length || !playIndex(queue.findIndex(t => t.id === candidates[0]))) return false;
    remaining = candidates.slice(1); history.push(candidates[0]); cursor++;
    if (history.length > Math.max(2, queue.length * 2)) { history.shift(); cursor--; }
    return true;
  }
  function seek(value) { const element = audio(); if (element && Number.isFinite(element.duration) && Number.isFinite(value)) element.currentTime = Math.max(0, Math.min(value, element.duration)); }
  function toggle() { if ((requestedId && !wantsPaused) || (audio() && !audio().paused && !audio().ended)) { pause(); return true; } return resume(); }
  function stop() { pause(); seek(0); exhausted = false; }
  function setVolume(value) { if (Number.isFinite(value)) volume = Math.max(0, Math.min(1, value)); if (audio()) audio().volume = volume; }
  function configure(options) {
    if (!options || typeof options !== 'object') return;
    if (['off', 'all', 'one'].includes(options.repeatMode)) repeatMode = options.repeatMode;
    if (typeof options.shuffle === 'boolean' && shuffle !== options.shuffle) { shuffle = options.shuffle; resetOrder(logicalId()); }
    if (Number.isFinite(options.volume)) setVolume(options.volume);
  }
  document.addEventListener('playing', event => {
    if (event.target !== audio()) return;
    event.target.volume = volume;
    if (requestedId === currentId()) requestedId = '';
    if (managed && pausedRequestId && pausedRequestId === currentId()) {event.target.pause();pausedRequestId = '';}
  }, true);
  document.addEventListener('ended', event => {
    if ((!managed && !exhausted) || event.target !== audio()) return;
    event.stopImmediatePropagation();
    if (exhausted) return;
    // Ignore a duplicate ended event while the next requested song is loading.
    if (!event.target.ended || requestedId) return;
    collect();
    const index = queue.findIndex(t => t.id === currentId());
    if (index < 0 || !available()) { managed = false; error = 'プレイリストを再読み込みしてください。'; return; }
    // Repeat-one applies to natural completion; manual next/previous still work.
    if (repeatMode === 'one') { playIndex(index); return; }
    if (!move(1)) { managed = false; exhausted = true; }
  }, true);
  function state(options) {
    collect();
    configure(options);
    const element = audio();
    if (managed && pausedRequestId && pausedRequestId === currentId() && element && !element.paused) {element.pause();pausedRequestId = '';}
    if (element && element !== lastAudio) { lastAudio = element; element.volume = volume; }
    const id = currentId();
    // The visible list may arrive before SUNO attaches its playback handlers.
    // Retry the same request only while no media source has started loading.
    if (requestedId && !wantsPaused && requestAttempts < 2 && Date.now() - lastRequestAt >= 1000 &&
        (!element || (element.paused && element.readyState === 0 && !element.currentSrc))) {
      const trigger = rowButton(requestedId);
      if (trigger && trigger.getAttribute('aria-disabled') !== 'true') {requestAttempts++;lastRequestAt = Date.now();trigger.click();}
    }
    if (requestedId && id === requestedId && element && !element.ended && (element.currentTime > 0 || !element.paused)) requestedId = '';
    if (requestedId && Date.now() > transition) { requestedId = ''; managed = false; pause(); error = '曲の読み込みが完了しませんでした。再生をやり直してください。'; }
    ensureOrder();
    const index = queue.findIndex(t => t.id === id);
    if (managed && id && index < 0 && Date.now() > transition) { pause(); managed = false; error = '登録プレイリスト外の曲を停止しました。'; }
    const links = [...document.querySelectorAll('a[aria-label^="Playbar: Title for "]')];
    const title = links.find(e => clean(e.textContent));
    return {
      playlistUrl: 'https://' + location.hostname + location.pathname,
      playlistTitle: clean(document.querySelector('main h1')?.textContent), expected,
      tracks: queue, ready: available(), error, index, repeatMode, shuffle, managed,
      canPrevious: available() && (shuffle ? cursor > 0 : index > 0 || repeatMode !== 'off'),
      canNext: available() && (shuffle ? cursor < history.length - 1 || remaining.length > 0 || repeatMode !== 'off' : index < queue.length - 1 || repeatMode !== 'off'),
      track: id ? {id, title: clean(title?.textContent), artist: clean(bar('Artist for ')?.textContent),
        cover: bar('Cover image for ')?.getAttribute('data-src') || bar('Cover image for ')?.src || '',
        playing: !!element && !element.paused && !element.ended, position: Number.isFinite(element?.currentTime) ? element.currentTime : 0,
        duration: Number.isFinite(element?.duration) ? element.duration : 0,
        media: window.SunoMiniMedia?.ensure(id) || null} : null
    };
  }
  window.SunoMini = {state, start, pause, resume, toggle, stop, move, seek, setVolume, configure};
})();
