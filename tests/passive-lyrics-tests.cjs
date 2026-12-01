'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const {harness: playback} = require('./test-modes.cjs');
const {harness: cover} = require('./test-cover.cjs');

const source = fs.readFileSync(path.join(__dirname, '../media-bridge.js'), 'utf8');
const firstId = '11111111-2222-3333-4444-555555555555';
const otherId = 'aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee';
const lyrics = {aligned_lyrics: [
  {text: 'First line', start_s: 0, end_s: 3},
  {text: 'Second line', start_s: 4, end_s: 7},
  {text: 'Third line', start_s: 8, end_s: 11}
]};

function page(pathname = '/playlist/test', clip = null) {
  const requests = [];
  const scheduled = [];
  const fetch = async (url, options) => {
    requests.push({url, options});
    return {ok: true, text: async () => ''};
  };
  class XMLHttpRequest {
    open() {}
    send() {}
  }
  const xhrOpen = XMLHttpRequest.prototype.open;
  const xhrSend = XMLHttpRequest.prototype.send;
  const location = {hostname: 'suno.com', pathname};
  const window = {fetch, XMLHttpRequest, location};
  window.top = window;
  window.self = window;
  const context = {
    window, location, fetch, XMLHttpRequest, URL, console,
    AbortSignal: {timeout: () => ({})},
    DOMParser: class {
      parseFromString() {
        const frame = JSON.stringify([1, '1:' + JSON.stringify(clip)]);
        return {scripts: clip ? [{textContent: 'self.__next_f.push(' + frame + ');'}] : []};
      }
    },
    setTimeout(fn, delay) { scheduled.push({fn, delay}); return scheduled.length; },
    setInterval(fn, delay) { scheduled.push({fn, delay}); return scheduled.length; },
    clearTimeout() {},
    clearInterval() {}
  };
  vm.runInNewContext(source, context);
  const api = window.SunoMiniMedia;
  assert.equal(window.fetch, fetch, 'window.fetch stays native');
  assert.equal(context.fetch, fetch, 'fetch stays native');
  assert.equal(XMLHttpRequest.prototype.open, xhrOpen, 'XHR open stays native');
  assert.equal(XMLHttpRequest.prototype.send, xhrSend, 'XHR send stays native');
  return {api, location, requests, scheduled, observe(id, data, status = 200) {
    return api.observeLyrics(id, data, status, api.observationToken(), 'webview');
  }};
}

function assertCoverRequests(page, ids) {
  assert.deepEqual(page.requests.map(request => request.url), ids.map(id => '/song/' + id));
  for (const request of page.requests) {
    assert.equal(request.options.credentials, 'omit');
    assert.equal(request.options.headers, undefined);
  }
  assert.deepEqual(page.scheduled, []);
}

const checks = [];
async function test(name, run) {
  await run();
  checks.push(name);
  console.log('PASS ' + name);
}

(async () => {
  await test('waiting, status checks and a 202 wait for the official response without a lyrics request or retry', () => {
    const p = page();
    assert.equal(p.api.retry, undefined);
    assert.equal(p.api.ensure('../invalid'), null);
    const track = p.api.ensure(firstId);
    assert.equal(track.lyricsStatus, 'waiting');
    assert.equal(track.lyricsSource, '');
    assert.equal(track.lines.length, 0);
    assert(p.observe(firstId, null, 202));
    for (let i = 0; i < 50; i++) assert.equal(p.api.ensure(firstId).lyricsStatus, 'waiting');
    assertCoverRequests(p, [firstId]);
  });

  await test('a response can arrive before the app selects that song', () => {
    const p = page();
    assert(p.observe(otherId.toUpperCase(), {...lyrics, clip_id: otherId.toUpperCase()}));
    assertCoverRequests(p, []);
    const track = p.api.ensure(otherId);
    assert.equal(track.id, otherId);
    assert.equal(track.lyricsStatus, 'ready');
    assert.equal(track.lyricsSource, 'webview');
    assert.equal(track.lyricsHttpStatus, 200);
    assert.equal(track.lines[0].text, 'First line');
    assertCoverRequests(p, [otherId]);
  });

  await test('a mismatched UUID or delayed observation from a previous page is ignored', () => {
    const p = page();
    const oldToken = p.api.observationToken();
    assert.equal(p.observe(firstId, {...lyrics, clip_id: otherId}), false);
    assert.equal(p.observe(firstId, {...lyrics, song_id: otherId}), false);
    assert.equal(p.observe(firstId, {unrelated: true}), false);
    assert.equal(p.api.observeLyrics(firstId, lyrics, 200, oldToken, 'other'), false);
    assert(p.observe(firstId, lyrics));
    p.location.pathname = '/album/new';
    assert.notEqual(p.api.observationToken(), oldToken);
    assert.equal(p.api.observeLyrics(firstId, lyrics, 200, oldToken, 'webview'), false);
    const track = p.api.ensure(firstId);
    assert.equal(track.lyricsStatus, 'waiting');
    assert.equal(track.lines.length, 0);
    assert(p.observe(firstId, lyrics));
    assert.equal(track.lyricsStatus, 'ready');
    assertCoverRequests(p, [firstId]);
  });

  await test('official HTTP outcomes stay local to the song and delayed failures preserve accepted lines', () => {
    const p = page();
    const first = p.api.ensure(firstId);
    const other = p.api.ensure(otherId);
    for (const [status, expected] of [[401,'auth'], [403,'forbidden'], [404,'unavailable'], [429,'rate-limited'], [503,'error']]) {
      assert(p.observe(firstId, null, status));
      assert.equal(first.lyricsStatus, expected);
      assert.equal(first.lyricsHttpStatus, status);
      assert.equal(other.lyricsStatus, 'waiting');
      assert.equal(other.lines.length, 0);
      assert.equal(p.api.ensure(firstId).lyricsStatus, expected);
    }
    assert(p.observe(firstId, {aligned_lyrics: []}));
    assert.equal(first.lyricsStatus, 'unavailable');
    assert.equal(first.lyricsHttpStatus, 200);
    assert(p.observe(firstId, lyrics));
    const acceptedRevision = first.lyricsRevision;
    assert(acceptedRevision > 0);
    for (const status of [202,401,403,404,429,503]) {
      assert.equal(p.observe(firstId, null, status), false);
    }
    assert.equal(p.observe(firstId, {aligned_lyrics: []}), false);
    assert.equal(first.lyricsStatus, 'ready');
    assert.equal(first.lines.length, 3);
    assert.equal(first.lyricsRevision, acceptedRevision);
    assert(p.observe(firstId, lyrics));
    assert(first.lyricsRevision > acceptedRevision, 'a fresh same-song response advances the accepted timing revision');
    assertCoverRequests(p, [firstId, otherId]);
  });

  await test('native lyric data keeps timed lines and bounds text, words, and extra fields', () => {
    const p = page();
    assert(p.observe(firstId, {
      unused: 'fixture-private',
      aligned_lyrics: [
        {text: 'invalid start', start_s: -1, end_s: 3},
        {text: 'invalid order', start_s: 6, end_s: 5},
        {text: 'x'.repeat(800), start_s: 2, end_s: 4, unused: 'fixture-private'}
      ]
    }));
    const first = p.api.ensure(firstId);
    assert.equal(first.lines.length, 1);
    assert.equal(first.lines[0].text.length, 500);
    assert(!JSON.stringify(first).includes('fixture-private'));
    assert(p.observe(otherId, {aligned_words: Array.from({length: 800}, (_, i) => (
      {word: 'x'.repeat(200), start_s: i, end_s: i + 1}
    ))}));
    const line = p.api.ensure(otherId).lines[0];
    assert.equal(line.text.length, 500);
    assert.equal(line.words.length, 300);
  });

  await test('the public song page still supplies cover artwork while lyrics are waiting', async () => {
    const video = 'https://cdn1.suno.ai/public-cover.mp4';
    const image = 'https://cdn1.suno.ai/public-cover.jpg';
    const p = page('/playlist/test', {id: firstId, video_cover_url: video, image_large_url: image});
    const track = p.api.ensure(firstId);
    await new Promise(resolve => setImmediate(resolve));
    assert.equal(track.video, video);
    assert.equal(track.image, image);
    assert.equal(track.coverStatus, 'video');
    assert.equal(track.lyricsStatus, 'waiting');
    assert.equal(track.lyricsRevision, 0);
    assertCoverRequests(p, [firstId]);
  });

  await test('clearing consent data removes cached lines and invalidates in-flight observations', () => {
    const p = page();
    const track = p.api.ensure(firstId);
    assert(p.observe(firstId, lyrics));
    assert(p.observe(otherId, lyrics));
    const oldToken = p.api.observationToken();
    p.api.clearLyrics();
    assert.equal(track.lines.length, 0);
    assert.equal(track.lyricsStatus, 'waiting');
    assert.equal(p.api.observeLyrics(firstId, lyrics, 200, oldToken, 'webview'), false);
    assert.equal(p.api.ensure(otherId).lines.length, 0);
    assertCoverRequests(p, [firstId, otherId]);
  });

  for (const album of [false, true]) {
    await test((album ? 'Album' : 'Playlist') + ' native lyrics reach the OBS lines and stay with the correct song', async () => {
      const p = page(album ? '/album/test' : '/playlist/test');
      const h = playback(4, album, true, p.api);
      const obs = await cover();
      const stateRequests = [];
      obs.context.fetch = async url => {
        stateRequests.push(url);
        const {ready, track, index, tracks} = h.app.state();
        const published = {connected: ready && !!track, lyricsEnabled: true, track, index, count: tracks.length};
        return {ok: true, json: async () => JSON.parse(JSON.stringify(published))};
      };
      const render = () => obs.poll();
      const lineText = () => ['previous','current','next'].map(id => obs.elements[id].textContent);
      h.app.state();
      assert(h.app.start(0));
      await h.flush();
      h.media.currentTime = 6;
      const first = h.app.state().track.id;
      await render();
      assert.deepEqual(lineText(), ['', '', '']);
      assert.equal(obs.elements.message.textContent, '');
      assert.equal(obs.context.window.SunoMiniCover.diagnostics().lyricsStatus, 'waiting');
      assert(p.observe(first, lyrics));
      await render();
      assert.deepEqual(lineText(), ['First line', 'Second line', 'Third line']);
      assert.equal(h.media.currentTime, 6);
      assert.deepEqual(h.clicks, [0]);

      assert(h.app.move(1));
      await h.flush();
      const second = h.app.state().track.id;
      assert.notEqual(second, first);
      assert(p.observe(first, {aligned_lyrics: [{text: 'Late first song', start_s: 0, end_s: 9}]}));
      await render();
      assert.deepEqual(lineText(), ['', '', '']);
      assert(p.observe(second, {aligned_lyrics: [{text: 'Second song', start_s: 0, end_s: 9}]}));
      await render();
      assert.deepEqual(lineText(), ['', 'Second song', '']);
      assert.deepEqual(h.clicks, [0, 1]);
      assert.deepEqual(stateRequests, ['/state', '/state', '/state', '/state']);
      assertCoverRequests(p, [first, second]);
    });
  }
  if (process.argv[2]) {
    fs.writeFileSync(path.join(process.argv[2], 'passive-lyrics-qa.json'),
      JSON.stringify({ok: true, syntheticOnly: true, checks}, null, 2));
  }
  console.log(JSON.stringify({suite: 'passive-lyrics', passed: checks.length, failed: 0}));
})().catch(error => { console.error(error); process.exitCode = 1; });
