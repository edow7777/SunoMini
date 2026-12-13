'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),path=require('node:path'),vm=require('node:vm');
const source=fs.readFileSync(path.join(__dirname,'../player-bridge.js'),'utf8');
function harness(kind='jp-div',disabled=false,drop=false,attachPaused=false){
 const ids=['11111111-2222-3333-4444-555555555555','aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee'];
 let selected=-1,clicks=0,now=0,playCalls=0,playbarClicks=0;
 const listeners={};
 const login={controls:[],compactControls:[],dialogs:[],signInPage:[],blocking:[]};
 const audio={paused:true,ended:false,seeking:false,playbackRate:1,currentTime:0,duration:120,readyState:0,networkState:0,error:null,currentSrc:'',src:'',volume:.5,played:{length:0},play(){playCalls++;this.paused=false;return Promise.resolve();},pause(){this.paused=true;}};
 const select=(i,paused)=>{selected=i;audio.paused=paused;audio.currentTime=paused?0:1;audio.readyState=4;audio.networkState=1;audio.currentSrc='https://cdn1.suno.ai/synthetic-private-'+i+'.mp3';};
 const playbar={...loginElement('Play'),click(){playbarClicks++;audio.error=null;select(selected,false);}};
 const rows=ids.map((id,i)=>{
  const trigger={getAttribute:n=>n==='aria-disabled'&&disabled?'true':null,click(){clicks++;if(!drop)select(i,attachPaused);}};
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
 const document={visibilityState:'visible',addEventListener(name,fn){listeners[name]=fn;},querySelector(s){
  if(s==='audio#active-audio-play')return audio;
  if(s==='main h1')return {textContent:'Synthetic private queue'};
  if(s==='[aria-label="Playbar: Play button"]')return selected>=0&&audio.paused?playbar:null;
  if(s==='a[aria-label^="プレイバー："][href*="/song/"]')return selected>=0?{getAttribute:()=>'/song/'+ids[selected],textContent:'Synthetic private title'}:null;
  return null;
 },querySelectorAll(s){
  if(s==='main ul[aria-label]')return [list];
  if(s==='main ul a[href^="/song/"]')return rows.map(row=>row.querySelector('a[href^="/song/"]'));
  if(s==='dialog[open], [role="dialog"]')return login.dialogs;
  if(s.includes('iframe[title*="challenge"'))return login.blocking;
  if(s.startsWith(':is([data-collapsed][data-show-content],'))return login.controls;
  if(s==='div.sticky button:has(+ button)')return login.compactControls;
  if(s.startsWith('main :is(h1, h2,'))return login.signInPage;
  return [];
 }};
 const context={window:{},document,location:{hostname:'suno.com',pathname:'/playlist/synthetic',href:'https://suno.com/playlist/synthetic'},URL,Date:{now:()=>now},console,
  getComputedStyle:element=>({opacity:element.opacity})};
 vm.runInNewContext(source,context);
 return {app:context.window.SunoMini,audio,login,document,ids,select,playbar,clicks:()=>clicks,playCalls:()=>playCalls,playbarClicks:()=>playbarClicks,
  dispatch(name){listeners[name]?.({target:audio});},advance(ms){now+=ms;},navigate(pathname){
  context.location.pathname=pathname;
  context.location.href='https://suno.com'+pathname;
 }};
}
function loginElement(innerText,{label=null,hiddenAncestor=false,rendered=true,opacity='1'}={}){
 return {innerText,textContent:innerText,opacity,getAttribute:name=>name==='aria-label'?label:null,
  closest:()=>hiddenAncestor?{}:null,checkVisibility({opacityProperty}){
   return rendered && (!opacityProperty || (this.opacity !== '0' && this.parentElement?.opacity !== '0'));
  }};
}
function loginDialog({heading=[],description=[],controls=[],animations=[],...options}={}){
 const dialog={...loginElement('',options),getAnimations:()=>animations,querySelectorAll(selector){
  if(selector==='p')return description;
  if(selector==='button[aria-label]')return controls;
  return heading;
 }};
 for(const child of [...heading,...description,...controls])child.parentElement=dialog;
 return dialog;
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
test('a guest header alone leaves existing row retries available',()=>{
 const h=harness('jp-div',false,true);
 h.login.controls=[loginElement('Log in')];
 assert.equal(h.app.state().sunoLoginState,'signed-out');
 assert(h.app.startTrack(h.ids[0],h.app.state().queueToken));
 h.advance(1400);h.app.state();
 assert.equal(h.clicks(),2);
});
test('explicit row selection plays newly attached unchanged zero-position media once without clicking the row twice',()=>{
 const h=harness('jp-div',false,false,true);
 assert(h.app.startTrack(h.ids[0],h.app.state().queueToken));
 assert.equal(h.app.state().track.playing,false);
 h.advance(700);assert.equal(h.app.state().track.playing,false);
 h.advance(700);assert.equal(h.app.state().track.playing,true);
 h.advance(700);assert.equal(h.app.state().playbackDiagnostics.requestedPending,false);
 assert.equal(h.clicks(),1);assert.equal(h.playCalls(),1);
});
test('same selected track without playable media starts through the visible official Playbar, including a stale source',()=>{
 for(const sourceError of [null,{code:4}]){
  const h=harness();
  h.select(0,true);h.audio.readyState=0;h.audio.networkState=sourceError?3:2;h.audio.error=sourceError;
  assert(h.app.startTrack(h.ids[0],h.app.state().queueToken));
  assert.equal(h.playbarClicks(),1);assert.equal(h.playCalls(),0);assert.equal(h.clicks(),0);
  assert.equal(h.app.state().track.playing,true);
 }
});
test('same-track startup leaves a disabled Playbar, login modal and human challenge to the official UI',()=>{
 for(const block of [h=>{h.playbar.disabled=true;},
    h=>{h.login.dialogs=[loginDialog({heading:[loginElement('Log in to Suno')]})];},
    h=>{h.login.blocking=[loginElement('Security challenge')];}]){
  const h=harness();
  h.select(0,true);h.audio.readyState=0;block(h);
  assert.equal(h.app.startTrack(h.ids[0],h.app.state().queueToken),false);
  assert.equal(h.playbarClicks(),0);assert.equal(h.playCalls(),0);assert.equal(h.clicks(),0);
 }
});
test('an unpaused element without playable media or motion does not acknowledge a pending startup',()=>{
 const h=harness('jp-div',false,false,true);
 assert(h.app.startTrack(h.ids[0],h.app.state().queueToken));
 h.audio.paused=false;h.audio.readyState=0;h.audio.networkState=2;
 assert.equal(h.app.state().playbackDiagnostics.requestedPending,true);
 h.audio.readyState=3;
 assert.equal(h.app.state().playbackDiagnostics.requestedPending,false);
});
test('an already selected playbar ID prevents row clicks while its source is attaching',()=>{
 const h=harness('jp-div',false,false,true);
 assert(h.app.startTrack(h.ids[0],h.app.state().queueToken));
 h.audio.currentSrc='';h.audio.readyState=0;
 h.advance(1400);h.app.state();assert.equal(h.clicks(),1);assert.equal(h.playCalls(),0);
});
test('observed playback, seeking, user pause and timeout never replay from zero',()=>{
 for(const cancel of [h=>h.dispatch('play'),h=>{h.audio.played.length=1;},h=>h.app.seek(0),
    h=>h.app.pause(),h=>h.app.stop(),h=>h.advance(8000)]){
  const h=harness('jp-div',false,false,true);
  assert(h.app.startTrack(h.ids[0],h.app.state().queueToken));h.app.state();
  cancel(h);h.advance(1500);h.app.state();
  assert.equal(h.playCalls(),0);assert.equal(h.clicks(),1);assert(h.audio.paused);
 }
});
test('retry leaves another track, stale source, sign-in and human verification alone',()=>{
 for(const block of [h=>h.select(1,false),h=>{h.audio.currentSrc='https://cdn1.suno.ai/sil-100.mp3';},
    h=>{h.login.dialogs=[loginDialog({heading:[loginElement('Log in to Suno')]})];},
    h=>{h.login.blocking=[loginElement('Security challenge')];}]){
  const h=harness('jp-div',false,false,true);
  assert(h.app.startTrack(h.ids[0],h.app.state().queueToken));h.app.state();
  block(h);h.advance(1500);h.app.state();h.advance(8000);h.app.state();
  assert.equal(h.playCalls(),0);assert.equal(h.clicks(),1);
  if(h.app.state().track.id===h.ids[1])assert(!h.audio.paused);
 }
 const h=harness('jp-div',false,false,true);
 h.select(0,true);const oldSource=h.audio.currentSrc;
 assert(h.app.startTrack(h.ids[1],h.app.state().queueToken));h.audio.currentSrc=oldSource;
 h.app.state();h.advance(1500);h.app.state();
 assert.equal(h.playCalls(),0);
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
test('visible English and Japanese navigation login controls identify guest playback pages',()=>{
 const h=harness();
 assert.equal(h.app.state().sunoLoginState,'');
 h.login.controls=[loginElement(' Log\n in ')];
 assert.equal(h.app.state().sunoLoginState,'signed-out');
 for(const route of ['/album/synthetic','/song/synthetic']){
  h.navigate(route);
  h.login.controls=[loginElement('',{label:'ログイン'})];
  assert.equal(h.app.state().sunoLoginState,'signed-out');
 }
});
test('the unlabelled compact guest header requires a visible Open App sibling',()=>{
 const h=harness();
 const compactControl=loginElement('Log in');
 h.login.compactControls=[compactControl];
 compactControl.nextElementSibling=loginElement('Learn more');
 assert.equal(h.app.state().sunoLoginState,'');
 compactControl.nextElementSibling=loginElement('Open App',{rendered:false});
 assert.equal(h.app.state().sunoLoginState,'');
 compactControl.nextElementSibling=loginElement('Open App');
 assert.equal(h.app.state().sunoLoginState,'signed-out');
});
test('Suno welcome dialog requires its account text and a visible provider button',()=>{
 const h=harness();
 const heading=[loginElement('Ready to make music?')];
 const description=[loginElement('Create an account to get started')];
 const provider=loginElement('',{label:'Continue with Phone'});
 const cookieDialog=loginDialog({heading:[loginElement('We use cookies')]});
 h.login.dialogs=[cookieDialog,loginDialog({heading,description})];
 assert.equal(h.app.state().sunoLoginState,'');
 h.login.dialogs=[loginDialog({heading,description,controls:[loginElement('',{label:'Continue with Apple',rendered:false})]})];
 assert.equal(h.app.state().sunoLoginState,'');
 h.login.dialogs=[loginDialog({heading,description}),loginDialog({controls:[provider]})];
 assert.equal(h.app.state().sunoLoginState,'');
 h.login.dialogs=[cookieDialog,loginDialog({heading,description,controls:[provider]})];
 assert.equal(h.app.state().sunoLoginState,'signed-out');
});
test('only the known running modal entrance may remain unpainted in a hidden WebView',()=>{
 const h=harness();
 const opening={animationName:'slide-in-modal',playState:'running'};
 const options={
  heading:[loginElement('Ready to make music?')],
  description:[loginElement('Create an account to get started')],
  controls:[loginElement('',{label:'Continue with Google'})],
  animations:[opening],
  opacity:'0',
 };
 h.login.dialogs=[loginDialog(options)];
 assert.equal(h.app.state().sunoLoginState,'');
 h.document.visibilityState='hidden';
 assert.equal(h.app.state().sunoLoginState,'signed-out');
 opening.playState='finished';
 assert.equal(h.app.state().sunoLoginState,'');
 opening.playState='running';
 options.controls[0].opacity='0';
 assert.equal(h.app.state().sunoLoginState,'');
 options.controls[0].opacity='1';
 h.login.dialogs=[loginDialog({...options,hiddenAncestor:true})];
 assert.equal(h.app.state().sunoLoginState,'');
 h.login.dialogs=[loginDialog({...options,rendered:false})];
 assert.equal(h.app.state().sunoLoginState,'');
});
test('explicit playback gate takes precedence and clears as the DOM changes',()=>{
 const h=harness();
 h.login.controls=[loginElement('Log in')];
 h.login.dialogs=[loginDialog({heading:[loginElement('Sign up to keep listening')]})];
 assert.equal(h.app.state().sunoLoginState,'playback-limited');
 h.login.dialogs=[loginDialog({description:[loginElement('Create a free account to hear the rest of this song.')]})];
 assert.equal(h.app.state().sunoLoginState,'playback-limited');
 h.login.dialogs=[loginDialog({heading:[loginElement('聴き続けるには、アカウントを作成してください')]})];
 assert.equal(h.app.state().sunoLoginState,'playback-limited');
 h.login.dialogs=[];
 assert.equal(h.app.state().sunoLoginState,'signed-out');
 h.login.controls=[];
 assert.equal(h.app.state().sunoLoginState,'');
});
test('hidden controls, unrelated prompts and audio errors do not imply signed out',()=>{
 const h=harness();
 h.login.controls=[
  loginElement('Log in',{hiddenAncestor:true}),
  loginElement('Log in',{rendered:false}),
  {...loginElement(''),textContent:'Log in'},
  loginElement('Log in to comment'),
 ];
 h.login.dialogs=[
  loginDialog({label:'Sign up to keep listening',hiddenAncestor:true}),
  loginDialog({heading:[loginElement('Sign up to keep listening',{rendered:false}),loginElement('Log in to like this song'),loginElement('Log in')]}),
 ];
 h.audio.error={code:3};
 assert.equal(h.app.state().sunoLoginState,'');
});
test('navigation clears stale playback evidence and requires a visible official sign-in screen',()=>{
 const h=harness();
 const signInDialog=loginDialog({heading:[loginElement('Sign in to Suno')]});
 h.login.dialogs=[signInDialog];
 assert.equal(h.app.state().sunoLoginState,'signed-out');
 h.login.dialogs=[signInDialog,loginDialog({label:'Sign up to keep listening'})];
 assert.equal(h.app.state().sunoLoginState,'playback-limited');
 h.navigate('/signin');
 assert.equal(h.app.state().sunoLoginState,'');
 h.login.signInPage=[loginElement('Sign in')];
 assert.equal(h.app.state().sunoLoginState,'signed-out');
 h.navigate('/oauth/authorize');
 assert.equal(h.app.state().sunoLoginState,'');
});
console.log(JSON.stringify({suite:'playback-row-compatibility',passed,failed:0,syntheticOnly:true}));
