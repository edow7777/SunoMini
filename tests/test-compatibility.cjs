'use strict';
const fs=require('node:fs'),vm=require('node:vm'),path=require('node:path'),assert=require('node:assert/strict');
function load(file,marker,names,transform=s=>s,extra={}) {
  const source=transform(fs.readFileSync(path.join(__dirname,file),'utf8').split(marker)[0]);
  const sandbox={require,__dirname,console,URL,Headers,Request,AbortSignal,module:{exports:{}},...extra};
  vm.runInNewContext(source+'\nmodule.exports={'+names+'};',sandbox);return sandbox.module.exports;
}
const {env,reply,drain,A,B,lyrics,endpoint}=load('lyrics-recovery-tests.js','let passed=0;','env,reply,drain,A,B,lyrics,endpoint');
const {harness:cover}=load('test-cover.cjs','(async()=>{','harness');
function playback(api,album) {
  const {harness}=load('test-modes.cjs','  const checks=[];','harness',s=>s.replace('vm.runInNewContext(source,context);','context.window.SunoMiniMedia=mediaApi;vm.runInNewContext(source,context);'),{mediaApi:api});
  return harness(4,album,true);
}
const checks=[];
async function test(name,fn){await fn();checks.push(name);console.log('PASS '+name);}
(async()=>{
  await test('WebView response recovers missing Clerk without an API/auth request',async()=>{
    const e=env({exposed:false});const a=e.api.ensure(A);await e.advance(16000);e.api.ensure(A);
    assert.equal(a.lyricsStatus,'session-unavailable');
    assert(e.api.observeLyrics(A,lyrics,200,e.api.observationToken(),'webview'));
    assert.equal(a.lyricsStatus,'ready');assert.equal(a.lyricsSource,'webview');assert.equal(e.requests.length,0);assert.equal(e.tokens.length,0);
  });
  await test('auth capability diagnostics expose only availability flags',async()=>{
    const e=env();const a=e.api.ensure(A);await drain();assert.equal(a.authLibraryExposed,true);assert.equal(a.authAccessorAvailable,true);assert(!JSON.stringify(a).includes('secret'));assert(!JSON.stringify(a).includes('s1'));
  });
  await test('missing auth library and logged-out library are distinguishable without credentials',async()=>{
    const unavailable=env({exposed:false}).api.ensure(A),signedOut=env({login:false}).api.ensure(A);
    assert.equal(unavailable.authLibraryExposed,false);assert.equal(unavailable.authAccessorAvailable,false);assert.equal(signedOut.authLibraryExposed,true);assert.equal(signedOut.authAccessorAvailable,false);
  });
  await test('auth diagnostics follow a session change without a token read for diagnosis',async()=>{
    const e=env({exposed:false});const a=e.api.ensure(A);await drain();assert.equal(e.tokens.length,0);e.window.Clerk={loaded:true,session:null};e.api.ensure(A);await drain();assert.equal(a.authLibraryExposed,true);assert.equal(a.authAccessorAvailable,false);assert.equal(e.tokens.length,0);
  });
  for(const album of [false,true])await test((album?'Album':'Playlist')+' current UUID receives native lyrics and ignores late previous-song response',async()=>{
    const e=env({exposed:false}),h=playback(e.api,album);h.app.state();h.app.start(0);await h.flush();
    let s=h.app.state();assert.equal(s.track.id,s.track.media.id);
    e.api.observeLyrics(s.track.id,lyrics,200,e.api.observationToken(),'webview');assert.equal(h.app.state().track.media.lyricsStatus,'ready');
    const first=s.track.id;h.app.move(1);await h.flush();s=h.app.state();
    e.api.observeLyrics(first,{aligned_lyrics:[{text:'late old song',start_s:0,end_s:9}]},200,e.api.observationToken(),'webview');
    assert.notEqual(s.track.id,first);assert.equal(s.track.id,s.track.media.id);assert.equal(s.track.media.lines.length,0);
    e.api.observeLyrics(s.track.id,lyrics,200,e.api.observationToken(),'webview');assert.equal(h.app.state().track.media.lines[0].text,'first');
  });
  await test('mismatched response UUID is rejected',async()=>{const e=env({exposed:false});e.api.ensure(A);assert.equal(e.api.observeLyrics(A,{...lyrics,clip_id:B},200,e.api.observationToken(),'webview'),false);assert.equal(e.api.ensure(A).lines.length,0);});
  await test('response delayed across observable session change is rejected',async()=>{const e=env({login:false}),token=e.api.observationToken();e.window.Clerk.session=e.session;assert.equal(e.api.observeLyrics(A,lyrics,200,token,'webview'),false);});
  await test('native empty lyrics and 404 become unavailable without a false login error',async()=>{
    const e=env({exposed:false}),token=e.api.observationToken();e.api.observeLyrics(A,{aligned_lyrics:[]},200,token,'webview');
    assert.equal(e.api.ensure(A).lyricsStatus,'unavailable');assert.equal(e.api.ensure(A).lyricsHttpStatus,200);
    e.api.observeLyrics(B,null,404,token,'webview');assert.equal(e.api.ensure(B).lyricsStatus,'unavailable');assert.equal(e.api.ensure(B).lyricsHttpStatus,404);
  });
  await test('fetch observer handles empty response and official older endpoint without changing the response',async()=>{
    const e=env({exposed:false,responses:[reply(200,{aligned_words:[]})]});const result=await e.window.fetch(endpoint(A).replace('/v2/',''));await drain();assert.equal(result.status,200);assert.equal(e.api.ensure(A).lyricsStatus,'unavailable');
  });
  await test('host observer does not interrupt automatic 401 refresh',async()=>{
    let finish;const e=env({responses:[()=>new Promise(r=>finish=r),reply()]});const a=e.api.ensure(A);await drain();
    assert.equal(e.api.observeLyrics(A,null,401,e.api.observationToken(),'webview'),false);finish(reply(401));await drain();assert.equal(a.lyricsStatus,'ready');assert.equal(e.tokens.length,2);
  });
  await test('late native 401/403/404 never replace successfully received lyrics',async()=>{
    const e=env({exposed:false}),token=e.api.observationToken();e.api.observeLyrics(A,lyrics,200,token,'webview');
    for(const status of [401,403,404])assert.equal(e.api.observeLyrics(A,null,status,token,'webview'),false);
    assert.equal(e.api.ensure(A).lyricsStatus,'ready');assert.equal(e.api.ensure(A).lines.length,2);
  });
  await test('native payload never exports unknown authentication fields',async()=>{
    const e=env({exposed:false});e.api.observeLyrics(A,{...lyrics,authorization:'synthetic-private',cookie:'synthetic-private'},200,e.api.observationToken(),'webview');
    assert(!JSON.stringify(e.api.ensure(A)).includes('synthetic-private'));assert(!JSON.stringify(e.api.ensure(A)).includes('sessionGeneration'));
  });
  await test('legacy word-only payload is bounded',async()=>{
    const e=env({exposed:false});e.api.observeLyrics(A,{aligned_words:Array.from({length:800},(_,i)=>({word:'x'.repeat(200),start_s:i,end_s:i+1}))},200,e.api.observationToken(),'webview');
    const line=e.api.ensure(A).lines[0];assert.equal(line.text.length,500);assert.equal(line.words.length,300);
  });
  await test('disconnected local state shows waiting hint and returns automatically',async()=>{
    const c=await cover();assert.equal(c.elements.connection.hidden,true);c.state.connected=false;c.tick(4000);await c.poll();
    assert.equal(c.elements.card.hidden,true);assert.equal(c.elements.connection.hidden,false);assert.equal(c.context.window.SunoMiniCover.diagnostics().connection,'waiting');
    c.state.connected=true;await c.poll();c.frame();assert.equal(c.elements.card.hidden,false);assert.equal(c.elements.connection.hidden,true);
  });
  for(const failure of ['http','network','json'])await test('Cover '+failure+' failure remains visible and reconnects',async()=>{
    const c=await cover(),working=c.context.fetch;c.tick(4000);
    c.context.fetch=failure==='network'?async()=>{throw Error('synthetic-private');}:async()=>({ok:failure!=='http',json:async()=>{throw Error('synthetic-private');}});
    await c.poll();assert.equal(c.elements.card.hidden,true);assert.equal(c.elements.connection.hidden,false);assert(!c.elements['connection-message'].textContent.includes('synthetic-private'));
    c.context.fetch=working;await c.poll();assert.equal(c.elements.card.hidden,false);assert.equal(c.elements.connection.hidden,true);
  });
  await test('JavaScript rendering failure keeps animation alive and recovers',async()=>{
    const c=await cover(),position=c.context.SunoLyricsTimeline.position;c.context.SunoLyricsTimeline.position=()=>{throw Error('synthetic-private');};
    c.frame();assert.equal(c.context.window.SunoMiniCover.diagnostics().displayError,true);assert.equal(c.elements.connection.hidden,false);
    c.context.SunoLyricsTimeline.position=position;c.frame();assert.equal(c.context.window.SunoMiniCover.diagnostics().displayError,false);assert.equal(c.elements.connection.hidden,true);
  });
  await test('manual connection retry invokes state poll without replaying the track',async()=>{
    const c=await cover();c.tick(4000);c.state.connected=false;await c.poll();c.state.connected=true;
    c.context.clearTimeout=()=>{};c.elements['connection-retry'].onclick();await c.flush();assert.equal(c.elements.connection.hidden,true);assert.equal(c.state.track.position,2);
  });
  await test('Cover supports browsers without AbortSignal.timeout',async()=>{
    const c=await cover();let cancelled=0;c.context.AbortSignal={};c.context.AbortController=class {constructor(){this.signal={};}abort(){cancelled++;}};c.context.clearTimeout=()=>{};
    await c.poll();assert.equal(c.elements.card.hidden,false);assert.equal(c.elements.connection.hidden,true);assert.equal(cancelled,0);
  });
  await test('fallback timeout aborts stalled state fetch and the next poll recovers',async()=>{
    const c=await cover(),working=c.context.fetch,timers=[];c.context.AbortSignal={};
    c.context.AbortController=class {constructor(){this.signal={};}abort(){this.signal.cancel?.();}};
    c.context.setTimeout=(fn,delay)=>{timers.push({fn,delay});return timers.length;};c.context.clearTimeout=()=>{};
    c.context.fetch=async(_,options)=>new Promise((_,reject)=>options.signal.cancel=()=>reject(Error('aborted')));
    const pending=c.poll();await c.flush();const timeout=timers.find(t=>t.delay===2000);assert(timeout);timeout.fn();await pending;
    assert.equal(c.context.window.SunoMiniCover.diagnostics().connection,'offline');assert.equal(c.elements.connection.hidden,false);
    c.context.fetch=working;await c.poll();assert.equal(c.elements.connection.hidden,true);
  });
  const result={ok:true,syntheticOnly:true,checks};if(process.argv[2])fs.writeFileSync(path.join(process.argv[2],'compatibility-qa.json'),JSON.stringify(result,null,2));console.log(JSON.stringify({suite:'compatibility',passed:checks.length,failed:0}));
})().catch(error=>{console.error(error);process.exitCode=1;});
