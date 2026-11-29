'use strict';
const fs=require('node:fs'),vm=require('node:vm'),path=require('node:path'),assert=require('node:assert/strict');
const code=fs.readFileSync(path.join(__dirname,'..','media-bridge.js'),'utf8');
const A='11111111-2222-3333-4444-555555555555',B='aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee';
const lyrics={aligned_lyrics:[{text:'first',start_s:1,end_s:4,words:[]},{text:'second',start_s:5,end_s:8,words:[]}]};
const endpoint=id=>'https://studio-api-prod.suno.com/api/gen/'+id+'/aligned_lyrics/v2/';
function reply(status=200,data=lyrics,headers={}) {
 return {status,ok:status>=200&&status<300,headers:{get:n=>headers[n]??null},json:async()=>data,text:async()=>'',clone(){return reply(status,data,headers);}};
}
const drain=async()=>{for(let n=0;n<40;n++)await Promise.resolve();};
function env(options={}) {
 let clock=100000,sequence=0;const timers=new Map(),requests=[],tokens=[];
 const responses=options.responses||[];
 const session={id:'s1',getToken:async opts=>{tokens.push(opts);return opts?.skipCache?'fresh-secret-token':'cached-secret-token';}};
 const window={Clerk:{loaded:true,session:options.login===false?null:session}};
 if(options.exposed===false)delete window.Clerk;
 window.fetch=async(input,init)=>{
  const url=typeof input==='string'?input:input.url;
  if(url.startsWith('/song/'))return reply(200,{});
  requests.push({url,init});const result=responses.length?responses.shift():reply();
  if(result instanceof Error)throw result;
  return typeof result==='function'?result(url,init):result;
 };
 class FakeDate extends Date {static now(){return clock;}}
 const context={window,location:{hostname:'suno.com',href:'https://suno.com/playlist/test'},URL,Headers,Request,Date:FakeDate,
  AbortSignal:{timeout:()=>({})},DOMParser:class{parseFromString(){return {scripts:[]};}},
  setTimeout(fn,ms){const id=++sequence;timers.set(id,{at:clock+ms,fn});return id;},clearTimeout(id){timers.delete(id);},console};
 vm.runInNewContext(code,context);
 return {window,requests,tokens,session,api:window.SunoMiniMedia,async advance(ms){clock+=ms;for(const [id,t] of [...timers])if(t.at<=clock){timers.delete(id);t.fn();}await drain();}};
}
let passed=0;
async function test(name,fn){await fn();passed++;console.log('PASS '+name);}
(async()=>{
 await test('successful lyrics and bounded public data',async()=>{const e=env();let v=e.api.ensure(A);await drain();assert.equal(v.lyricsStatus,'ready');assert.equal(v.lines.length,2);assert(!JSON.stringify(v).includes('secret'));assert(!JSON.stringify(v).includes('session'));});
 await test('401 refreshes Clerk token once and recovers',async()=>{const e=env({responses:[reply(401),reply()]});const v=e.api.ensure(A);await drain();assert.equal(v.lyricsStatus,'ready');assert.equal(e.tokens.length,2);assert.equal(e.tokens[1].skipCache,true);assert.equal(e.requests[1].init.headers.Authorization,'Bearer fresh-secret-token');});
 await test('persistent 401 is auth failure, not permanently blocked',async()=>{const e=env({responses:[reply(401),reply(401),reply()]});const v=e.api.ensure(A);await drain();assert.equal(v.lyricsStatus,'auth');e.api.ensure(A);await drain();assert.equal(e.requests.length,2);await e.advance(30001);e.api.ensure(A);await drain();assert.equal(v.lyricsStatus,'ready');});
 await test('403 is track-local and does not disable another song',async()=>{const e=env({responses:[reply(403),reply()]});const a=e.api.ensure(A);await drain();assert.equal(a.lyricsStatus,'forbidden');const b=e.api.ensure(B);await drain();assert.equal(b.lyricsStatus,'ready');assert.equal(e.requests.length,2);});
 await test('429 respects Retry-After across tracks and manual retry',async()=>{const e=env({responses:[reply(429,{}, {'Retry-After':'5'}),reply()]});const a=e.api.ensure(A);await drain();assert.equal(a.lyricsStatus,'rate-limited');const b=e.api.ensure(B);await drain();e.api.retry(B);await drain();assert.equal(b.lyricsStatus,'rate-limited');assert.equal(e.requests.length,1);await e.advance(5001);e.api.ensure(B);await drain();assert.equal(b.lyricsStatus,'ready');assert.equal(e.requests.length,2);});
 await test('429 without Retry-After uses a finite 60s cooldown',async()=>{const e=env({responses:[reply(429),reply()]});const a=e.api.ensure(A);await drain();await e.advance(59000);e.api.retry(A);await drain();assert.equal(e.requests.length,1);await e.advance(1001);e.api.ensure(A);await drain();assert.equal(a.lyricsStatus,'ready');});
 await test('late login recovers the same cached song without page reload',async()=>{const e=env({login:false});const a=e.api.ensure(A);await drain();assert.equal(a.lyricsStatus,'login');e.window.Clerk.session=e.session;e.api.ensure(A);await drain();assert.equal(a.lyricsStatus,'ready');});
 await test('new session invalidates a previous failed cache entry',async()=>{const e=env({responses:[reply(403),reply()]});const a=e.api.ensure(A);await drain();e.window.Clerk.session={...e.session,id:'s2'};e.api.ensure(A);await drain();assert.equal(a.lyricsStatus,'ready');});
 await test('sign-out does not accept an old in-flight response',async()=>{let finish;const e=env({responses:[()=>new Promise(resolve=>{finish=resolve;})]});const a=e.api.ensure(A);await drain();e.window.Clerk.session=null;e.api.ensure(A);finish(reply());await drain();e.api.ensure(A);await drain();assert.equal(a.lyricsStatus,'login');assert.equal(a.lines.length,0);});
 await test('network failure retries automatically with no page reload',async()=>{const e=env({responses:[Error('offline'),reply()]});const a=e.api.ensure(A);await drain();assert.equal(a.lyricsStatus,'error');await e.advance(10001);e.api.ensure(A);await drain();assert.equal(a.lyricsStatus,'ready');});
 await test('missing lyrics are distinct from authentication errors',async()=>{const e=env({responses:[reply(404)]});const a=e.api.ensure(A);await drain();assert.equal(a.lyricsStatus,'unavailable');assert.equal(a.lyricsHttpStatus,404);});
 await test('manual retry recovers 403 without replaying the track',async()=>{const e=env({responses:[reply(403),reply()]});const a=e.api.ensure(A);await drain();await e.advance(3001);e.api.retry(A);await drain();assert.equal(a.lyricsStatus,'ready');assert.equal(e.requests.length,2);});
 await test('missing global Clerk is not asserted to be signed out',async()=>{const e=env({exposed:false});let a=e.api.ensure(A);await drain();assert.equal(a.lyricsStatus,'loading');await e.advance(16000);e.api.ensure(A);await drain();assert.equal(a.lyricsStatus,'session-unavailable');});
 await test('SUNO native successful response supplies lyrics without global Clerk',async()=>{const e=env({exposed:false});await e.window.fetch(endpoint(A));await drain();const a=e.api.ensure(A);assert.equal(a.lyricsStatus,'ready');assert.equal(a.lines[0].text,'first');});
 await test('native fetch observer preserves response and ignores other hosts',async()=>{const e=env({login:false});const r=await e.window.fetch('https://example.invalid/api/gen/'+A+'/aligned_lyrics/v2/');await drain();assert.equal(r.status,200);const a=e.api.ensure(A);assert.equal(a.lyricsStatus,'login');});
 await test('invalid ids never generate network requests',async()=>{const e=env();assert.equal(e.api.ensure('../../session'),null);assert.equal(e.api.retry('not-a-uuid'),null);await drain();assert.equal(e.requests.length,0);});
 await test('malformed timing data and excess line text are sanitized',async()=>{const e=env({responses:[reply(200,{aligned_lyrics:[{text:'bad',start_s:-1,end_s:3},{text:'x'.repeat(800),start_s:2,end_s:4},{text:'bad',start_s:6,end_s:5}]})]});const a=e.api.ensure(A);await drain();assert.equal(a.lines.length,1);assert.equal(a.lines[0].text.length,500);});
 await test('token timeout releases the request slot and allows recovery',async()=>{const e=env();e.session.getToken=()=>new Promise(()=>{});const a=e.api.ensure(A);await drain();await e.advance(15001);assert.equal(a.lyricsStatus,'error');e.session.getToken=async()=> 'new-secret-token';await e.advance(10001);e.api.ensure(A);await drain();assert.equal(a.lyricsStatus,'ready');});
 await test('simultaneous track checks use one automatic lyric request at a time',async()=>{const e=env();const a=e.api.ensure(A),b=e.api.ensure(B);await drain();assert.equal(a.lyricsStatus,'ready');assert.equal(e.requests.length,1);e.api.ensure(B);await drain();assert.equal(b.lyricsStatus,'ready');assert.equal(e.requests.length,2);});
 console.log(JSON.stringify({suite:'lyrics-recovery',passed,failed:0}));
})().catch(error=>{console.error(error);process.exitCode=1;});
