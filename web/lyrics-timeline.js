(() => {
  'use strict';
  // Always choose by media time: seeking backward and skipping tracks never use a scrolling counter.
  function at(lines, position) {
    let low = 0, high = lines.length - 1, index = -1;
    while (low <= high) { const mid = (low + high) >> 1; if (lines[mid].start <= position) {index = mid;low = mid + 1;} else high = mid - 1; }
    return {index, active: index >= 0 && position <= lines[index].end};
  }
  function position(track, now = Date.now()) {
    const {positionObservedAt, positionRate} = track;
    // The anchor is when the playback WebView read the audio element. Receiving
    // the same native snapshot again does not start a new clock.
    const elapsed = track.playing && Number.isFinite(positionObservedAt) && positionObservedAt > 0 &&
      Number.isFinite(positionRate) && positionRate > 0 && positionRate <= 4 ?
      Math.max(0, Math.min(1200, now - positionObservedAt)) / 1000 * positionRate : 0;
    return Math.max(0, Math.min(track.duration || 86400, (Number(track.position) || 0) + elapsed));
  }
  globalThis.SunoLyricsTimeline = {at, position};
})();
