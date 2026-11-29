(() => {
  'use strict';
  const $ = id => document.getElementById(id);
  const localCover = window.location?.hash === '#player';
  let video = $('motion');
  let track = null, lastGood = 0, song = '', image = '', motion = '', displayedLyrics = null;
  let connectionStatus = 'waiting', displayError = false, pollPending = false, pollTimer;
  const outgoing = $('outgoing-art'), fadeDuration = 600;
  let artGeneration = 0, artFade = null, artWaiting = false, artTimeout, artTransitions = 0;
  function opacity(element) {return Number(getComputedStyle(element).opacity);}
  function paintArt(context, element, alpha = 1) {
    const width = element.videoWidth || element.naturalWidth || element.width;
    const height = element.videoHeight || element.naturalHeight || element.height;
    if (!width || !height || element.hidden || alpha <= 0) return false;
    const scale = Math.max(context.canvas.width / width, context.canvas.height / height);
    context.globalAlpha = alpha;
    context.drawImage(element, (context.canvas.width - width * scale) / 2, (context.canvas.height - height * scale) / 2, width * scale, height * scale);
    context.globalAlpha = 1;
    return true;
  }
  function beginArtChange() {
    // Snapshot only the visible artwork. Cross-origin media may taint this canvas;
    // it is displayed directly and is never read back, exported or transmitted.
    const snapshot = document.createElement('canvas');
    snapshot.width = Math.max(1, outgoing.parentElement.clientWidth);
    snapshot.height = Math.max(1, outgoing.parentElement.clientHeight);
    const context = snapshot.getContext('2d');
    let painted = paintArt(context, $('cover'));
    if (video.readyState >= 2) painted = paintArt(context, video, opacity(video)) || painted;
    painted = paintArt(context, outgoing, opacity(outgoing)) || painted;
    artGeneration++;clearTimeout(artTimeout);artFade?.cancel();artFade = null;
    outgoing.width = snapshot.width;outgoing.height = snapshot.height;
    outgoing.getContext('2d').drawImage(snapshot, 0, 0);
    outgoing.style.opacity = '1';outgoing.hidden = !painted;artWaiting = painted;
    const generation = artGeneration;
    // Failed or indefinitely loading artwork must not leave the previous song forever.
    artTimeout = setTimeout(() => {if(generation === artGeneration) revealArt();}, 4000);
  }
  function revealArt() {
    if (!artWaiting) return;
    artWaiting = false;clearTimeout(artTimeout);
    const generation = artGeneration;
    artTransitions++;
    artFade = outgoing.animate([{opacity:1},{opacity:0}], {duration:fadeDuration,easing:'ease',fill:'forwards'});
    void artFade.finished.then(() => {
      if (generation !== artGeneration) return;
      outgoing.hidden = true;artFade.cancel();artFade = null;
    }).catch(() => {}); // A newer track can cancel an in-progress fade.
  }
  function connection(status) {
    connectionStatus = status;
    const message = displayError ? '表示処理でエラーが発生しました。自動で再試行します。続く場合はCoverを開き直してください。' : ({
      waiting: '曲情報を待っています。SUNO Mini本体でPlaylist / Albumを読み込んでください。',
      offline: 'SUNO Mini本体との通信を確認できません。起動を確認してください。接続が戻ると自動で復帰します。',
      response: '本体からの曲情報を読み取れません。自動で再確認します。'
    }[status] || '');
    $('connection-message').textContent = message;
    $('connection').hidden = !message;
    $('connection-retry').hidden = !message;
  }
  window.addEventListener('error', () => {displayError = true; connection(connectionStatus);});
  window.addEventListener('unhandledrejection', () => {displayError = true; connection(connectionStatus);});
  $('connection-retry').onclick = () => {if(pollPending)return;clearTimeout(pollTimer);void poll();};
  let playPending = null, videoGeneration = 0, videoProgressAt = 0, lastVideoTime = -1, videoRecoveries = 0;
  let frameSerial = 0, lastFrameAt = 0, frameRequest = null, resizeProbeAt = 0, resizeFrame = 0, resizeTime = 0, resizeRecoveries = 0;
  video.muted = true; video.defaultMuted = true;
  function startVideo() {
    if (!motion || !track?.playing || !video.paused || playPending) return;
    const generation = videoGeneration;
    video.muted = true;
    const attempt = video.play(); playPending = attempt;
    void attempt.catch(error => {if (generation === videoGeneration) video.dataset.playError = error.name;})
      .finally(() => {if (playPending === attempt) playPending = null;});
  }
  function watchFrames(element) {
    if (!element.requestVideoFrameCallback) return;
    frameRequest = element.requestVideoFrameCallback(() => {
      if (element !== video) return;
      frameSerial++; lastFrameAt = performance.now(); watchFrames(element);
    });
  }
  function bindVideo() {
    video.muted = true; video.defaultMuted = true;
    video.onloadeddata = () => {
      video.hidden = false;video.style.opacity = '0';
      const element = video, generation = videoGeneration;
      requestAnimationFrame(() => requestAnimationFrame(() => {
        if (element !== video || generation !== videoGeneration) return;
        video.style.opacity = '1';revealArt();
      }));
      startVideo();
    };
    video.oncanplay = startVideo;
    video.onerror = () => {video.hidden = true; video.dataset.state = 'error';if(!$('cover').hidden)revealArt();};
    watchFrames(video);
  }
  function reloadVideo(rebuild = false) {
    videoGeneration++; playPending = null; lastVideoTime = -1; videoProgressAt = performance.now();
    lastFrameAt = videoProgressAt;
    if (rebuild) {
      // A resize can leave the compositor surface frozen while currentTime advances.
      // Replacing only the video gives it a fresh surface; the audio stays in SUNO.
      const old = video, replacement = old.cloneNode(false), position = old.currentTime;
      if (frameRequest !== null && old.cancelVideoFrameCallback) old.cancelVideoFrameCallback(frameRequest);
      old.pause(); old.onloadeddata = old.oncanplay = old.onerror = null;
      old.replaceWith(replacement);video = replacement;bindVideo();
      video.onloadedmetadata = () => {replacement.onloadedmetadata = null;if (video === replacement && Number.isFinite(position) && position < video.duration) video.currentTime = position;};
      old.removeAttribute('src');old.load();
    }
    video.dataset.state = 'loading'; delete video.dataset.playError;
    video.pause(); video.hidden = true; video.style.opacity = '0';video.load(); startVideo();
  }
  const time = value => {const s = Math.floor(Math.max(0, Number(value) || 0)); return `${Math.floor(s / 60)}:${String(s % 60).padStart(2, '0')}`;};
  function safeMedia(value) {
    try {const u = new URL(value); return u.protocol === 'https:' && !u.username && !u.password && !u.port && (u.hostname.endsWith('.suno.ai') || u.hostname.endsWith('.suno.com')) ? u.href : '';} catch {return '';}
  }
  function resetLyrics() { displayedLyrics = null; for (const id of ['previous','current','next','message']) $(id).textContent = ''; }
  function clearIfStale() {
    // Keep the current card through a brief missed response instead of flashing/loading again.
    if (performance.now() - lastGood < 3500) return;
    track = null; $('card').hidden = true; video.pause(); resetLyrics();
  }
  function updateArt() {
    const nextImage = safeMedia(track.media?.image || track.cover);
    const nextVideo = safeMedia(track.media?.video);
    if (image !== nextImage || motion !== nextVideo) beginArtChange();
    if (image !== nextImage) {
      image = nextImage; $('cover').hidden = true;
      const expected = image;
      $('cover').onload = () => {
        if ($('cover').currentSrc !== expected) return;
        $('cover').hidden = false;revealArt();
      };
      $('cover').onerror = () => { $('cover').hidden = true;if(!motion || video.error)revealArt(); };
      if (image) $('cover').src = image; else $('cover').removeAttribute('src');
    }
    if (motion !== nextVideo) {
      video.onloadedmetadata = null;
      motion = nextVideo; videoRecoveries = 0; video.dataset.recoveries = '0';
      resizeProbeAt = 0;resizeRecoveries = 0;video.dataset.resizeRecoveries = '0';
      if (motion) video.src = motion; else video.removeAttribute('src');
      reloadVideo();
    }
    if (!image && !motion) revealArt();
    if (motion && track.playing) startVideo();
    else video.pause();
  }
  bindVideo();
  function layoutChanged() {
    if (!motion || !track?.playing) return;
    resizeProbeAt = performance.now() + 1800;resizeFrame = frameSerial;resizeTime = video.currentTime;
    startVideo();
  }
  window.SunoMiniCover = {layoutChanged, diagnostics: () => ({frames:frameSerial,resizeRecoveries,videoRecoveries,time:video.currentTime,paused:video.paused,lyricsVisible:!$('lyrics').hidden,connection:connectionStatus,displayError,lyricsStatus:track?.media?.lyricsStatus || '',lyricsSource:track?.media?.lyricsSource || '',artTransitions,artWaiting,artFading:!!artFade,artFadeDuration:fadeDuration})};
  window.addEventListener('resize', layoutChanged);
  document.addEventListener('visibilitychange', () => {videoProgressAt = lastFrameAt = performance.now();if(!document.hidden)layoutChanged();startVideo();});
  setInterval(() => {
    const now = performance.now();
    if (!motion || !track?.playing || document.hidden) {videoProgressAt = lastFrameAt = now;resizeProbeAt = 0;return;}
    if (resizeProbeAt && now >= resizeProbeAt) {
      resizeProbeAt = 0;
      const frozen = video.requestVideoFrameCallback ? frameSerial === resizeFrame : Math.abs(video.currentTime - resizeTime) < .05;
      if (frozen) {resizeRecoveries++;video.dataset.resizeRecoveries = String(resizeRecoveries);reloadVideo(true);return;}
    }
    if (Math.abs(video.currentTime - lastVideoTime) > .05) {
      lastVideoTime = video.currentTime; videoProgressAt = now; video.dataset.state = 'playing';
      if (!video.requestVideoFrameCallback || now - lastFrameAt <= 5000) return;
    }
    // A video can remain paused=false while waiting forever for the next frame.
    // Recreate its media pipeline, independently of audio/lyrics, at most twice per song.
    const stalled = now - videoProgressAt > 5000 || (video.requestVideoFrameCallback && now - lastFrameAt > 5000);
    if (stalled && videoRecoveries < 2) {
      videoRecoveries++; video.dataset.recoveries = String(videoRecoveries); reloadVideo(true);
    } else if (stalled) video.dataset.state = 'stalled';
  }, 500);
  async function poll() {
    if(pollPending)return;
    pollPending = true;
    let timeout, failure = 'offline';
    try {
      let signal;
      if(typeof AbortSignal !== 'undefined' && typeof AbortSignal.timeout === 'function') signal = AbortSignal.timeout(2000);
      else {const controller = new AbortController();signal = controller.signal;timeout = setTimeout(() => controller.abort(), 2000);}
      const response = await fetch('/state', {cache:'no-store',signal});
      if (!response.ok) throw Error('offline');
      failure = 'response';
      const state = await response.json();
      if(!state || typeof state !== 'object' || typeof state.connected !== 'boolean')throw Error('state');
      failure = 'display';
      $('lyrics').hidden = state.lyricsEnabled === false;
      if (state.connected && state.track) {
        track = state.track; lastGood = performance.now(); $('card').hidden = false;
        if (song !== track.id) {song = track.id;resetLyrics();}
        $('title').textContent = track.title || ''; $('artist').textContent = track.artist || '';
        $('state').textContent = track.playing ? 'NOW PLAYING' : 'PAUSED';
        $('queue').textContent = state.index >= 0 ? `${String(state.index + 1).padStart(2,'0')} / ${String(state.count).padStart(2,'0')}` : '';
        updateArt();
        connection('connected');
      } else {clearIfStale();connection('waiting');}
    } catch {
      if(failure === 'display')displayError = true;
      clearIfStale();connection(failure);
    } finally {if(timeout !== undefined)clearTimeout(timeout);pollPending = false;pollTimer = setTimeout(poll, 350);}
  }
  function frame() {
    try {
    if (track) {
      const position = SunoLyricsTimeline.position(track);
      const lines = track.media?.id === track.id ? track.media.lines || [] : [];
      const current = SunoLyricsTimeline.at(lines, position);
      const source = track.media?.lyricsSource;
      const text = lines[current.index]?.text || '';
      const blankCue = source === 'local-lrc' && current.index >= 0 && text === '';
      const previous = blankCue ? '' : lines[current.index - 1]?.text || '';
      const next = blankCue ? '' : lines[current.index + 1]?.text || '';
      if (!displayedLyrics || displayedLyrics.text !== text || displayedLyrics.previous !== previous || displayedLyrics.next !== next) {
        displayedLyrics = {text, previous, next};
        $('previous').textContent = previous;
        $('next').textContent = next;
        $('current').textContent = text;
      }
      const status = (track.media?.id === track.id && track.media.lyricsStatus) || 'waiting';
      $('message').textContent = lines.length ? (current.index < 0 ? 'INTRO' : source !== 'local-lrc' && !current.active && position - lines[current.index].end > 3 ? 'INSTRUMENTAL' : '') : localCover ?
        ({
          waiting: '同期歌詞を待っています。表示されない場合は、本体の歌詞カバーで「公式の歌詞を開く」を選んでください',
          auth: 'SUNOがログインを求めています。本体の「SUNO画面」を確認してください',
          forbidden: 'SUNO側でこの曲の歌詞の表示が拒否されました（403）',
          'rate-limited': 'SUNO側でアクセスが制限されています。時間を置いてSUNO画面を確認してください',
          error: 'SUNOから歌詞を受け取れませんでした。本体の「SUNO画面」を確認してください',
          unavailable: 'この曲の同期歌詞はありません',
          'mcp-processing': 'Sunoで同期歌詞を準備しています',
          'mcp-transient': 'Sunoに接続できません。しばらくしてから自動で再試行します',
          'mcp-unauthorized': '本体の「歌詞設定」からSunoに再接続してください',
          'mcp-insufficient-scope': 'Sunoが歌詞取得に必要な権限を求めています。本体の「歌詞設定」から再接続してください',
          'mcp-error': 'Sunoからこの曲の同期歌詞を取得できませんでした',
          'mcp-unavailable': 'Sunoにこの曲の同期歌詞はありません'
        }[status] || '同期歌詞の取得状態を確認してください') : '';
      $('time').textContent = time(position); $('duration').textContent = time(track.duration);
      $('progress').style.width = `${track.duration ? position / track.duration * 100 : 0}%`;
    }
      if(displayError && track) {displayError = false;connection(connectionStatus);}
    } catch {displayError = true;connection(connectionStatus);}
    finally {requestAnimationFrame(frame);}
  }
  poll(); frame();
})();
