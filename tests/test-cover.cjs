const fs=require('node:fs'),vm=require('node:vm'),assert=require('node:assert/strict'),path=require('node:path');
async function harness(hash=''){
  let now=0,watchdog,pollAgain,replacements=0,loads=0,frameId=0,artDeadline;
  let timerId=0, scheduled=0, animationFrames=0;
  const elements={},events={},timers=new Map(),writes=[],paints=[];
  const fades=[];
  const canvas=()=>({width:0,height:0,hidden:true,style:{},parentElement:{clientWidth:640,clientHeight:640},
    getContext(){return {canvas:this,drawImage(){},globalAlpha:1};},animate(keyframes,options){
      let finish,canceled=false;const finished=new Promise(resolve=>finish=resolve);
      const fade={keyframes,options,finished,finish,cancel(){canceled=true;},get canceled(){return canceled;}};fades.push(fade);return fade;
    }});
  const el=id=>elements[id]??=(id==='outgoing-art'?canvas():{
    text:'',hidden:true,dataset:{},style:new Proxy({}, {set(style, property, value) {
      writes.push({id,property,value,at:now});style[property]=value;return true;
    }}),
    get textContent(){return this.text;},
    set textContent(value){writes.push({id,property:'textContent',value,at:now});this.text=value;},
    removeAttribute(name){delete this[name];}
  });
  function video(){return {id:'motion',hidden:true,dataset:{},style:{},paused:true,currentTime:0,duration:10,readyState:4,frames:new Map(),
    play(){this.paused=false;return Promise.resolve();},pause(){this.paused=true;},load(){loads++;this.currentTime=0;},
    requestVideoFrameCallback(f){const id=++frameId;this.frames.set(id,f);return id;},cancelVideoFrameCallback(id){this.frames.delete(id);},
    cloneNode(){const result=video();result.dataset={...this.dataset};result.src=this.src;return result;},replaceWith(next){elements.motion=next;replacements++;},removeAttribute(name){delete this[name];}};}
  elements.motion=video();
  const state={connected:true,index:0,count:1,lyricsEnabled:true,track:{id:'test',title:'Track',artist:'Artist',playing:true,position:2,duration:100,media:{id:'test',video:'https://cdn1.suno.ai/cover.mp4',lines:[{text:'Lyric',start:0,end:10}],lyricsStatus:'ready'}}};
  const context={window:{location:{hash},addEventListener:(name,f)=>events[name]=f},document:{hidden:false,getElementById:el,createElement:canvas,addEventListener:(name,f)=>events[name]=f},performance:{now:()=>now},Date:{now:()=>10000+now},URL,AbortSignal,Promise,
    getComputedStyle:element=>({opacity:element.style.opacity??'1'}),clearTimeout:id=>timers.delete(id),
    setInterval:f=>{watchdog=f;},setTimeout:(f,delay)=>{
      if(delay===4000){artDeadline=f;return f;}
      if(delay===350){pollAgain=f;return f;}
      scheduled++;timers.set(++timerId,{f,at:now+delay});return timerId;
    },requestAnimationFrame:f=>{animationFrames++;paints.push(f);},fetch:async()=>({ok:true,json:async()=>JSON.parse(JSON.stringify(state))})};
  vm.createContext(context);vm.runInContext(fs.readFileSync(path.join(__dirname,'../web/lyrics-timeline.js'),'utf8'),context);vm.runInContext(fs.readFileSync(path.join(__dirname,'../web/cover.js'),'utf8'),context);
  const flush=async()=>{for(let i=0;i<8;i++)await Promise.resolve();};await flush();
  return {state,elements,context,flush,writes,get video(){return elements.motion;},get replacements(){return replacements;},get loads(){return loads;},
    get scheduled(){return scheduled;},get pending(){return timers.size;},get animationFrames(){return animationFrames;},
    tick(t,moving=false,frames=false){
      for(;;){
        const next=[...timers].sort((a,b)=>a[1].at-b[1].at)[0];
        if(!next || next[1].at>t)break;
        timers.delete(next[0]);now=next[1].at;next[1].f();
      }
      now=t;if(moving)elements.motion.currentTime=(t/1000)%10;if(frames){const current=elements.motion;for(const [id,f]of [...current.frames]){current.frames.delete(id);f();}}watchdog();
    },
    fades,artTimeout(){artDeadline();},paint(){for(const f of paints.splice(0))f();},
    imageLoaded(){elements.cover.naturalWidth=640;elements.cover.naturalHeight=640;elements.cover.currentSrc=elements.cover.src;elements.cover.onload();},
    resize(){events.resize();},async poll(){await pollAgain();await flush();}};
}
module.exports={harness};
if(require.main===module)(async()=>{
  const checks=[];
  for (const hash of ['', '#player']) {
    const cover = await harness(hash);
    const media = cover.state.track.media;
    const lines = media.lines;
    media.lines = [];
    for (const status of ['waiting', 'auth', 'forbidden', 'rate-limited', 'error', 'unavailable', 'mcp-not-found', 'mcp-unavailable']) {
      media.lyricsStatus = status;
      await cover.poll();
      assert.equal(cover.elements.current.textContent, '');
      assert.equal(cover.elements.message.textContent.length > 0, hash === '#player', status);
      if (hash === '#player' && status === 'waiting') {
        assert.match(cover.elements.message.textContent, /公式の歌詞を開く/);
      }
      if (hash === '#player' && status === 'mcp-not-found') {
        assert.equal(cover.elements.message.textContent, '現在のSuno接続ではこの曲の同期時刻を取得できませんでした');
      }
      assert.equal(cover.elements.title.textContent, 'Track');
      assert.equal(cover.video.src, media.video);
    }
    media.lyricsStatus = 'ready';
    media.lines = lines;
    await cover.poll();
    assert.equal(cover.elements.current.textContent, 'Lyric');
    assert.equal(cover.elements.message.textContent, '');
    checks.push(hash ? 'player cover shows waiting and error hints and then timed lyrics' :
      'OBS cover keeps art and title during silent lyric wait and renders incoming timed lyrics');
  }
  for (const hash of ['', '#player']) {
    const fallback = await harness(hash);
    const {track} = fallback.state;
    const media = track.media;
    const words = 'First line\n\nSecond line';
    Object.assign(media, {lines: [], lyricsStatus: 'mcp-not-found', publicLyrics: words});
    await fallback.poll();
    assert.equal(fallback.elements['public-lyrics'].hidden, false);
    assert.equal(fallback.elements['public-lyrics-text'].textContent, words);
    assert.equal(fallback.elements.current.textContent, '');
    assert.equal(fallback.elements.message.textContent, '');
    fallback.elements['public-lyrics-scroll'].scrollTop = 30;
    await fallback.poll();
    assert.equal(fallback.elements['public-lyrics-scroll'].scrollTop, 30);
    media.lines = [{text: 'Timed line', start: 3, end: 9}];
    await fallback.poll();
    assert.equal(fallback.elements['public-lyrics'].hidden, true);
    assert.equal(fallback.elements.message.textContent, 'INTRO');
    media.lines = [{text: '', start: 0, end: null}];
    media.lyricsSource = 'local-lrc';
    await fallback.poll();
    assert.equal(fallback.elements['public-lyrics'].hidden, true);
    assert.equal(fallback.elements.current.textContent, '');
    media.lines = [];
    fallback.state.lyricsEnabled = false;
    await fallback.poll();
    assert.equal(fallback.elements['public-lyrics'].hidden, true);
    assert.equal(fallback.elements['public-lyrics-text'].textContent, '');
    fallback.state.lyricsEnabled = true;
    track.id = 'another-song';
    await fallback.poll();
    assert.equal(fallback.elements['public-lyrics'].hidden, true);
    checks.push((hash ? 'desktop' : 'OBS') + ' shows only the current permitted public text and gives timed cues priority');
  }
  const synced=await harness();
  Object.assign(synced.state.track,{position:9.8,positionObservedAt:10000,positionRate:1});
  synced.state.track.media.lines=[{text:'Earlier',start:8,end:10},{text:'Next',start:10,end:11}];
  await synced.poll();
  synced.tick(150);assert.equal(synced.elements.current.textContent,'Earlier');
  synced.tick(250);assert.equal(synced.elements.current.textContent,'Next');
  await synced.poll();assert.equal(synced.elements.current.textContent,'Next');
  assert.equal(synced.context.SunoLyricsTimeline.position(synced.state.track,15000),11);
  checks.push('a delayed native sample reaches a measured lyric boundary and an identical poll cannot rewind it');
  Object.assign(synced.state.track,{position:9.8,positionObservedAt:10250,positionRate:0});
  await synced.poll();synced.tick(800);assert.equal(synced.elements.current.textContent,'Earlier');
  Object.assign(synced.state.track,{playing:false,position:9.8,positionObservedAt:10000,positionRate:1});
  await synced.poll();assert.equal(synced.elements.current.textContent,'Earlier');
  Object.assign(synced.state.track,{playing:true,position:10.5,positionObservedAt:10800,positionRate:1});
  await synced.poll();assert.equal(synced.elements.current.textContent,'Next');
  Object.assign(synced.state.track,{position:8,positionObservedAt:10800,positionRate:0});
  await synced.poll();assert.equal(synced.elements.current.textContent,'Earlier');
  Object.assign(synced.state.track,{id:'another',position:0,positionObservedAt:0,positionRate:0});
  synced.state.track.media={id:'another',lines:[{text:'Independent',start:0,end:3}]};
  await synced.poll();assert.equal(synced.elements.current.textContent,'Independent');
  assert.equal(synced.context.SunoLyricsTimeline.position({position:9.8,playing:true,duration:12},15000),9.8);
  checks.push('stalled, paused, sought, replaced and older samples keep their own media position');
  const bounded=await harness();
  const {track: boundedTrack}=bounded.state;
  Object.assign(boundedTrack,{positionObservedAt:10000,positionRate:1});
  boundedTrack.media.lines=[
    {text:'Brief',start:2.08,end:2.14},{text:'Following',start:2.14,end:2.33},
    {text:'Later',start:2.33,end:3.2},{text:'Beyond sample',start:3.3,end:4}
  ];
  bounded.context.document.hidden=true;
  await bounded.poll();
  assert.equal(bounded.elements.message.textContent,'INTRO');
  const scheduled=bounded.scheduled, writes=bounded.writes.length;
  bounded.tick(60);await bounded.poll();
  assert.equal(bounded.scheduled,scheduled);
  assert.equal(bounded.writes.length,writes);
  bounded.tick(100);assert.equal(bounded.elements.current.textContent,'Brief');
  bounded.tick(150);assert.equal(bounded.elements.current.textContent,'Following');
  bounded.tick(1400);
  assert.equal(bounded.elements.current.textContent,'Later');
  assert.equal(bounded.elements.progress.style.width,'3.2%');
  assert.equal(bounded.pending,0);
  assert.equal(bounded.animationFrames,0);
  const progressWrites=bounded.writes.filter(write=>write.id==='progress');
  assert(progressWrites.length>=5 && progressWrites.length<=6);
  for(let i=1;i<progressWrites.length;i++)assert(progressWrites[i].at-progressWrites[i-1].at>=250);
  const settled=bounded.writes.length;
  bounded.tick(1500);await bounded.poll();
  assert.equal(bounded.pending,0);
  assert.equal(bounded.writes.length,settled);
  checks.push('hidden Cover renders short cues between bounded progress writes, and an expired or duplicate anchor adds no wakeups');
  Object.assign(boundedTrack,{position:40,positionObservedAt:11500});
  await bounded.poll();
  assert.equal(bounded.elements.progress.style.width,'40%');
  assert.equal(bounded.elements.time.textContent,'0:40');
  assert.equal(bounded.pending,1);
  bounded.state.connected=false;
  bounded.tick(1600);await bounded.poll();
  assert.equal(bounded.pending,0);
  assert.equal(bounded.elements.card.hidden,false);
  bounded.state.connected=true;
  Object.assign(boundedTrack,{playing:false,position:50,positionObservedAt:11600});
  await bounded.poll();
  assert.equal(bounded.elements.time.textContent,'0:50');
  assert.equal(bounded.pending,0);
  checks.push('seek and pause update immediately while disconnect cancels scheduling during the stale-card grace period');
  for (const lyricsSource of ['local-lrc', 'shared-lrc']) {
    const cover = await harness('#player');
    const {track} = cover.state;
    Object.assign(track, {position:6, playing:false});
    Object.assign(track.media, {lyricsSource, lines:[
      {text:'Previous cue',start:1,end:null},{text:'Original',start:2,end:null},
      {text:'',start:8,end:null},{text:'Next cue',start:9,end:null}
    ]});
    const cueTexts = () => ['previous','current','next'].map(id => cover.elements[id].textContent);
    await cover.poll();
    assert.deepEqual(cueTexts(), ['Previous cue','Original','']);
    assert.equal(cover.elements.message.textContent, '');
    track.media.lines = track.media.lines.map(line => line.text === 'Original' ? {...line,text:'Edited'} : line);
    await cover.poll();
    assert.deepEqual(cueTexts(), ['Previous cue','Edited','']);
    track.position = 8.5;
    await cover.poll();
    assert.deepEqual(cueTexts(), ['', '', '']);
    assert.equal(cover.elements.message.textContent, '');
    track.position = 6;
    await cover.poll();
    assert.deepEqual(cueTexts(), ['Previous cue','Edited','']);
    checks.push(lyricsSource + ' preserves paused cues and timed blanks without fabricating an instrumental gap');
  }
  const moving=await harness();
  for(let t=500;t<=20000;t+=500){if(t===1000||t===6000)moving.resize();moving.tick(t,true,true);}assert.equal(moving.replacements,0);checks.push('normal frames and looping survive resize without reloading');
  const frozen=await harness();frozen.tick(500,true,true);frozen.resize();
  for(let t=1000;t<=2500;t+=500)frozen.tick(t,true,false);
  assert.equal(frozen.replacements,1);assert.equal(frozen.video.dataset.resizeRecoveries,'1');assert.equal(frozen.state.track.position,2);checks.push('resize freezes with advancing currentTime detected by missing frames; video only rebuilt');
  for(let t=3000;t<=12000;t+=500)frozen.tick(t,true,true);assert.equal(frozen.replacements,1);checks.push('recovery settles without repeated reloads');
  const debounce=await harness();for(let t=0;t<=1000;t+=100){debounce.tick(t);debounce.resize();}debounce.tick(2500);assert.equal(debounce.replacements,0);debounce.tick(3000);assert.equal(debounce.replacements,1);checks.push('continuous resize is coalesced');
  const paused=await harness();paused.state.track.playing=false;await paused.poll();paused.resize();for(let t=500;t<=12000;t+=500)paused.tick(t);assert.equal(paused.replacements,0);assert(paused.video.paused);checks.push('intentional pause and resize never restart cover video');
  moving.state.lyricsEnabled=false;await moving.poll();assert.equal(moving.elements.lyrics.hidden,true);moving.state.lyricsEnabled=true;await moving.poll();assert.equal(moving.elements.lyrics.hidden,false);assert.equal(moving.replacements,0);checks.push('lyrics toggle changes visibility only');
  const capped=await harness();for(let t=500;t<=24000;t+=500){capped.tick(t);await capped.flush();}assert.equal(capped.replacements,2);assert.equal(capped.video.dataset.state,'stalled');checks.push('unrelated persistent stall still limited to two retries');
  const changed=await harness();changed.resize();changed.state.track.id='next';changed.state.track.media.video='https://cdn1.suno.ai/next.mp4';await changed.poll();changed.tick(2000,true,true);assert.equal(changed.replacements,0);checks.push('track change cancels an obsolete resize probe');
  const art=await harness();
  art.video.onloadeddata();
  art.paint();assert.equal(art.video.style.opacity,'0');
  art.paint();assert.equal(art.video.style.opacity,'1');
  assert.equal(art.animationFrames,2);
  checks.push('video reveal retains its two-frame handoff without a persistent animation loop');
  art.state.track.media.image='https://cdn1.suno.ai/first.jpg';await art.poll();art.imageLoaded();
  assert.equal(art.fades.length,0);assert.equal(art.elements.cover.hidden,false);
  art.state.track.media.image='https://cdn1.suno.ai/second.jpg';await art.poll();
  assert.equal(art.elements['outgoing-art'].hidden,false);assert.equal(art.fades.length,0);
  art.imageLoaded();assert.equal(art.fades.length,1);assert.equal(art.fades[0].options.duration,600);
  art.fades[0].finish();await art.flush();assert.equal(art.elements['outgoing-art'].hidden,true);
  checks.push('previous art remains while loading; 600ms fade begins only once replacement is ready');
  art.state.track.media.image='https://cdn1.suno.ai/third.jpg';await art.poll();art.imageLoaded();
  const obsolete=art.fades.at(-1);art.state.track.media.image='https://cdn1.suno.ai/fourth.jpg';await art.poll();
  assert.equal(obsolete.canceled,true);art.imageLoaded();obsolete.finish();await art.flush();
  assert.equal(art.elements['outgoing-art'].hidden,false);art.fades.at(-1).finish();await art.flush();
  assert.equal(art.elements['outgoing-art'].hidden,true);assert.equal(art.replacements,0);
  checks.push('rapid skip cancels old fade without hiding newer transition or rebuilding video');
  art.state.track.media.image='https://cdn1.suno.ai/never-loads.jpg';await art.poll();art.artTimeout();
  assert.equal(art.context.window.SunoMiniCover.diagnostics().artWaiting,false);
  assert.equal(art.context.window.SunoMiniCover.diagnostics().artFading,true);
  checks.push('failed or stalled artwork cannot retain the previous song indefinitely');
  if(process.argv[2])fs.writeFileSync(path.join(process.argv[2],'cover-qa.json'),JSON.stringify({ok:true,checks},null,2));console.log(JSON.stringify({ok:true,checks:checks.length}));
})().catch(e=>{console.error(e);process.exitCode=1;});
