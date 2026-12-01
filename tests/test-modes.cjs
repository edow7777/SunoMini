const fs=require('node:fs'),vm=require('node:vm'),assert=require('node:assert/strict'),path=require('node:path');
const source=fs.readFileSync(path.join(__dirname,'../player-bridge.js'),'utf8');
function harness(count=4, album=false, japanese=false, mediaApi, probeOnly=false) {
  const ids=Array.from({length:count},(_,i)=>`00000000-0000-4000-8000-${String(i+1).padStart(12,'0')}`);
  let selected=-1,time=0,delayed=false,pending=-1,blocked=-1,now=0,visible=count,seed=42,dropped=0,listPresent=true;
  const listeners={},clicks=[],media={duration:200,volume:1,ended:false,paused:true,
    get currentTime(){return time;},set currentTime(v){time=v;this.ended=false;},
    play(){this.paused=false;this.ended=false;return Promise.resolve();},pause(){this.paused=true;}};
  const activate=i=>{selected=i;media.currentSrc='https://cdn1.suno.ai/'+ids[i]+'.mp3';media.currentTime=0;media.play();listeners.playing?.({target:media});};
  const rows=ids.map((id,index)=>{const link={href:'https://suno.com/song/'+id,textContent:'Track '+index,closest:()=>rows[index]};return {
    innerText:'Track '+index+'\n3:20\n',scrollIntoView(){},querySelector(s){
      if(s==='a[href^="/song/"]')return link;
      if(s==='img')return album?null:{getAttribute:()=>'',src:''};
      if(s==='a[href^="/@"]')return album?null:{textContent:'Artist'};
      if(s===(japanese?'button[aria-label$="を再生"]':'[aria-label^="Play "]'))return {getAttribute:()=>index===blocked?'true':null,click(){clicks.push(index);if(dropped>0){dropped--;return;}if(delayed)pending=index;else activate(index);}};
    }};});
  const list={getAttribute:()=>String(count),querySelectorAll:()=>rows.slice(0,visible)};
  const location={hostname:'suno.com',pathname:album?'/album/test':'/playlist/test',href:'https://suno.com/playlist/test'};
  const document={addEventListener:(name,fn)=>listeners[name]=fn,querySelector(s){
    if(s==='audio#active-audio-play')return selected<0?null:media;
    if(s==='main h1')return {textContent:'Queue test'};
    if(s==='main img[alt]')return album?{src:'https://cdn2.suno.ai/album.jpeg'}:null;
    if(s==='main a[href^="/@"]:not(:has(img))')return album?{textContent:'Album Artist'}:null;
    if(s==='a[aria-label^="プレイバー："][href*="/song/"]'&&japanese)return selected<0?null:{textContent:'Track '+selected,getAttribute:()=>'/song/'+ids[selected]};
    if(s==='a[aria-label^="プレイバー："][href^="/@"]'&&japanese)return {textContent:'Artist'};
    if(s.includes('プレイバー：再生ボタン')&&japanese)return media.paused?{click:()=>media.play()}:null;
    if(s.includes('プレイバー：一時停止ボタン')&&japanese)return !media.paused?{click:()=>media.pause()}:null;
    if(japanese&&s.includes('Playbar:'))return null;
    if(s.includes('Playbar: Title for '))return selected<0?null:{getAttribute:()=>'/song/'+ids[selected]};
    if(s.includes('Playbar: Artist for '))return {textContent:'Artist'};
    if(s.includes('Playbar: Play button'))return media.paused?{click:()=>media.play()}:null;
    if(s.includes('Playbar: Pause button'))return !media.paused?{click:()=>media.pause()}:null;
    return null;
  },querySelectorAll(s){
    if(s==='main ul[aria-label]')return listPresent?[list]:[];
    if(s==='main ul a[href^="/song/"]')return listPresent?rows.slice(0,visible).map(row=>row.querySelector('a[href^="/song/"]')):[];
    if(s.includes('Playbar: Title for '))return japanese?[]:[{textContent:'Track '+selected}];
    return [];
  }};
  const math=Object.create(Math);math.random=()=>{seed=(seed*1664525+1013904223)>>>0;return seed/2**32;};
  const context={window:{SunoMiniMedia:mediaApi,SunoMiniPlaylistProbeOnly:probeOnly},document,location,URL,console,Math:math,Date:{now:()=>now}};vm.runInNewContext(source,context);
  const app=context.window.SunoMini;
  return {app,probe:context.window.SunoMiniPlaylistProbe,media,ids,location,clicks,selected:()=>selected,finish(){media.currentTime=200;media.ended=true;media.paused=true;let stopped=false;listeners.ended({target:media,stopImmediatePropagation(){stopped=true;}});return stopped;},
    async flush(){for(let i=0;i<4;i++)await Promise.resolve();app.state();},list(present){listPresent=present;},drop(n){dropped=n;},delay(value){delayed=value;},complete(){activate(pending);},block(i){blocked=i;},visible(n){visible=n;},advance(ms){now+=ms;},external(i){activate(i);}};
}
  const checks=[];async function test(name,fn){await fn();checks.push(name);}
module.exports={harness};
if(require.main===module)(async()=>{
  await test('same-playlist DOM replacement preserves queue and deferred start; new navigation clears it',async()=>{
    const h=harness();h.app.state();h.list(false);assert.equal(h.app.state().ready,true);assert.equal(h.app.start(2),true);h.list(true);h.advance(1200);await h.flush();assert.equal(h.selected(),2);
    h.list(false);h.location.pathname='/playlist/new';assert.equal(h.app.state().ready,false);assert.equal(h.app.state().tracks.length,0);
  });
  await test('unhandled first click after page load retries same song, bounded to two attempts',async()=>{
    const h=harness();h.app.state({shuffle:true});h.drop(1);h.app.start(2);assert.equal(h.selected(),-1);h.advance(1200);await h.flush();assert.equal(h.selected(),2);assert.deepEqual(h.clicks,[2,2]);
    const unavailable=harness();unavailable.app.state();unavailable.drop(99);unavailable.app.start(1);
    for(let i=0;i<10;i++){unavailable.advance(1100);await unavailable.flush();}
    assert.equal(unavailable.clicks.length,3);assert.match(unavailable.app.state().error,/読み込み/);
    const disabled=harness();disabled.app.state();disabled.block(1);disabled.app.start(1);disabled.advance(1200);disabled.block(-1);await disabled.flush();assert.equal(disabled.selected(),1);
  });
  await test('all: natural last-to-first, off: no wrap and duplicate ended remains owned',async()=>{
    const h=harness();h.app.state();h.app.start(3);await h.flush();assert(h.finish());await h.flush();assert.equal(h.selected(),0);
    h.app.configure({repeatMode:'off'});h.app.start(3);await h.flush();assert.equal(h.app.move(1),false);assert(h.finish());assert(h.finish());assert.equal(h.selected(),3);assert.equal(h.app.state().managed,false);
    await h.app.resume();assert.equal(h.selected(),0);
  });
  for(const random of [false,true])await test(`one + shuffle=${random}: only natural end repeats; manual next/previous works`,async()=>{
    const h=harness();h.app.state({shuffle:random,repeatMode:'one'});h.app.start(1);await h.flush();h.finish();await h.flush();assert.equal(h.selected(),1);assert.equal(h.media.currentTime,0);
    h.app.move(1);await h.flush();assert.notEqual(h.selected(),1);h.app.move(-1);await h.flush();assert.equal(h.selected(),1);
  });
  await test('shuffle/off: each track once, history back/forward, stop at exhausted cycle',async()=>{
    const h=harness();h.app.state({shuffle:true,repeatMode:'off'});h.app.start(0);await h.flush();const played=[0];
    h.app.move(1);await h.flush();const second=h.selected();h.app.move(-1);await h.flush();assert.equal(h.selected(),0);h.app.move(1);await h.flush();assert.equal(h.selected(),second);played.push(second);
    for(let i=0;i<2;i++){h.finish();await h.flush();played.push(h.selected());}
    assert.equal(new Set(played).size,4);h.finish();assert(h.media.paused);assert.equal(h.app.state().managed,false);
  });
  await test('shuffle/all: complete cycles and no same song across cycle boundary',async()=>{
    const h=harness();h.app.state({shuffle:true,repeatMode:'all'});h.app.start(0);await h.flush();let last=0;
    for(let cycle=0;cycle<12;cycle++){const group=cycle===0?[0]:[];for(let i=group.length;i<4;i++){h.finish();await h.flush();assert.notEqual(h.selected(),last);last=h.selected();group.push(last);}assert.equal(new Set(group).size,4);}
  });
  await test('mode changes and polling preserve time, paused state, and shuffle progress',async()=>{
    const h=harness();h.app.state({shuffle:true,repeatMode:'off'});h.app.start(0);await h.flush();h.app.move(1);await h.flush();const second=h.selected();h.media.currentTime=61;h.app.pause();
    for(let i=0;i<20;i++)h.app.state({shuffle:true,repeatMode:'off',volume:.3});assert.equal(h.media.currentTime,61);assert(h.media.paused);assert.equal(h.media.volume,.3);
    const played=[0,second];h.app.move(1);await h.flush();played.push(h.selected());h.app.move(1);await h.flush();played.push(h.selected());assert.equal(new Set(played).size,4);
  });
  await test('rapid next uses requested target; pause while loading survives delayed playback',async()=>{
    const h=harness();h.app.state();h.app.start(0);await h.flush();h.delay(true);h.app.move(1);h.app.move(1);assert.deepEqual(h.clicks.slice(-2),[1,2]);h.app.pause();h.complete();await h.flush();assert.equal(h.selected(),2);assert(h.media.paused);
    await h.app.toggle();assert.equal(h.media.paused,false);await h.app.toggle();assert(h.media.paused);h.app.stop();assert.equal(h.media.currentTime,0);
    h.external(2);await h.flush();assert.equal(h.media.paused,false,'A later explicit SUNO play must remain usable');
  });
  await test('failed next does not consume random order; stale load reports error',async()=>{
    const h=harness();h.app.state({shuffle:true,repeatMode:'off'});h.app.start(0);await h.flush();h.app.move(1);await h.flush();const target=h.selected();h.app.move(-1);await h.flush();h.block(target);assert.equal(h.app.move(1),false);h.block(-1);h.app.move(1);await h.flush();assert.equal(h.selected(),target);
    h.delay(true);h.app.move(1);h.advance(9000);assert.match(h.app.state().error,/読み込み/);assert(h.media.paused);
  });
  for(const mode of ['off','all','one'])await test(`one-song playlist: ${mode}`,async()=>{
    const h=harness(1);h.app.state({shuffle:true,repeatMode:mode});await h.app.resume();await h.flush();h.finish();await h.flush();assert.equal(h.selected(),0);assert.equal(h.media.paused,mode==='off');
  });
  await test('empty/incomplete queue, invalid commands, external selection and navigation reset',async()=>{
    const empty=harness(0);assert.equal(empty.app.state().ready,false);assert.equal(empty.app.start(0),false);assert.equal(await empty.app.resume(),false);
    const h=harness();h.visible(2);assert.equal(h.app.state().ready,false);assert.equal(h.app.start(0),false);h.visible(4);h.app.state({shuffle:true});h.app.start(0);await h.flush();h.app.move(1);await h.flush();h.external((h.selected()+1)%4);h.app.state();assert.equal(h.app.state().canPrevious,false);assert.equal(h.app.move(99),false);
    h.location.pathname='/playlist/other';h.app.state();assert.equal(h.app.state().managed,false);assert.equal(h.app.state().canPrevious,false);
  });
  if(process.argv[2])fs.writeFileSync(path.join(process.argv[2],'modes-qa.json'),JSON.stringify({ok:true,checks},null,2));console.log(JSON.stringify({ok:true,checks:checks.length}));
})().catch(e=>{console.error(e);process.exitCode=1;});
