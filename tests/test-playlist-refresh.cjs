const assert = require('node:assert/strict');
const {harness} = require('./test-modes.cjs');

const plain = value => JSON.parse(JSON.stringify(value));
const candidate = (count, album = false) => plain(harness(count, album, false, null, true).probe());

async function run() {
  {
    const probe = harness(4, true, true, null, true);
    assert.equal(probe.app, undefined, 'the probe does not install the playback bridge');
    probe.visible(2);
    assert.equal(probe.probe(), null, 'a partial list must not replace the active list');
    probe.visible(4);
    const list = plain(probe.probe());
    assert.equal(list.tracks.length, 4);
    assert.equal(list.tracks[0].artist, 'Album Artist');
    assert.deepEqual(probe.clicks, []);
    const empty = harness(0, false, false, null, true);
    empty.list(false);
    assert.equal(empty.probe(), null, 'no count-bearing list is not proof of emptiness');
    empty.list(true);
    assert.deepEqual(plain(empty.probe()).tracks, []);
  }

  {
    const live = harness(4);
    live.app.state({repeatMode: 'off'});
    live.app.start(1);
    await live.flush();
    live.media.currentTime = 53;
    live.app.setTrackEnabled(live.ids[2], false);
    const initial = live.app.state();
    const fresh = candidate(5);
    fresh.tracks = [fresh.tracks[2], fresh.tracks[4], fresh.tracks[1], fresh.tracks[0]];
    assert.deepEqual(plain(live.app.applyPlaylistRefresh(fresh, initial.queueToken)), {
      status: 'updated', added: 1, removed: 1, count: 4, reordered: true
    });
    const after = live.app.state();
    assert.equal(after.track.id, initial.track.id);
    assert.equal(after.track.position, 53);
    assert.equal(after.track.playing, true);
    assert.equal(after.index, 2);
    assert.equal(after.tracks[0].enabled, false);
    assert.deepEqual(plain(after.tracks.map(track => track.id)), fresh.tracks.map(track => track.id));
    assert.equal(live.app.startTrack(live.ids[0], initial.queueToken), false);
    assert.equal(live.app.applyPlaylistRefresh(fresh, initial.queueToken), null);
    assert.deepEqual(plain(live.app.applyPlaylistRefresh(fresh, after.queueToken)), {
      status: 'unchanged', added: 0, removed: 0, count: 4, reordered: false
    });
    assert.equal(live.app.state().queueToken, after.queueToken);
    assert.equal(live.app.applyPlaylistRefresh(candidate(3, true), after.queueToken), null);
    assert.deepEqual(live.clicks, [1]);
  }

  {
    const live = harness(4);
    live.app.state({repeatMode: 'one'});
    live.app.start(2);
    await live.flush();
    live.media.currentTime = 42;
    const initial = live.app.state();
    const result = live.app.applyPlaylistRefresh(candidate(0), initial.queueToken);
    assert.equal(result.count, 0);
    assert.equal(result.removed, 4);
    live.advance(9000);
    const after = live.app.state();
    assert.equal(after.ready, true);
    assert.equal(after.index, -1);
    assert.equal(after.track.id, initial.track.id);
    assert.equal(after.track.position, 42);
    assert.equal(after.track.playing, true);
    assert.equal(after.canResumeRetained, true);
    assert.equal(live.app.expectsLyrics(initial.track.id), true);
    live.app.pause();
    assert.equal(live.media.paused, true);
    assert.equal(await live.app.resume(), true);
    assert.equal(live.media.currentTime, 42);
    assert.equal(live.app.move(1), false);
    assert.equal(live.finish(), true);
    assert.equal(live.app.state().track.playing, false);
    assert.equal(live.app.state().canResumeRetained, false);
    assert.deepEqual(live.clicks, [2]);
  }

  {
    const live = harness(4);
    live.app.state({repeatMode: 'off'});
    live.app.start(3);
    await live.flush();
    const before = live.app.state();
    const add = candidate(5);
    live.app.applyPlaylistRefresh(add, before.queueToken);
    assert.equal(live.finish(), true);
    const deferred = live.app.state();
    assert.equal(deferred.deferredPlaylistTrackId, add.tracks[4].id);
    assert.deepEqual(live.clicks, [3]);
    const saved = plain(live.app.exportDeferredPlaylistTrack(deferred.deferredPlaylistTrackId, deferred.queueToken));
    const newDocument = harness(5);
    newDocument.app.state({repeatMode: 'off'});
    newDocument.visible(2);
    assert.equal(newDocument.app.resumeDeferredPlaylistTrack(saved), 'waiting');
    assert.deepEqual(newDocument.clicks, []);
    newDocument.visible(5);
    assert.equal(newDocument.app.resumeDeferredPlaylistTrack(saved), 'started');
    assert.equal(newDocument.selected(), 4);
    assert.equal(newDocument.app.state().deferredPlaylistTrackId, '');
  }

  {
    const live = harness(5);
    live.app.state({shuffle: true, repeatMode: 'off'});
    live.app.start(0);
    live.app.move(1);
    await live.flush();
    const previous = live.selected();
    live.app.move(1);
    await live.flush();
    const current = live.selected();
    assert.equal(live.app.move(-1), true);
    assert.equal(live.selected(), previous);
    const fresh = candidate(6);
    const disabled = fresh.tracks.find(track => ![0, previous, current, 5].some(index => track.id === fresh.tracks[index].id));
    live.app.setTrackEnabled(disabled.id, false);
    live.app.applyPlaylistRefresh(fresh, live.app.state().queueToken);
    assert.equal(live.app.move(1), true);
    assert.equal(live.selected(), current, 'the existing forward shuffle history is preserved');
    const played = [0, previous, current];
    while (live.app.move(1)) {
      const snapshot = live.app.state();
      if (snapshot.deferredPlaylistTrackId) {
        const saved = plain(live.app.exportDeferredPlaylistTrack(snapshot.deferredPlaylistTrackId, snapshot.queueToken));
        const newDocument = harness(6);
        newDocument.app.state({shuffle: true, repeatMode: 'off'});
        assert.equal(newDocument.app.resumeDeferredPlaylistTrack(saved), 'started');
        assert.equal(newDocument.app.state().tracks.find(track => track.id === disabled.id).enabled, false);
        played.push(newDocument.selected());
        assert.equal(newDocument.app.move(1), false, 'the completed shuffle cycle is preserved');
        assert.equal(newDocument.app.move(-1), true);
        assert.equal(newDocument.selected(), played.at(-2));
        break;
      }
      played.push(live.selected());
    }
    assert.equal(played.length, 5);
    assert.equal(new Set(played).size, 5);
    assert.equal(played.at(-1), 5);
  }

  {
    const live = harness(4);
    const fresh = candidate(5);
    live.app.applyPlaylistRefresh(fresh, live.app.state().queueToken);
    live.app.startTrack(fresh.tracks[4].id, live.app.state().queueToken);
    const requested = live.app.state();
    live.app.pause();
    assert.equal(live.app.exportDeferredPlaylistTrack(requested.deferredPlaylistTrackId, requested.queueToken), null);
    live.location.pathname = '/playlist/other';
    assert.equal(live.app.state().tracks.length, 4, 'the old candidate does not leak across playlist navigation');
  }

  {
    const live = harness(4);
    live.app.state({repeatMode: 'off'});
    live.app.start(1);
    await live.flush();
    live.media.currentTime = 31;
    const fresh = candidate(4);
    fresh.tracks.splice(1,1);
    live.app.applyPlaylistRefresh(fresh, live.app.state().queueToken);
    assert.equal(live.app.state().canPrevious, true);
    assert.equal(live.app.move(-1), true);
    assert.equal(live.selected(), 3, 'previous from an out-of-list song goes to the last available song');
  }

  {
    const live = harness(4);
    live.app.state({repeatMode: 'off'});
    live.app.start(3);
    await live.flush();
    const fresh = candidate(5);
    live.app.applyPlaylistRefresh(fresh, live.app.state().queueToken);
    live.app.move(1);
    const deferred = live.app.state();
    const saved = plain(live.app.exportDeferredPlaylistTrack(deferred.deferredPlaylistTrackId, deferred.queueToken));
    const staleDocument = harness(4);
    assert.equal(staleDocument.app.resumeDeferredPlaylistTrack(saved), 'waiting');
    assert.equal(staleDocument.app.restoreDeferredPlaylistQueue(saved), true);
    assert.equal(staleDocument.app.state().tracks.length, 5, 'the refreshed list stays selectable after a timeout');
    assert.equal(staleDocument.app.startTrack(saved.id, staleDocument.app.state().queueToken), true);
    assert.equal(staleDocument.app.state().deferredPlaylistTrackId, saved.id, 'the failed target can be retried');
    const newer = candidate(4);
    newer.title = 'Renamed';
    live.app.applyPlaylistRefresh(newer, deferred.queueToken);
    assert.equal(live.app.state().deferredPlaylistTrackId, '', 'a new snapshot cancels a deferred target removed from the list');
    assert.equal(live.app.state().track.id, live.ids[3]);
  }
  console.log(JSON.stringify({ok: true, checks: 8}));
}

run().catch(error => { console.error(error); process.exitCode = 1; });
