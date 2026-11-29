'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),path=require('node:path'),vm=require('node:vm');
const source=fs.readFileSync(path.join(__dirname,'../player-bridge.js'),'utf8');
function harness(kind='jp-div',disabled=false,drop=false){
 const ids=['11111111-2222-3333-4444-555555555555','aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee'];
 let selected=-1,clicks=0,now=0;
 const audio={paused:true,ended:false,seeking:false,playbackRate:1,currentTime:0,duration:120,readyState:0,networkState:0,error:null,currentSrc:'',src:'',volume:.5,play(){this.paused=false;return Promise.resolve();},pause(){this.paused=true;}};
 const rows=ids.map((id,i)=>{
  const trigger={getAttribute:n=>n==='aria-disabled'&&disabled?'true':null,click(){clicks++;if(drop)return;selected=i;audio.paused=false;audio.currentTime=1;audio.readyState=4;audio.networkState=1;audio.currentSrc='https://cdn1.suno.ai/synthetic-private.mp3';}};
  const link={href:'https://suno.com/song/'+id,textContent:'Synthetic private title '+i,closest:s=>s==='[role="group"]'?row:null};
  const row={innerText:'Synthetic private title\n2:00\n',scrollIntoView(){},querySelector(s){
   if(s==='a[href^="/song/"]')return link;
   if(s==='a[href^="/@"]')return {textContent:'Synthetic private artist'};
   if(s==='[aria-label^="Play "]'&&kind==='en-div')return trigger;
   if(s==='button[aria-label$="を再生"]'&&kind==='jp-button')return trigger;
   if(s==='[role="button"][aria-label$="を再生"]'&&kind==='jp-div')return trigger;
   return null;
  }};return row;
 });
 const list={getAttribute:()=>String(rows.length),querySelectorAll:s=>s==='[role="group"][data-clip-status]'?rows:[]};
 const document={addEventListener(){},querySelector(s){
  if(s==='audio#active-audio-play')return audio;
  if(s==='main h1')return {textContent:'Synthetic private queue'};
  if(s==='a[aria-label^="プレイバー："][href*="/song/"]')return selected>=0?{getAttribute:()=>'/song/'+ids[selected],textContent:'Synthetic private title'}:null;
  return null;
 },querySelectorAll(s){
  if(s==='main ul[aria-label]')return [list];
  if(s==='main ul a[href^="/song/"]')return rows.map(row=>row.querySelector('a[href^="/song/"]'));
  return [];
 }};
 const context={window:{},document,location:{hostname:'suno.com',pathname:'/playlist/synthetic',href:'https://suno.com/playlist/synthetic'},URL,Date:{now:()=>now},console};
 vm.runInNewContext(source,context);
 return {app:context.window.SunoMini,audio,clicks:()=>clicks,advance(ms){now+=ms;}};
}
let passed=0;function test(name,run){run();passed++;console.log('PASS '+name);}
for(const kind of ['jp-div','jp-button','en-div'])test(kind+' playback trigger reaches real bridge state',()=>{
 const h=harness(kind);assert(h.app.state().ready);assert(h.app.start(0));const s=h.app.state();assert.equal(h.clicks(),1);assert(s.track.playing);assert.equal(s.index,0);assert.equal(s.playbackDiagnostics.lastStartTriggerFound,true);assert.equal(s.playbackDiagnostics.audioReadyState,4);assert.equal(s.playbackDiagnostics.currentIdPresent,true);
});
test('unrelated non-actionable Japanese label is never selected',()=>{const h=harness('jp-span');h.app.state();h.app.start(0);assert.equal(h.clicks(),0);assert.equal(h.app.state().playbackDiagnostics.lastStartTriggerFound,false);});
test('disabled role button remains unclicked and diagnosed unavailable',()=>{const h=harness('jp-div',true);h.app.state();h.app.start(0);const d=h.app.state().playbackDiagnostics;assert.equal(h.clicks(),0);assert.equal(d.lastStartTriggerFound,true);assert.equal(d.requestedTriggerAvailable,false);});
test('pending styled DIV retry is bounded and diagnostics reflect actual media',()=>{
 const h=harness('jp-div',false,true);h.app.state();h.app.start(0);let d=h.app.state().playbackDiagnostics;assert.equal(d.requestedPending,true);assert.equal(d.requestedTriggerAvailable,true);assert.equal(d.audioHasSource,false);assert.equal(d.audioPaused,true);
 for(let i=0;i<10;i++){h.advance(1100);h.app.state();}assert.equal(h.clicks(),3);assert.equal(h.app.state().playbackDiagnostics.requestedPending,false);
});
test('diagnostics use strict bool and integer allowlist without text URLs IDs or auth',()=>{
 const h=harness();h.app.state();h.app.start(0);h.audio.error={code:3,message:'Synthetic private error'};const d=h.app.state().playbackDiagnostics;
 const bools=['audioPresent','audioPaused','audioHasSource','currentIdPresent','requestedTriggerAvailable','requestedPending','lastStartTriggerFound'];
 const ints=['audioReadyState','audioNetworkState','audioErrorCode','expected','queueCount'];
 assert.deepEqual(Object.keys(d).sort(),[...bools,...ints].sort());for(const k of bools)assert.equal(typeof d[k],'boolean');for(const k of ints)assert(Number.isInteger(d[k]));assert.equal(d.audioErrorCode,3);assert(!JSON.stringify(d).includes('Synthetic'));assert(!JSON.stringify(d).includes('https'));assert(!JSON.stringify(d).includes('11111111'));
});
test('playback samples the audio clock and suppresses prediction on a stall, pause or seek',()=>{
 const h=harness();h.app.state();h.app.start(0);h.advance(10000);
 let track=h.app.state().track;assert.equal(track.position,1);assert.equal(track.positionObservedAt,10000);assert.equal(track.positionRate,1);
 h.advance(700);track=h.app.state().track;assert.equal(track.position,1);assert.equal(track.positionRate,0);
 h.advance(700);h.audio.currentTime=1.5;assert.equal(h.app.state().track.positionRate,1);
 h.audio.seeking=true;h.audio.currentTime=0.5;track=h.app.state().track;assert.equal(track.position,0.5);assert.equal(track.positionRate,0);
 h.audio.seeking=false;h.audio.readyState=2;h.audio.currentTime=0.6;assert.equal(h.app.state().track.positionRate,0);
 h.audio.paused=true;h.audio.readyState=4;h.audio.currentTime=0.7;assert.equal(h.app.state().track.positionRate,0);
});
console.log(JSON.stringify({suite:'playback-row-compatibility',passed,failed:0,syntheticOnly:true}));
