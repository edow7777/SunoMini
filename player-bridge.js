(() => {
  if (location.hostname !== 'suno.com' && location.hostname !== 'www.suno.com') return;
  if (window.SunoMini) return;
  const clean = value => typeof value === 'string' ? value.trim() : '';
  const signInLabel = /^(?:log in|sign in|ログイン|サインイン)$/i;
  const sunoSignInHeading = /^(?:(?:log in|sign in) to suno|sunoに(?:ログイン|サインイン))$/i;
  const openAppLabel = /^(?:open app|アプリを開く)$/i;
  const playbackGateHeading = /^(?:sign up to keep listening|聴き続けるには[、,]?\s*(?:無料で)?(?:登録|サインアップ|アカウントを作成)(?:してください)?)[.。]?$/i;
  const playbackGateDescription = /^(?:create a free account to hear the rest of this song|この曲の続きを聴くには[、,]?\s*無料アカウントを作成してください)[.。]?$/i;
  const guestWelcomeHeading = /^(?:ready to make music|音楽を作る準備はできましたか)[?？]$/i;
  const guestWelcomeDescription = /^(?:create an account to get started|アカウントを作成して始めましょう)[.。]?$/i;
  const authProviderLabel = /^(?:continue with (?:google|apple|phone)|(?:google|apple|電話番号)で続行)$/i;
  const normalizeLabel = value => clean(value).replace(/\s+/g, ' ');
  const elementLabel = element => normalizeLabel(element.getAttribute('aria-label') || element.innerText);
  function visible(element, openingDialog = null) {
    if (element.closest('[hidden], [aria-hidden="true"], [inert]')) return false;
    if (!element.checkVisibility) return element.getClientRects().length > 0 && getComputedStyle(element).visibility === 'visible';
    if (!element.checkVisibility({visibilityProperty: true, opacityProperty: !openingDialog})) return false;
    if (openingDialog) {
      for (let ancestor = element; ancestor; ancestor = ancestor.parentElement) {
        if (ancestor !== openingDialog && getComputedStyle(ancestor).opacity === '0') return false;
      }
    }
    return true;
  }
  function visibleLoginControl(element) {
    const label = element.getAttribute('aria-label') || element.textContent;
    return signInLabel.test(normalizeLabel(label)) && visible(element) && signInLabel.test(elementLabel(element));
  }
  function sunoLoginState(includeNavigation = true) {
    if (/^\/(?:auth\/)?(?:log-?in|sign-?in)\/?$/i.test(location.pathname)) {
      for (const element of document.querySelectorAll('main :is(h1, h2, [role="heading"], button, [role="button"])')) {
        const label = elementLabel(element);
        if ((signInLabel.test(label) || sunoSignInHeading.test(label)) && visible(element)) return 'signed-out';
      }
      return '';
    }
    if (!/^\/(?:playlist|album|song)\/[^/]+\/?$/.test(location.pathname)) return '';
    let visibleSignIn = false;
    for (const dialog of document.querySelectorAll('dialog[open], [role="dialog"]')) {
      let openingDialog = null;
      if (!visible(dialog)) {
        // WebView2 can hold this entrance animation at opacity zero until the SUNO tab is shown.
        if (document.visibilityState !== 'hidden' ||
            !dialog.getAnimations?.().some(animation => animation.animationName === 'slide-in-modal' && animation.playState === 'running') ||
            !visible(dialog, dialog)) continue;
        openingDialog = dialog;
      }
      const dialogLabel = normalizeLabel(dialog.getAttribute('aria-label'));
      if (playbackGateHeading.test(dialogLabel)) return 'playback-limited';
      if (sunoSignInHeading.test(dialogLabel)) visibleSignIn = true;
      let welcome = guestWelcomeHeading.test(dialogLabel);
      for (const heading of dialog.querySelectorAll('h1, h2, h3, [role="heading"]')) {
        if (!visible(heading, openingDialog)) continue;
        const label = elementLabel(heading);
        if (playbackGateHeading.test(label)) return 'playback-limited';
        if (sunoSignInHeading.test(label)) visibleSignIn = true;
        if (guestWelcomeHeading.test(label)) welcome = true;
      }
      let createAccount = false;
      for (const description of dialog.querySelectorAll('p')) {
        if (!visible(description, openingDialog)) continue;
        const label = elementLabel(description);
        if (playbackGateDescription.test(label)) return 'playback-limited';
        if (guestWelcomeDescription.test(label)) createAccount = true;
      }
      if (welcome && createAccount) {
        for (const control of dialog.querySelectorAll('button[aria-label]')) {
          if (authProviderLabel.test(normalizeLabel(control.getAttribute('aria-label'))) && visible(control, openingDialog)) {
            visibleSignIn = true;
            break;
          }
        }
      }
    }
    if (visibleSignIn) return 'signed-out';
    if (!includeNavigation) return '';
    const navigation = ':is([data-collapsed][data-show-content], nav, aside, header, [role="navigation"], [role="banner"])';
    for (const control of document.querySelectorAll(navigation + ' :is(button, [role="button"], a[href^="/sign-in"], a[href^="/login"])')) {
      if (visibleLoginControl(control)) return 'signed-out';
    }
    // The compact guest header has no landmark. Its login button sits beside Open App.
    for (const control of document.querySelectorAll('div.sticky button:has(+ button)')) {
      if (!visibleLoginControl(control)) continue;
      const openApp = control.nextElementSibling;
      if (openAppLabel.test(elementLabel(openApp)) && visible(openApp)) return 'signed-out';
    }
    return '';
  }
  const bar = part => document.querySelector(`[aria-label^="Playbar: ${part}"]`);
  const audio = () => document.querySelector('audio#active-audio-play');
  const mediaUrl = image => clean(image?.currentSrc) || clean(image?.src) || clean(image?.getAttribute?.('data-src')) || clean(image?.getAttribute?.('src'));
  const preloadedCovers = new Map();
  function preloadCover(url) {
    if (!url || preloadedCovers.has(url)) return;
    try {
      const parsed = new URL(url, location.href);
      if (parsed.protocol !== 'https:' || !(parsed.hostname.endsWith('.suno.ai') || parsed.hostname.endsWith('.suno.com'))) return;
      const image = new Image();
      preloadedCovers.set(url, image);
      image.onload = image.onerror = () => {
        // Keep a small set alive so WebView2 can observe/cache the response for the native cover.
        while (preloadedCovers.size > 24) preloadedCovers.delete(preloadedCovers.keys().next().value);
      };
      image.src = parsed.href;
    } catch {}
  }
  function playbarCover() {
    const legacy = bar('Cover image for ');
    const candidates = [
      legacy?.tagName === 'IMG' ? legacy : legacy?.querySelector?.('img'),
      document.querySelector('[aria-label^="Playbar: Cover"] img'),
      document.querySelector('img[aria-label^="Playbar: Cover"]')
    ];
    for (const image of candidates) { const url = mediaUrl(image); if (url) return url; }
    return '';
  }
  const validId = value => /^[a-f\d-]{36}$/i.test(value);
  const songId = url => { try { const path = new URL(url, location.href).pathname; const id = path.split('/song/')[1]; return validId(id) ? id : ''; } catch { return ''; } };
  const jpBar = part => document.querySelector(part === 'title' ? 'a[aria-label^="プレイバー："][href*="/song/"]' : 'a[aria-label^="プレイバー："][href^="/@"]');
  const currentId = () => songId(bar('Title for ')?.getAttribute('href') || jpBar('title')?.getAttribute('href') || '');
  let queue = [];
  const disabledIds = new Set();
  const enabled = id => !!id && !disabledIds.has(id);
  const enabledIds = () => queue.map(t => t.id).filter(enabled);
  let expected = 0;
  let managed = false;
  let repeatMode = 'all';
  let shuffle = false;
  let remaining = [], history = [], cursor = -1, queueSignature = '';
  let requestedId = '', pausedRequestId = '', requestVersion = 0, exhausted = false, wantsPaused = false;
  let requestAttempts = 0, lastRequestAt = 0;
  let requestOriginId = '', startRecovery = null;
  let lastStartTriggerFound = false;
  let volume = 0.5;
  let error = '';
  let transition = 0;
  let lastAudio = null;
  let audioClock = null;
  let playlistId = location.pathname;
  let refreshedTitle = null;
  let retainedTrack = null;
  let deferredTrackId = '';
  let deferredOrder = null;
  const documentToken = window.crypto?.randomUUID?.() || Date.now().toString(36) + Math.random().toString(36);
  let queueGeneration = 0;
  const queueToken = () => documentToken + ':' + queueGeneration;
  function collect() {
    if (playlistId !== location.pathname) {
      queue = []; disabledIds.clear(); expected = 0; managed = false; requestedId = ''; pausedRequestId = ''; exhausted = false;
      remaining = []; history = []; cursor = -1; queueSignature = ''; error = '';
      refreshedTitle = null; retainedTrack = null; deferredTrackId = ''; deferredOrder = null;
      startRecovery = null;
      requestVersion++; queueGeneration++; playlistId = location.pathname;
    }
    if (refreshedTitle !== null) return;
    const list = [...document.querySelectorAll('main ul[aria-label]')].find(e => /\d/.test(e.getAttribute('aria-label')));
    // Hydration can briefly replace the list node. Keep the last complete queue
    // on this same playlist until a new list is present; navigation resets it above.
    if (!list) return;
    expected = Number((list.getAttribute('aria-label') || '').match(/\d+/)?.[0]) || 0;
    const rows = [...list.querySelectorAll('[role="group"][data-clip-status]')];
    const album = location.pathname.startsWith('/album/');
    const albumCover = album ? mediaUrl(document.querySelector('main img[alt]')) : '';
    const albumArtist = album ? clean(document.querySelector('main a[href^="/@"]:not(:has(img))')?.textContent) : '';
    const tracks = rows.map(row => {
      const link = row.querySelector('a[href^="/song/"]');
      const image = row.querySelector('img');
      const durationText = row.innerText.match(/(?:^|\n)(\d+:\d{2})(?:\n|$)/)?.[1] || '0:00';
      const durationParts = durationText.split(':').map(Number);
      const duration = durationParts[0] * 60 + durationParts[1];
      return { id: songId(link?.href), title: clean(link?.textContent), artist: clean(row.querySelector('a[href^="/@"]')?.textContent) || albumArtist, cover: mediaUrl(image) || albumCover, duration };
    }).filter(track => track.id && track.title);
    // A complete visible list is authoritative, including its ordering.
    if (expected > 0 && tracks.length === expected) queue = tracks;
    else for (const track of tracks) if (!queue.some(t => t.id === track.id)) queue.push(track);
    const signature = queue.map(t => t.id).join('|');
    if (signature !== queueSignature) { queueSignature = signature; resetOrder(logicalId()); exhausted = false; }
    if (expected > 0 && queue.length < expected) rows.at(-1)?.scrollIntoView({block: 'end'});
    return true;
  }
  function button(action) {
    return document.querySelector(`[aria-label="Playbar: ${action === 'play' ? 'Play' : 'Pause'} button"]`) || document.querySelector(`[aria-label="プレイバー：${action === 'play' ? '再生' : '一時停止'}ボタン"]`);
  }
  function available() { return (expected > 0 || refreshedTitle !== null) && queue.length === expected; }
  const logicalId = () => deferredTrackId || requestedId || currentId();
  function mixed(ids) {
    const result = [...ids];
    for (let i = result.length - 1; i > 0; i--) { const j = Math.floor(Math.random() * (i + 1)); [result[i], result[j]] = [result[j], result[i]]; }
    return result;
  }
  function resetOrder(seed) {
    const known = enabled(seed) && queue.some(t => t.id === seed);
    history = known ? [seed] : []; cursor = history.length - 1;
    remaining = shuffle ? mixed(enabledIds().filter(id => !known || id !== seed)) : [];
  }
  function ensureOrder() { if (shuffle && history[cursor] !== logicalId()) resetOrder(logicalId()); }
  function nextCycle() {
    const result = mixed(enabledIds());
    if (result.length > 1 && result[0] === logicalId()) [result[0], result[1]] = [result[1], result[0]];
    return result;
  }
  function firstIndex() { const id = shuffle ? nextCycle()[0] : queue.find(t => enabled(t.id))?.id; return queue.findIndex(t => t.id === id); }
  function rowButton(id) {
    const link = [...document.querySelectorAll('main ul a[href^="/song/"]')].find(e => songId(e.href) === id);
    const row = link?.closest('[role="group"]');
    return row?.querySelector('[aria-label^="Play "]') || row?.querySelector('button[aria-label$="を再生"]') || row?.querySelector('[role="button"][aria-label$="を再生"]');
  }
  const playlistUrl = () => 'https://' + location.hostname + location.pathname;
  function readPlaylistForRefresh() {
    if (!collect()) return null;
    const title = clean(document.querySelector('main h1')?.textContent);
    if (!title || queue.length !== expected || new Set(queue.map(track => track.id)).size !== expected) return null;
    return {url: playlistUrl(), title, tracks: queue};
  }
  function matchingPlaylist(candidate) {
    try {
      const url = new URL(candidate?.url);
      return url.protocol === 'https:' && ['suno.com', 'www.suno.com'].includes(url.hostname) &&
        url.pathname.replace(/\/$/, '').toLowerCase() === location.pathname.replace(/\/$/, '').toLowerCase();
    } catch { return false; }
  }
  function applyPlaylistRefresh(candidate, token) {
    collect();
    if (token !== queueToken() || !matchingPlaylist(candidate) || !clean(candidate.title) || !Array.isArray(candidate.tracks)) return null;
    const incoming = candidate.tracks;
    const ids = new Set(incoming.map(track => track?.id));
    if (ids.size !== incoming.length || incoming.some(track => !validId(track?.id) || !clean(track?.title))) return null;
    const oldIds = new Set(queue.map(track => track.id));
    const added = incoming.filter(track => !oldIds.has(track.id)).map(track => track.id);
    const removed = queue.filter(track => !ids.has(track.id)).length;
    const reordered = queue.filter(track => ids.has(track.id)).map(track => track.id).join('|') !==
      incoming.filter(track => oldIds.has(track.id)).map(track => track.id).join('|');
    const changed = candidate.title !== (refreshedTitle ?? clean(document.querySelector('main h1')?.textContent)) ||
      JSON.stringify(queue) !== JSON.stringify(incoming) || !available();
    if (!changed) return {status: 'unchanged', added: 0, removed: 0, count: expected, reordered: false};
    if (deferredTrackId && !ids.has(deferredTrackId)) clearDeferredTrack(true);
    const activeId = currentId();
    if (ids.has(activeId)) retainedTrack = null;
    else retainedTrack = queue.find(track => track.id === activeId) || retainedTrack;
    // Leave current/pending playback and cursor intact. The history walker skips
    // removed entries and any new IDs join the end of the current shuffle cycle.
    remaining = remaining.filter(id => ids.has(id));
    if (shuffle) remaining.push(...mixed(added.filter(id => enabled(id))));
    if (deferredOrder) deferredOrder.remaining = deferredOrder.remaining.filter(id => ids.has(id))
      .concat(remaining.filter(id => added.includes(id)));
    queue = incoming;
    queueSignature = incoming.map(track => track.id).join('|');
    expected = incoming.length;
    refreshedTitle = candidate.title;
    queueGeneration++;
    return {status: 'updated', added: added.length, removed, count: expected, reordered};
  }
  if (window.SunoMiniPlaylistProbeOnly) {
    window.SunoMiniPlaylistProbe = readPlaylistForRefresh;
    return;
  }
  function clearDeferredTrack(restoreOrder) {
    if (restoreOrder && deferredOrder) ({history, cursor, remaining, exhausted} = deferredOrder);
    deferredTrackId = '';
    deferredOrder = null;
  }
  function playIndex(index, allowStartRecovery = false) {
    collect();
    if (!available()) { error = 'プレイリストの全曲を読み込み中です。SUNO画面を確認してください。'; return false; }
    if (!Number.isInteger(index) || index < 0 || index >= queue.length) return false;
    const target = queue[index];
    if (!enabled(target.id)) { error = 'この曲は一時OFFです。目マークまたはSpaceでONに戻せます。'; return false; }
    const element = audio();
    const activeId = currentId();
    const same = activeId === target.id && element && (!requestedId || requestedId === target.id);
    const trigger = same ? null : rowButton(target.id);
    lastStartTriggerFound = !!trigger;
    // On navigation, SUNO may already show this track while its media is still
    // uninitialized. Use SUNO's start action to attach the source instead of
    // asking the uninitialized element to play it.
    const needsPlaybarStart = allowStartRecovery && same && element.paused && !element.ended &&
      !element.seeking && element.currentTime === 0 && element.played?.length === 0 && element.readyState === 0;
    const playControl = needsPlaybarStart ? button('play') : null;
    if (needsPlaybarStart && (playbackBlocked(sunoLoginState()) || !playControl || !visible(playControl) ||
        playControl.disabled || playControl.getAttribute('aria-disabled') === 'true')) {
      error = 'SUNO画面で再生ボタンを一度押してください。'; return false;
    }
    const triggerReady = trigger && trigger.getAttribute('aria-disabled') !== 'true';
    if (!same && !trigger && refreshedTitle !== null) {
      if (!deferredOrder) deferredOrder = {history: history.slice(), cursor, remaining: remaining.slice(), exhausted};
      error = ''; exhausted = false; wantsPaused = false; pausedRequestId = '';
      requestedId = ''; startRecovery = null; deferredTrackId = target.id; requestVersion++;
      return true;
    }
    if (!same && !triggerReady && element?.currentSrc) { error = '曲の再生ボタンが見つかりません。SUNO画面を確認してください。'; return false; }
    error = ''; exhausted = false; wantsPaused = false; pausedRequestId = '';
    clearDeferredTrack(false);
    const version = ++requestVersion;
    requestedId = target.id;
    requestOriginId = activeId;
    startRecovery = allowStartRecovery && !same ? {initialSource: element?.currentSrc || ''} : null;
    requestAttempts = 0; lastRequestAt = Date.now();
    managed = true;
    transition = Date.now() + 8000;
    if (playControl) {
      playControl.click();
    } else if (same) {
      element.currentTime = 0;
      element.volume = volume;
      element.play().catch(() => { if (version === requestVersion) { requestedId = ''; error = 'SUNO画面で再生ボタンを一度押してください。'; } });
    } else if (triggerReady) {
      trigger.click();
    }
    return true;
  }
  function start(index, allowStartRecovery = false) { if (!playIndex(index, allowStartRecovery)) return false; resetOrder(queue[index].id); return true; }
  function startTrack(id, token) {
    collect();
    return token === queueToken() && start(queue.findIndex(track => track.id === id), true);
  }
  function pause() { clearDeferredTrack(true); startRecovery = null; wantsPaused = true; pausedRequestId = requestedId; const control = button('pause'); if (control) control.click(); else audio()?.pause(); }
  function canResumeRetained() {
    return retainedTrack !== null && retainedTrack.id === currentId() && !!audio() && !audio().ended;
  }
  async function resume() {
    collect();
    startRecovery = null;
    const resumeRetained = canResumeRetained();
    if (!available() || (!resumeRetained && !enabledIds().length)) return false;
    const index = queue.findIndex(t => t.id === currentId() && enabled(t.id));
    if (!resumeRetained) {
      if (index < 0 || exhausted) return start(firstIndex());
      if (audio()?.ended) return start(index);
    }
    ensureOrder();
    managed = true; wantsPaused = false; pausedRequestId = '';
    const control = button('play');
    if (control) { control.click(); return true; }
    try { await audio()?.play(); return true; } catch { error = 'SUNO画面で再生を開始してください。'; return false; }
  }
  function sequentialTarget(delta) {
    const index = queue.findIndex(t => t.id === logicalId());
    if (index < 0) return delta < 0 && retainedTrack?.id === logicalId() ? queue.findLastIndex(track => enabled(track.id)) : firstIndex();
    for (let step = 1; step <= queue.length; step++) {
      const next = index + delta * step;
      if ((next < 0 || next >= queue.length) && repeatMode === 'off') return -1;
      const target = (next + queue.length) % queue.length;
      if (enabled(queue[target].id)) return target;
    }
    return -1;
  }
  function historyTarget(delta) {
    for (let target = cursor + delta; target >= 0 && target < history.length; target += delta)
      if (enabled(history[target]) && queue.some(track => track.id === history[target])) return target;
    return -1;
  }
  function canMove(delta) {
    if (!available() || !enabledIds().length) return false;
    if (!shuffle) return sequentialTarget(delta) >= 0;
    if (historyTarget(delta) >= 0) return true;
    return delta > 0 && (remaining.some(enabled) || repeatMode !== 'off');
  }
  function move(delta) {
    collect();
    if (!available() || !enabledIds().length || (delta !== 1 && delta !== -1)) return false;
    const index = queue.findIndex(t => t.id === logicalId());
    if (index < 0 && retainedTrack?.id !== logicalId()) return start(firstIndex());
    if (!shuffle) return playIndex(sequentialTarget(delta));
    ensureOrder();
    const target = historyTarget(delta);
    if (target >= 0) {
      if (!playIndex(queue.findIndex(t => t.id === history[target]))) return false;
      cursor = target; return true;
    }
    if (delta < 0) return false;
    const pending = remaining.filter(enabled);
    const candidates = pending.length ? pending : repeatMode !== 'off' ? nextCycle() : [];
    if (!candidates.length || !playIndex(queue.findIndex(t => t.id === candidates[0]))) return false;
    remaining = candidates.slice(1); history.push(candidates[0]); cursor = history.length - 1;
    if (history.length > Math.max(2, queue.length * 2)) { history.shift(); cursor--; }
    return true;
  }
  function setTrackEnabled(id, value, token) {
    collect();
    if (typeof token === 'string' && token !== queueToken()) return false;
    if (!queue.some(t => t.id === id) || typeof value !== 'boolean') return false;
    if (enabled(id) === value) return true;
    if (value) {
      disabledIds.delete(id);
      if (shuffle && !remaining.includes(id) && !history.includes(id)) remaining.push(id);
      error = ''; return true;
    }
    const wasCurrent = logicalId() === id;
    const wasPlaying = !wantsPaused && (!!requestedId || (audio() && !audio().paused && !audio().ended));
    disabledIds.add(id); remaining = remaining.filter(candidate => candidate !== id); error = '';
    if (!wasCurrent && currentId() === id) audio()?.pause();
    if (wasCurrent || !enabledIds().length) {
      // Keep the old logical target until move has found its next ON neighbour.
      const advanced = wasPlaying && enabledIds().length && move(1);
      if (!advanced) {
        pause(); seek(0); requestedId = ''; requestVersion++; managed = false; exhausted = true;
      }
    }
    return true;
  }
  function toggleTrackEnabled(id, token) {
    collect();
    return setTrackEnabled(id, !enabled(id), token);
  }
  function seek(value) { startRecovery = null; const element = audio(); if (element && Number.isFinite(element.duration) && Number.isFinite(value)) element.currentTime = Math.max(0, Math.min(value, element.duration)); }
  function toggle() { if ((requestedId && !wantsPaused) || (audio() && !audio().paused && !audio().ended)) { pause(); return true; } return resume(); }
  function stop() { pause(); seek(0); exhausted = false; }
  function setVolume(value) { if (Number.isFinite(value)) volume = Math.max(0, Math.min(1, value)); if (audio()) audio().volume = volume; }
  function configure(options) {
    if (!options || typeof options !== 'object') return;
    if (['off', 'all', 'one'].includes(options.repeatMode)) repeatMode = options.repeatMode;
    if (typeof options.shuffle === 'boolean' && shuffle !== options.shuffle) { shuffle = options.shuffle; resetOrder(logicalId()); }
    if (Number.isFinite(options.volume)) setVolume(options.volume);
  }
  function exportDeferredPlaylistTrack(id, token) {
    collect();
    if (!id || deferredTrackId !== id || token !== queueToken() || refreshedTitle === null) return null;
    return {id, url: playlistUrl(), title: refreshedTitle, tracks: queue, disabled: Array.from(disabledIds),
      order: {history, cursor, remaining}, fallbackOrder: deferredOrder, shuffle};
  }
  function resumeDeferredPlaylistTrack(saved) {
    collect();
    if (!matchingPlaylist(saved)) return 'unavailable';
    const trigger = rowButton(saved.id);
    if (!available() || !trigger || trigger.getAttribute('aria-disabled') === 'true') return 'waiting';
    if (!restoreDeferredPlaylistQueue(saved, true)) return 'unavailable';
    return playIndex(queue.findIndex(track => track.id === saved.id)) ? 'started' : 'unavailable';
  }
  function restoreDeferredPlaylistQueue(saved, useRequestedOrder = false) {
    if (!applyPlaylistRefresh(saved, queueToken())) return false;
    saved.disabled.forEach(id => disabledIds.add(id));
    const order = useRequestedOrder ? saved.order : saved.fallbackOrder;
    if (order && shuffle === saved.shuffle) ({history, cursor, remaining} = order);
    else resetOrder(useRequestedOrder ? saved.id : currentId());
    return true;
  }
  document.addEventListener('play', event => {
    if (event.target === audio() && requestedId === currentId()) startRecovery = null;
  }, true);
  document.addEventListener('playing', event => {
    if (event.target !== audio()) return;
    event.target.volume = volume;
    if (disabledIds.has(currentId())) { event.target.pause(); return; }
    if (requestedId === currentId()) { requestedId = ''; startRecovery = null; }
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
    if ((index < 0 && retainedTrack?.id !== currentId()) || !available()) { managed = false; error = 'プレイリストを再読み込みしてください。'; return; }
    // Repeat-one applies to natural completion; manual next/previous still work.
    if (repeatMode === 'one' && index >= 0 && enabled(queue[index].id)) { playIndex(index); return; }
    if (!move(1)) { managed = false; exhausted = true; }
  }, true);
  function observeAudioClock(id, element, playing) {
    const position = element?.currentTime;
    const positionObservedAt = Date.now();
    const sameAudio = audioClock?.id === id && audioClock.element === element;
    const eligible = playing && !element.seeking && element.readyState >= 3 &&
      Number.isFinite(position) && Number.isFinite(element.playbackRate) && element.playbackRate > 0;
    // Short duplicate reads preserve evidence of motion. A still position across
    // native polls stops prediction even if readyState has not indicated a stall.
    const movedAt = eligible && (sameAudio ? position !== audioClock.position : position > 0) ? positionObservedAt :
      eligible && sameAudio && positionObservedAt - audioClock.movedAt <= 150 ? audioClock.movedAt : 0;
    audioClock = id && element ? {id, element, position, movedAt} : null;
    return {position: Number.isFinite(position) ? position : 0, positionObservedAt,
      positionRate: movedAt ? element.playbackRate : 0};
  }
  function playbackBlocked(loginState) {
    if (loginState === 'playback-limited' || /^(?:just a moment|attention required)/i.test(document.title || '')) return true;
    if (loginState === 'signed-out' && sunoLoginState(false)) return true;
    return [...document.querySelectorAll('dialog[open], [role="dialog"], [aria-modal="true"], iframe[title*="challenge" i], iframe[src*="hcaptcha.com"], iframe[src*="recaptcha"]')].some(element => visible(element));
  }
  function retryPlayback(id, element, loginState) {
    if (!requestedId) return;
    if (id === requestedId && element && !element.ended &&
        (element.currentTime > 0 || (!element.paused && element.readyState >= 3))) {
      requestedId = ''; startRecovery = null; return;
    }
    const now = Date.now();
    if (now >= transition) {
      if (!wantsPaused) {
        if (id === requestOriginId && id !== requestedId && element && !element.paused) pause();
        managed = false;
        error = '曲の読み込みが完了しませんでした。再生をやり直してください。';
      }
      requestedId = ''; startRecovery = null; return;
    }
    if (wantsPaused || (id && id !== requestedId && id !== requestOriginId) || playbackBlocked(loginState)) {
      requestAttempts = 2; startRecovery = null; return;
    }
    if (id !== requestedId) {
      // A row's action can become a pause toggle once its ID is in the playbar.
      if (requestAttempts < 2 && now - lastRequestAt >= 1000 &&
          (!element || (element.paused && element.readyState === 0 && !element.currentSrc && !element.src))) {
        const trigger = rowButton(requestedId);
        if (trigger && trigger.getAttribute('aria-disabled') !== 'true') {
          requestAttempts++; lastRequestAt = now; trigger.click();
        }
      }
      return;
    }
    const recovery = startRecovery;
    const source = element?.currentSrc;
    if (!recovery) return;
    if (!source || source === recovery.initialSource || /\/(?:sil-100\.mp3|forbidden(?:\.\w+)?)(?:[?#]|$)/i.test(source) ||
        !element.paused || element.ended || element.seeking || element.error || element.currentTime !== 0 ||
        element.readyState < 3 || element.played?.length !== 0) {
      recovery.element = null; return;
    }
    if (recovery.element !== element || recovery.source !== source) {
      recovery.element = element; recovery.source = source; recovery.observedAt = now; return;
    }
    if (now - recovery.observedAt < 500 || now - lastRequestAt < 1000) return;
    // This is the same, still-unstarted media. play() cannot accidentally toggle it to pause.
    startRecovery = null;
    const version = requestVersion;
    element.play().catch(() => {
      if (version === requestVersion && requestedId === id && !wantsPaused) {
        requestedId = '';
        error = 'SUNO画面で再生ボタンを一度押してください。';
      }
    });
  }
  function state(options) {
    collect();
    configure(options);
    const element = audio();
    if (managed && pausedRequestId && pausedRequestId === currentId() && element && !element.paused) {element.pause();pausedRequestId = '';}
    if (element && element !== lastAudio) { lastAudio = element; element.volume = volume; }
    const id = currentId();
    if (element && disabledIds.has(id) && !element.paused) element.pause();
    const loginState = sunoLoginState();
    retryPlayback(id, element, loginState);
    ensureOrder();
    const index = queue.findIndex(t => t.id === id);
    if (retainedTrack?.id !== id) retainedTrack = null;
    if (managed && id && index < 0 && retainedTrack === null && Date.now() > transition) { pause(); managed = false; error = '登録プレイリスト外の曲を停止しました。'; }
    const links = [...document.querySelectorAll('a[aria-label^="Playbar: Title for "]')];
    const title = links.find(e => clean(e.textContent)) || jpBar('title');
    const media = id ? window.SunoMiniMedia?.ensure(id) || null : null;
    const queueTrack = index >= 0 ? queue[index] : retainedTrack;
    // SUNO changes Playbar markup periodically. Prefer the live Playbar image when present,
    // then fall back to the already-loaded playlist artwork and finally song metadata.
    const cover = id ? (playbarCover() || queueTrack?.cover || media?.image || '') : '';
    if (cover) preloadCover(cover);
    const pendingTrigger = requestedId ? rowButton(requestedId) : null;
    const playing = !!element && !element.paused && !element.ended;
    const playbackClock = observeAudioClock(id, element, playing);
    const playbackDiagnostics = {
      audioPresent: !!element, audioPaused: !element || !!element.paused,
      audioReadyState: Number.isInteger(element?.readyState) ? element.readyState : 0,
      audioNetworkState: Number.isInteger(element?.networkState) ? element.networkState : 0,
      audioErrorCode: Number.isInteger(element?.error?.code) ? element.error.code : 0,
      audioHasSource: !!(element?.currentSrc || element?.src), currentIdPresent: !!id,
      expected, queueCount: queue.length, requestedTriggerAvailable: !!pendingTrigger && pendingTrigger.getAttribute('aria-disabled') !== 'true',
      requestedPending: !!requestedId, lastStartTriggerFound
    };
    return {
      obsAudioMutedOrProtected: !element || !!element.muted || !!element.mediaKeys || !!element.error,
      playbackDiagnostics,
      sunoLoginState: loginState,
      playlistUrl: playlistUrl(),
      playlistTitle: refreshedTitle ?? clean(document.querySelector('main h1')?.textContent), expected,
      queueToken: queueToken(),
      deferredPlaylistTrackId: deferredTrackId,
      canResumeRetained: canResumeRetained(),
      tracks: queue.map(t => ({...t, enabled: enabled(t.id)})), playableCount: enabledIds().length, ready: available(), error, index, repeatMode, shuffle, managed,
      canPrevious: canMove(-1),
      canNext: canMove(1),
      track: id ? {id, title: clean(title?.textContent) || queueTrack?.title || '', artist: clean(bar('Artist for ')?.textContent || jpBar('artist')?.textContent) || queueTrack?.artist || '',
        cover,
        playing, ...playbackClock,
        duration: Number.isFinite(element?.duration) ? element.duration : queueTrack?.duration || 0,
        media} : null
    };
  }
  function expectsLyrics(id) {
    return validId(id) && [currentId(), requestedId].some(active => active && active.toLowerCase() === id.toLowerCase());
  }
  window.SunoMini = {state, start, startTrack, pause, resume, toggle, stop, move, seek, setVolume, configure, setTrackEnabled, toggleTrackEnabled, expectsLyrics,
    applyPlaylistRefresh, exportDeferredPlaylistTrack, resumeDeferredPlaylistTrack, restoreDeferredPlaylistQueue};
})();
