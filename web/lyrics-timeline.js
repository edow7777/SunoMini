(() => {
  'use strict';
  // Always choose by media time: seeking backward and skipping tracks never use a scrolling counter.
  function at(lines, position) {
    let low = 0, high = lines.length - 1, index = -1;
    while (low <= high) { const mid = (low + high) >> 1; if (lines[mid].start <= position) {index = mid;low = mid + 1;} else high = mid - 1; }
    return {index, active: index >= 0 && position <= lines[index].end};
  }
  function position(track) {
    // The native player publishes less often than the overlay polls. Extrapolating
    // repeated snapshots can cross a lyric boundary and then rewind on the next poll.
    return Math.max(0, Math.min(track.duration || 86400, Number(track.position) || 0));
  }
  globalThis.SunoLyricsTimeline = {at, position};
})();
