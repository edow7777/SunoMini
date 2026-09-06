const fs=require('node:fs'),vm=require('node:vm'),assert=require('node:assert/strict'),path=require('node:path');
async function harness(){
  let now=0,watchdog,pollAgain,animation,replacements=0,loads=0,frameId=0;
  const elements={},events={};
  const el=id=>elements[id]??={textContent:'',hidden:false,dataset:{},style:{},removeAttribute(name){delete this[name];}};
  function video(){return {id:'motion',hidden:true,dataset:{},style:{},paused:true,currentTime:0,duration:10,readyState:4,frames:new Map(),
    play(){this.paused=false;return Promise.resolve();},pause(){this.paused=true;},load(){loads++;this.currentTime=0;},
    requestVideoFrameCallback(f){const id=++frameId;this.frames.set(id,f);return id;},cancelVideoFrameCallback(id){this.frames.delete(id);},
    cloneNode(){const result=video();result.dataset={...this.dataset};result.src=this.src;return result;},replaceWith(next){elements.motion=next;replacements++;},removeAttribute(name){delete this[name];}};}
  elements.motion=video();
  const state={connected:true,index:0,count:1,lyricsEnabled:true,track:{id:'test',title:'Track',artist:'Artist',playing:true,position:2,duration:100,media:{id:'test',video:'https://cdn1.suno.ai/cover.mp4',lines:[{text:'Lyric',start:0,end:10}],lyricsStatus:'ready'}}};
  const context={window:{addEventListener:(name,f)=>events[name]=f},document:{hidden:false,getElementById:el,addEventListener:(name,f)=>events[name]=f},performance:{now:()=>now},URL,AbortSignal,Promise,
    setInterval:f=>{watchdog=f;},setTimeout:f=>{pollAgain=f;},requestAnimationFrame:f=>{animation=f;},fetch:async()=>({ok:true,json:async()=>state})};
  vm.createContext(context);vm.runInContext(fs.readFileSync(path.join(__dirname,'../web/lyrics-timeline.js'),'utf8'),context);vm.runInContext(fs.readFileSync(path.join(__dirname,'../web/cover.js'),'utf8'),context);
  const flush=async()=>{for(let i=0;i<8;i++)await Promise.resolve();};await flush();
  return {state,elements,context,flush,get video(){return elements.motion;},get replacements(){return replacements;},get loads(){return loads;},
    tick(t,moving=false,frames=false){now=t;if(moving)elements.motion.currentTime=(t/1000)%10;if(frames){const current=elements.motion;for(const [id,f]of [...current.frames]){current.frames.delete(id);f();}}watchdog();},
    resize(){events.resize();},async poll(){await pollAgain();await flush();},frame(){animation();}};
}
(async()=>{
  const checks=[];
  const moving=await harness();
  for(let t=500;t<=20000;t+=500){if(t===1000||t===6000)moving.resize();moving.tick(t,true,true);}assert.equal(moving.replacements,0);checks.push('normal frames and looping survive resize without reloading');
  const frozen=await harness();frozen.tick(500,true,true);frozen.resize();
  for(let t=1000;t<=2500;t+=500)frozen.tick(t,true,false);
  assert.equal(frozen.replacements,1);assert.equal(frozen.video.dataset.resizeRecoveries,'1');assert.equal(frozen.state.track.position,2);checks.push('resize freezes with advancing currentTime detected by missing frames; video only rebuilt');
  for(let t=3000;t<=12000;t+=500)frozen.tick(t,true,true);assert.equal(frozen.replacements,1);checks.push('recovery settles without repeated reloads');
  const debounce=await harness();for(let t=0;t<=1000;t+=100){debounce.tick(t);debounce.resize();}debounce.tick(2500);assert.equal(debounce.replacements,0);debounce.tick(3000);assert.equal(debounce.replacements,1);checks.push('continuous resize is coalesced');
  const paused=await harness();paused.state.track.playing=false;await paused.poll();paused.resize();for(let t=500;t<=12000;t+=500)paused.tick(t);assert.equal(paused.replacements,0);assert(paused.video.paused);checks.push('intentional pause and resize never restart cover video');
  moving.state.lyricsEnabled=false;await moving.poll();moving.frame();assert.equal(moving.elements.lyrics.hidden,true);moving.state.lyricsEnabled=true;await moving.poll();assert.equal(moving.elements.lyrics.hidden,false);assert.equal(moving.replacements,0);checks.push('lyrics toggle changes visibility only');
  const capped=await harness();for(let t=500;t<=24000;t+=500){capped.tick(t);await capped.flush();}assert.equal(capped.replacements,2);assert.equal(capped.video.dataset.state,'stalled');checks.push('unrelated persistent stall still limited to two retries');
  const changed=await harness();changed.resize();changed.state.track.id='next';changed.state.track.media.video='https://cdn1.suno.ai/next.mp4';await changed.poll();changed.tick(2000,true,true);assert.equal(changed.replacements,0);checks.push('track change cancels an obsolete resize probe');
  if(process.argv[2])fs.writeFileSync(path.join(process.argv[2],'cover-qa.json'),JSON.stringify({ok:true,checks},null,2));console.log(JSON.stringify({ok:true,checks:checks.length}));
})().catch(e=>{console.error(e);process.exitCode=1;});
