const assert=require('node:assert/strict'),fs=require('node:fs'),path=require('node:path');
const {harness}=require('./test-modes.cjs');
const checks=[];
async function test(name,run){await run();checks.push(name);}
(async()=>{
  await test('album DOM without row artist/art uses album header; Japanese transport labels',async()=>{
    const h=harness(8,true,true),s=h.app.state();
    assert(s.ready);assert.equal(s.tracks.length,8);assert.equal(s.tracks[0].artist,'Album Artist');assert.equal(s.tracks[0].cover,'https://cdn2.suno.ai/album.jpeg');
    assert(h.app.start(2));await h.flush();assert.equal(h.app.state().index,2);assert.equal(h.app.state().track.title,'Track 2');
    h.app.pause();assert(h.media.paused);assert(await h.app.resume());assert(!h.media.paused);
    h.app.setTrackEnabled(h.ids[2],false);await h.flush();assert.equal(h.selected(),3);
  });
  for(const album of [false,true])for(const shuffle of [false,true])for(const repeatMode of ['off','all','one']){
    await test(`${album?'album':'playlist'} / shuffle=${shuffle} / repeat=${repeatMode}: OFF never plays, ON returns same position`,async()=>{
      const h=harness(5,album);h.app.state({shuffle,repeatMode});h.app.setTrackEnabled(h.ids[1],false);h.app.setTrackEnabled(h.ids[3],false);
      const s=h.app.state();assert.equal(s.playableCount,3);assert.equal(s.tracks.length,5);assert.equal(s.tracks[1].enabled,false);assert.equal(s.tracks[3].enabled,false);
      assert.equal(h.app.start(1),false);assert(await h.app.resume());await h.flush();
      for(let i=0;i<12;i++){h.app.move(1);await h.flush();assert(![1,3].includes(h.selected()));h.finish();await h.flush();assert(![1,3].includes(h.selected()));}
      const before=h.app.state().tracks.map(t=>t.id).join('|');assert(h.app.setTrackEnabled(h.ids[1],true));
      assert.equal(h.app.state().tracks[1].enabled,true);assert.equal(h.app.state().tracks.map(t=>t.id).join('|'),before);assert(h.app.start(1));
    });
  }
  await test('sequential next/previous skip OFF; repeat-off boundaries reflected in canNext/canPrevious',async()=>{
    const h=harness(5);h.app.state({repeatMode:'off'});h.app.setTrackEnabled(h.ids[0],false);h.app.setTrackEnabled(h.ids[2],false);h.app.setTrackEnabled(h.ids[4],false);
    h.app.start(1);assert.equal(h.app.state().canPrevious,false);assert.equal(h.app.state().canNext,true);
    h.app.move(1);assert.equal(h.selected(),3);assert.equal(h.app.state().canNext,false);assert.equal(h.app.move(1),false);
    h.app.move(-1);assert.equal(h.selected(),1);h.app.configure({repeatMode:'all'});h.app.move(-1);assert.equal(h.selected(),3);
  });
  await test('playing current OFF advances; paused OFF stays paused; natural repeat-one cannot replay OFF',async()=>{
    const h=harness();h.app.state({repeatMode:'one'});h.app.start(1);h.app.setTrackEnabled(h.ids[1],false);await h.flush();assert.equal(h.selected(),2);assert(!h.media.paused);
    h.finish();await h.flush();assert.equal(h.selected(),2);h.app.pause();h.app.setTrackEnabled(h.ids[2],false);assert(h.media.paused);
    assert(await h.app.resume());assert(![1,2].includes(h.selected()));
  });
  await test('OFF current at repeat-off end stops instead of wrapping; restored ON is manual resume',async()=>{
    const h=harness();h.app.state({repeatMode:'off'});h.app.start(3);h.app.setTrackEnabled(h.ids[3],false);
    assert(h.media.paused);assert.equal(h.media.currentTime,0);h.app.setTrackEnabled(h.ids[3],true);assert(h.media.paused);assert(await h.app.resume());
  });
  await test('all OFF stops, owns duplicate ended, blocks start/toggle/next/previous, and ON does not auto-play',async()=>{
    const h=harness();h.app.state();h.app.start(0);
    for(const id of h.ids)h.app.setTrackEnabled(id,false);
    assert(h.media.paused);assert.equal(h.app.state().playableCount,0);assert.equal(h.app.state().canNext,false);assert.equal(h.app.state().canPrevious,false);
    const clicked=h.clicks.length;assert.equal(h.app.move(1),false);assert.equal(h.app.move(-1),false);assert.equal(h.app.start(0),false);assert.equal(await h.app.toggle(),false);
    h.finish();h.finish();assert.equal(h.clicks.length,clicked);h.external(0);assert(h.media.paused,'late SUNO playback for OFF must pause');
    h.app.setTrackEnabled(h.ids[2],true);assert(h.media.paused);assert(await h.app.resume());assert.equal(h.selected(),2);
  });
  await test('shuffle history skips OFF in both directions without replaying consumed tracks',async()=>{
    const h=harness(6);h.app.state({shuffle:true,repeatMode:'off'});h.app.start(0);h.app.move(1);const b=h.selected();h.app.move(1);const c=h.selected();
    h.app.setTrackEnabled(h.ids[b],false);h.app.move(-1);assert.equal(h.selected(),0);h.app.move(1);assert.equal(h.selected(),c);
    const played=[0,b,c];while(h.app.move(1)){played.push(h.selected());}
    assert.equal(new Set(played).size,6);assert.equal(played.length,6);h.app.setTrackEnabled(h.ids[b],true);h.app.move(-1);h.app.move(-1);h.app.move(-1);h.app.move(-1);assert.equal(h.selected(),b);
  });
  await test('hydration preserves OFF; navigation to another queue and back clears OFF',async()=>{
    const h=harness();h.app.state();h.app.setTrackEnabled(h.ids[1],false);h.list(false);assert.equal(h.app.state().tracks[1].enabled,false);
    h.list(true);assert.equal(h.app.state().tracks[1].enabled,false);h.location.pathname='/album/other';assert.equal(h.app.state().tracks[1].enabled,true);
    h.app.setTrackEnabled(h.ids[1],false);h.location.pathname='/playlist/test';assert.equal(h.app.state().tracks[1].enabled,true);
    const fresh=harness();assert.equal(fresh.app.state().tracks[1].enabled,true);
  });
  await test('shuffle append after OFF forward-history tail preserves consumed order',async()=>{
    const h=harness(6);h.app.state({shuffle:true,repeatMode:'off'});h.app.start(0);h.app.move(1);const b=h.selected();h.app.move(1);const c=h.selected();
    h.app.move(-1);h.app.move(-1);assert.equal(h.selected(),0);h.app.setTrackEnabled(h.ids[b],false);h.app.setTrackEnabled(h.ids[c],false);
    const played=[0,b,c];while(h.app.move(1)){await h.flush();played.push(h.selected());}
    assert.equal(played.length,6);assert.equal(new Set(played).size,6);
  });
  await test('native toggle uses live state and stale queued OFF cannot affect another loaded queue',async()=>{
    const h=harness();const token=h.app.state().queueToken;
    assert(h.app.toggleTrackEnabled(h.ids[1],token));assert.equal(h.app.state().tracks[1].enabled,false);
    assert(h.app.toggleTrackEnabled(h.ids[1],token));assert.equal(h.app.state().tracks[1].enabled,true);
    h.location.pathname='/album/other';assert.equal(h.app.toggleTrackEnabled(h.ids[1],token),false);assert.equal(h.app.state().tracks[1].enabled,true);
    h.location.pathname='/playlist/test';assert.equal(h.app.setTrackEnabled(h.ids[1],false,token),false);assert.equal(h.app.state().tracks[1].enabled,true);
    const fresh=h.app.state().queueToken;assert(h.app.toggleTrackEnabled(h.ids[1],fresh));assert.equal(h.app.state().tracks[1].enabled,false);
  });
  await test('OFF pending target cancels retry; OFF previous audio during pending next preserves requested target',async()=>{
    const h=harness();h.app.state();h.app.start(0);h.delay(true);h.app.move(1);h.app.setTrackEnabled(h.ids[1],false);
    assert.equal(h.clicks.at(-1),2);h.complete();await h.flush();assert.equal(h.selected(),2);
    const other=harness();other.app.state();other.app.start(0);other.delay(true);other.app.move(1);other.app.setTrackEnabled(other.ids[0],false);
    assert.equal(other.clicks.at(-1),1);other.complete();await other.flush();assert.equal(other.selected(),1);assert(!other.media.paused);
    const blocked=harness();blocked.app.state();blocked.drop(99);blocked.app.start(0);blocked.app.setTrackEnabled(blocked.ids[0],false);
    for(let i=0;i<9;i++){blocked.advance(1100);await blocked.flush();}assert.equal(blocked.clicks.filter(i=>i===0).length,1);
  });
  await test('one ON track under every mode; invalid IDs/types leave queue unchanged',async()=>{
    for(const repeatMode of ['off','all','one']){
      const h=harness(2);h.app.state({shuffle:true,repeatMode});h.app.setTrackEnabled(h.ids[0],false);h.app.resume();await h.flush();assert.equal(h.selected(),1);
      h.finish();await h.flush();assert.equal(h.media.paused,repeatMode==='off');
      assert.equal(h.app.setTrackEnabled('invalid',false),false);assert.equal(h.app.setTrackEnabled(h.ids[1],'false'),false);assert.equal(h.app.state().playableCount,1);
    }
  });
  if(process.argv[2])fs.writeFileSync(path.join(process.argv[2],'queue-off-qa.json'),JSON.stringify({ok:true,checks},null,2));
  console.log(JSON.stringify({ok:true,checks:checks.length}));
})().catch(e=>{console.error(e);process.exitCode=1;});
