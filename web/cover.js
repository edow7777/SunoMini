(() => {
  'use strict';
  const $ = id => document.getElementById(id);
  let video = $('motion');
  let track = null, lastGood = 0, song = '', image = '', motion = '', lineKey = '';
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
    video.onloadeddata = () => {video.hidden = false; startVideo();};
    video.oncanplay = startVideo;
    video.onerror = () => {video.hidden = true; video.dataset.state = 'error';};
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
    video.pause(); video.hidden = true; video.load(); startVideo();
  }
  const time = value => {const s = Math.floor(Math.max(0, Number(value) || 0)); return `${Math.floor(s / 60)}:${String(s % 60).padStart(2, '0')}`;};
  function safeMedia(value) {
    try {const u = new URL(value); return u.protocol === 'https:' && !u.username && !u.password && !u.port && (u.hostname.endsWith('.suno.ai') || u.hostname.endsWith('.suno.com')) ? u.href : '';} catch {return '';}
  }
  function resetLyrics() { lineKey = ''; for (const id of ['previous','current','next','message']) $(id).textContent = ''; }
  function clearIfStale() {
    // Keep the current card through a brief missed response instead of flashing/loading again.
    if (performance.now() - lastGood < 3500) return;
    track = null; $('card').hidden = true; video.pause(); resetLyrics();
  }
  function updateArt() {
    const nextImage = safeMedia(track.media?.image || track.cover);
    if (image !== nextImage) {
      image = nextImage; $('cover').hidden = true;
      $('cover').onload = () => { $('cover').hidden = false; };
      $('cover').onerror = () => { $('cover').hidden = true; };
      if (image) $('cover').src = image; else $('cover').removeAttribute('src');
    }
    const nextVideo = safeMedia(track.media?.video);
    if (motion !== nextVideo) {
      video.onloadedmetadata = null;
      motion = nextVideo; videoRecoveries = 0; video.dataset.recoveries = '0';
      resizeProbeAt = 0;resizeRecoveries = 0;video.dataset.resizeRecoveries = '0';
      if (motion) video.src = motion; else video.removeAttribute('src');
      reloadVideo();
    }
    if (motion && track.playing) startVideo();
    else video.pause();
  }
  bindVideo();
  function layoutChanged() {
    if (!motion || !track?.playing) return;
    resizeProbeAt = performance.now() + 1800;resizeFrame = frameSerial;resizeTime = video.currentTime;
    startVideo();
  }
  window.SunoMiniCover = {layoutChanged, diagnostics: () => ({frames:frameSerial,resizeRecoveries,videoRecoveries,time:video.currentTime,paused:video.paused,lyricsVisible:!$('lyrics').hidden})};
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
    try {
      const response = await fetch('/state', {cache:'no-store',signal:AbortSignal.timeout(2000)});
      if (!response.ok) throw Error('offline');
      const state = await response.json();
      $('lyrics').hidden = state.lyricsEnabled === false;
      if (state.connected && state.track) {
        track = state.track; lastGood = performance.now(); $('card').hidden = false;
        if (song !== track.id) {song = track.id;resetLyrics();}
        $('title').textContent = track.title || ''; $('artist').textContent = track.artist || '';
        $('state').textContent = track.playing ? 'NOW PLAYING' : 'PAUSED';
        $('queue').textContent = state.index >= 0 ? `${String(state.index + 1).padStart(2,'0')} / ${String(state.count).padStart(2,'0')}` : '';
        updateArt();
      } else clearIfStale();
    } catch {clearIfStale();}
    setTimeout(poll, 350);
  }
  function frame() {
    if (track) {
      const position = SunoLyricsTimeline.position(track);
      const lines = track.media?.id === track.id ? track.media.lines || [] : [];
      const current = SunoLyricsTimeline.at(lines, position);
      const key = `${track.id}:${lines.length}:${current.index}`;
      if (key !== lineKey) {
        lineKey = key;
        const line = lines[current.index];
        $('previous').textContent = lines[current.index - 1]?.text || '';
        $('next').textContent = lines[current.index + 1]?.text || '';
        $('current').textContent = line?.text || '';
      }
      const status = track.media?.lyricsStatus || 'loading';
      $('message').textContent = lines.length ? (current.index < 0 ? 'INTRO' : !current.active && position - lines[current.index].end > 3 ? 'INSTRUMENTAL' : '') :
        status === 'loading' ? '歌詞を読み込み中…' : status === 'login' ? 'SUNOにログインすると歌詞を表示できます' : 'この曲の同期歌詞はありません';
      $('time').textContent = time(position); $('duration').textContent = time(track.duration);
      $('progress').style.width = `${track.duration ? position / track.duration * 100 : 0}%`;
    }
    requestAnimationFrame(frame);
  }
  poll(); frame();
})();
