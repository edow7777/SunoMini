'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const code = fs.readFileSync(path.resolve(__dirname, '../media-bridge.js'), 'utf8');
const id = 'feed0000-0000-4000-8000-000000000001';
const other = 'feed0000-0000-4000-8000-000000000002';

async function run() {
  const req = [];
  const location = new URL('https://suno.com/playlist/' + other);
  let status = 200;
  const window = {SunoMini: {expectsLyrics: item => item === id},
    fetch: async (url, opts) => { req.push([url, opts]); return {status, headers: {get: () => '90'}}; }};
  vm.runInNewContext(code, {window, location, AbortController, URL, setTimeout, clearTimeout, AbortSignal});
  const api = window.SunoMiniMedia;
  assert.equal(req.length, 0);
  assert.equal(api.requestTiming(other), false);
  assert.equal(api.requestTiming(id + '/bad'), false);
  location.pathname = '/song/' + id;
  assert.equal(api.requestTiming(id), false);
  location.href = 'https://example.net/album/' + other;
  assert.equal(api.requestTiming(id), false);
  location.href = 'https://suno.com/album/' + other;
  assert.equal(req.length, 0);
  assert.equal(api.requestTiming(id), true);
  assert.equal(req[0][0], '/a/api/gen/' + id + '/aligned_lyrics/v2/');
  const opts = req[0][1];
  assert.equal(opts.headers, undefined);
  assert.equal(opts.credentials, 'same-origin');
  assert.equal(opts.mode, 'same-origin');
  assert.equal(opts.redirect, 'error');
  assert.equal(opts.signal.aborted, false);
  api.cancelTiming();
  assert.equal(opts.signal.aborted, true);
  api.requestTiming(id);
  const before = api.observationToken();
  api.clearLyrics();
  assert.equal(req[1][1].signal.aborted, true);
  assert.notEqual(api.observationToken(), before);
  status = 429;
  api.requestTiming(id);
  await new Promise(resolve => setImmediate(resolve));
  assert.equal(api.requestTiming(id), false);
  assert.equal(req.length, 3);
  console.log('PASS opt-in dispatch, matching song, single origin, cancellation, revocation and rate limit');
}
run().catch(e => {console.error(e); process.exitCode = 1;});
