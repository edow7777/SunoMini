'use strict';
const fs=require('node:fs'),vm=require('node:vm'),path=require('node:path'),assert=require('node:assert/strict');
const source=fs.readFileSync(path.join(__dirname,'lyrics-recovery-tests.js'),'utf8').split('let passed=0;')[0];
const sandbox={require,__dirname,console,URL,Headers,Request,AbortSignal,module:{exports:{}}};
vm.runInNewContext(source+'\nmodule.exports={env,reply,drain,A,B,lyrics,endpoint};',sandbox);
const {env,reply,drain,A,B,lyrics,endpoint}=sandbox.module.exports;
const current='https://suno.com/a',legacy='https://studio-api-prod.suno.com';
const auth={Authorization:'Bearer synthetic-route-secret','Device-Id':'synthetic-device','Browser-Token':'synthetic-browser'};
const currentEndpoint=id=>current+'/api/gen/'+id+'/aligned_lyrics/v2/';
async function seed(e,base=current){await e.window.fetch(base+'/api/user/metadata',{headers:auth});await drain();}
let passed=0;async function test(name,run){await run();passed++;console.log('PASS '+name);}
(async()=>{
 for(const base of [current,legacy])await test('successful auth stays on its exact approved base '+base,async()=>{
  const e=env({exposed:false});await seed(e,base);const a=e.api.ensure(A);await drain();assert.equal(a.lyricsStatus,'ready');assert.equal(e.requests[1].url,base+'/api/gen/'+A+'/aligned_lyrics/v2/');assert.deepEqual(JSON.parse(JSON.stringify(e.requests[1].init.headers)),auth);assert.equal(e.tokens.length,0);assert(!JSON.stringify(a).includes('synthetic-route-secret'));assert(!JSON.stringify(a).includes(base));
 });
 await test('unapproved same-origin paths, www, credentials, ports and schemes cannot seed auth',async()=>{
  for(const u of ['https://suno.com/api/user/metadata','https://www.suno.com/a/api/user/metadata','https://suno.com/a/api-evil/user','https://suno.com/a/api','https://suno.com:8080/a/api/user/metadata','https://user@suno.com/a/api/user/metadata','http://suno.com/a/api/user/metadata','https://studio-api-prod.suno.com/not-api/user']){
   const e=env({exposed:false});await e.window.fetch(u,{headers:auth});e.api.ensure(A);await drain();assert.equal(e.requests.length,1,u);assert.equal(e.api.ensure(A).authSource,'none');
  }
 });
 await test('current lyric native fetch accepts v2 and historical suffix only on approved route',async()=>{
  for(const suffix of ['/aligned_lyrics/v2/','/aligned_lyrics']){const e=env({exposed:false});await e.window.fetch(current+'/api/gen/'+A+suffix,{headers:auth});await drain();assert.equal(e.api.ensure(A).lyricsStatus,'ready');assert.equal(e.api.ensure(A).lyricsSource,'native-fetch');assert.equal(e.requests.length,1);}
  for(const prefix of ['https://suno.com/api/gen/','https://www.suno.com/a/api/gen/']){const e=env({exposed:false});await e.window.fetch(prefix+A+'/aligned_lyrics/v2/');await drain();assert.equal(e.api.ensure(A).lines.length,0);}
 });
 await test('switching bases with identical credentials invalidates identity and never sends across bases',async()=>{
  const e=env({exposed:false});await seed(e,legacy);const a=e.api.ensure(A);await drain();const token=e.api.observationToken();assert.equal(a.lyricsStatus,'ready');
  await seed(e,current);assert.notEqual(e.api.observationToken(),token);assert.equal(a.lines.length,0);e.api.ensure(A);await drain();assert.equal(e.requests[1].url,endpoint(A));assert.equal(e.requests[3].url,currentEndpoint(A));
 });
 await test('late old-base authenticated success cannot displace current context',async()=>{
  let finish;const e=env({exposed:false,responses:[()=>new Promise(r=>finish=r),reply(),reply()]});const old=e.window.fetch(legacy+'/api/user/metadata',{headers:auth});await seed(e,current);finish(reply());await old;e.api.ensure(A);await drain();assert.equal(e.requests[2].url,currentEndpoint(A));
 });
 await test('old-base in-flight lyric result cannot populate new-base cache',async()=>{
  let finish;const e=env({exposed:false,responses:[reply(),()=>new Promise(r=>finish=r),reply(),reply()]});await seed(e,legacy);const a=e.api.ensure(A);await drain();await seed(e,current);finish(reply(200,{aligned_lyrics:[{text:'old base',start_s:0,end_s:9}]}));await drain();assert.equal(a.lines.length,0);e.api.ensure(A);await drain();assert.equal(a.lines[0].text,'first');assert.equal(e.requests[3].url,currentEndpoint(A));
 });
 for(const status of [401,403])await test('current '+status+' clears auth until fresh official success without legacy fallback',async()=>{
  const e=env({exposed:false,responses:[reply(),reply(status),reply(),reply()]});await seed(e);const a=e.api.ensure(A);await drain();assert.equal(a.lyricsHttpStatus,status);await e.advance(6000);e.api.ensure(A);await drain();assert.equal(e.requests.length,2);assert.equal(a.authSource,'none');await seed(e);e.api.ensure(A);await drain();assert.equal(a.lyricsStatus,'ready');assert(e.requests.every(x=>x.url.startsWith(current+'/api/')));
 });
 await test('current 202 retries after five seconds on same base',async()=>{
  const e=env({exposed:false,responses:[reply(),reply(202,{}),reply()]});await seed(e);const a=e.api.ensure(A);await drain();assert.equal(a.lyricsStatus,'loading');assert.equal(a.lyricsHttpStatus,202);await e.advance(4999);e.api.ensure(A);await drain();assert.equal(e.requests.length,2);await e.advance(1);e.api.ensure(A);await drain();assert.equal(a.lyricsStatus,'ready');assert.equal(e.requests[2].url,currentEndpoint(A));
 });
 await test('Clerk accessor still uses legacy base and never adopts observed current headers',async()=>{
  const e=env();await seed(e);const a=e.api.ensure(A);await drain();assert.equal(a.lyricsStatus,'ready');assert.equal(a.authSource,'clerk');assert.equal(e.requests[1].url,endpoint(A));assert.equal(e.requests[1].init.headers.Authorization,'Bearer cached-secret-token');assert.equal(Object.keys(e.requests[1].init.headers).length,1);
 });
 console.log(JSON.stringify({suite:'api-route-auth',passed,failed:0,syntheticOnly:true}));
})().catch(error=>{console.error(error);process.exitCode=1;});
