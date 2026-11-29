'use strict';
const fs=require('node:fs'),vm=require('node:vm'),path=require('node:path'),assert=require('node:assert/strict');
const source=fs.readFileSync(path.join(__dirname,'lyrics-recovery-tests.js'),'utf8').split('let passed=0;')[0];
const sandbox={require,__dirname,console,URL,Headers,Request,AbortSignal,module:{exports:{}}};
vm.runInNewContext(source+'\nmodule.exports={env,reply,drain,A,B,lyrics,endpoint};',sandbox);
const {env,reply,drain,A,B,lyrics,endpoint}=sandbox.module.exports;
const official='https://studio-api-prod.suno.com/api/user/metadata';
const one={Authorization:'Bearer synthetic-token-one','Device-Id':'synthetic-device','Browser-Token':'synthetic-browser'};
const two={...one,Authorization:'Bearer synthetic-token-two'};
async function seed(e,headers=one){await e.window.fetch(official,{headers});await drain();}
let passed=0;
async function test(name,fn){await fn();passed++;console.log('PASS '+name);}
(async()=>{
 await test('successful official request supplies same-document lyric auth without Clerk',async()=>{
  const e=env({exposed:false});const a=e.api.ensure(A);await drain();await seed(e);e.api.ensure(A);await drain();
  assert.equal(a.lyricsStatus,'ready');assert.equal(a.authSource,'native-request');assert.equal(a.authAccessorAvailable,true);
  const own=e.requests.find(x=>x.url===endpoint(A));assert.deepEqual(JSON.parse(JSON.stringify(own.init.headers)),one);
  assert(!JSON.stringify(a).includes('synthetic-'));assert(!JSON.stringify(e.api).includes('synthetic-'));assert.equal(e.tokens.length,0);
 });
 await test('failed official requests do not seed auth',async()=>{
  for(const code of [401,403,429,500]){const e=env({exposed:false,responses:[reply(code)]});await seed(e);e.api.ensure(A);await drain();assert.equal(e.requests.length,1);assert.equal(e.api.ensure(A).authSource,'none');}
 });
 await test('unapproved hosts, ports, schemes and userinfo do not supply credentials',async()=>{
  for(const u of ['https://example.invalid/api/user/metadata','https://studio-api-prod.suno.com:8080/api/user/metadata','http://studio-api-prod.suno.com/api/user/metadata','https://user@studio-api-prod.suno.com/api/user/metadata']){const e=env({exposed:false});await e.window.fetch(u,{headers:one});e.api.ensure(A);await drain();assert.equal(e.requests.length,1);assert.equal(e.api.ensure(A).authSource,'none');}
 });
 await test('Request headers are used unless init headers replace them; unapproved fields are discarded',async()=>{
  const e=env({exposed:false});await e.window.fetch(new Request(official,{headers:{...one,'X-Private':'synthetic-private'}}),{headers:{Authorization:two.Authorization}});e.api.ensure(A);await drain();
  assert.deepEqual(JSON.parse(JSON.stringify(e.requests[1].init.headers)),{Authorization:two.Authorization});assert(!JSON.stringify(e.api.ensure(A)).includes('synthetic-private'));
  const inherited=env({exposed:false});await inherited.window.fetch(new Request(official,{headers:one}));inherited.api.ensure(A);await drain();assert.deepEqual(JSON.parse(JSON.stringify(inherited.requests[1].init.headers)),one);
 });
 await test('empty init headers remove inherited Request auth and cannot seed context',async()=>{
  const e=env({exposed:false});await e.window.fetch(new Request(official,{headers:one}),{headers:{}});e.api.ensure(A);await drain();assert.equal(e.requests.length,1);assert.equal(e.api.ensure(A).authSource,'none');
 });
 await test('invalid bearer and oversized headers are bounded',async()=>{
  for(const auth of ['Basic synthetic','Bearer '+ 'x'.repeat(16385),'Bearer bad token']){const e=env({exposed:false});await seed(e,{Authorization:auth});e.api.ensure(A);await drain();assert.equal(e.requests.length,1);}
  const e=env({exposed:false});await seed(e,{...one,'Device-Id':'x'.repeat(257),'Browser-Token':'x'.repeat(4097)});e.api.ensure(A);await drain();assert.deepEqual(JSON.parse(JSON.stringify(e.requests[1].init.headers)),{Authorization:one.Authorization});
 });
 for(const code of [401,403])await test('own '+code+' invalidates context without retrying rejected auth',async()=>{
  const e=env({exposed:false,responses:[reply(),reply(code),reply(),reply()]});await seed(e);const a=e.api.ensure(A);await drain();assert.equal(a.lyricsHttpStatus,code);assert.equal(e.requests.length,2);
  await e.advance(6000);e.api.ensure(A);await drain();assert.equal(e.requests.length,2);assert.equal(a.authSource,'none');
  await seed(e,two);e.api.ensure(A);await drain();assert.equal(a.lyricsStatus,'ready');assert.equal(e.requests.length,4);
 });
 await test('late successful prior auth request cannot override newer credential context',async()=>{
  let finish;const e=env({exposed:false,responses:[()=>new Promise(r=>finish=r),reply(),reply()]});const old=e.window.fetch(official,{headers:one});await seed(e,two);finish(reply());await old;e.api.ensure(A);await drain();assert.equal(e.requests[2].init.headers.Authorization,two.Authorization);
 });
 await test('changed successful credentials reject old in-flight lyrics',async()=>{
  let finish;const e=env({exposed:false,responses:[reply(),()=>new Promise(r=>finish=r),reply(),reply()]});await seed(e);const a=e.api.ensure(A);await drain();await seed(e,two);finish(reply(200,{aligned_lyrics:[{text:'old identity',start_s:0,end_s:8}]}));await drain();e.api.ensure(A);await drain();assert.equal(a.lines[0].text,'first');assert.equal(e.requests[3].init.headers.Authorization,two.Authorization);
 });
 await test('unassociated late host responses cannot restore an invalidated modern auth cache',async()=>{
  const e=env({exposed:false,responses:[reply(),reply(),reply(401)]});await seed(e);const a=e.api.ensure(A);await drain();await seed(e);
  assert.equal(e.api.observeLyrics(A,lyrics,200,e.api.observationToken(),'webview'),false);assert.equal(a.lines.length,0);e.api.ensure(A);await drain();assert.equal(e.requests.length,3);
 });
 await test('late old 401 cannot clear newer successful context',async()=>{
  let finish;const e=env({exposed:false,responses:[reply(),()=>new Promise(r=>finish=r),reply(),reply()]});await seed(e);const old=e.window.fetch(official,{headers:one});await seed(e,two);finish(reply(401));await old;e.api.ensure(A);await drain();assert.equal(e.requests[3].init.headers.Authorization,two.Authorization);assert.equal(e.api.ensure(A).lyricsStatus,'ready');
 });
 await test('official auth rejection clears ready cache and requires new success',async()=>{
  const e=env({exposed:false,responses:[reply(),reply(),reply(401)]});await seed(e);const a=e.api.ensure(A);await drain();assert.equal(a.lyricsStatus,'ready');await seed(e);e.api.ensure(A);await drain();assert.equal(a.lines.length,0);assert.equal(a.authSource,'none');assert.equal(e.requests.length,3);
 });
 await test('explicit Clerk sign-out blocks fallback while Clerk getToken remains preferred',async()=>{
  const e=env({exposed:false});await seed(e);e.window.Clerk={loaded:true,session:null};const a=e.api.ensure(A);await drain();assert.equal(a.lyricsStatus,'login');assert.equal(a.authSource,'none');
  e.window.Clerk.session=e.session;e.api.ensure(A);await drain();assert.equal(a.authSource,'clerk');assert(e.tokens.length>0);assert.equal(e.requests[1].init.headers.Authorization,'Bearer cached-secret-token');
 });
 await test('authenticated native response delayed across explicit signout cannot reseed lyrics',async()=>{
  let finish;const e=env({exposed:false,responses:[()=>new Promise(r=>finish=r)]});const pending=e.window.fetch(endpoint(A),{headers:one});await drain();e.window.Clerk={loaded:true,session:null};finish(reply());await pending;await drain();const a=e.api.ensure(A);await drain();assert.equal(a.lines.length,0);assert.equal(a.authSource,'none');assert.equal(a.lyricsStatus,'login');
 });
 await test('same successful auth does not clobber ready lyrics or generate another own request',async()=>{
  const e=env({exposed:false});await seed(e);const a=e.api.ensure(A);await drain();await seed(e);e.api.ensure(A);await drain();assert.equal(a.lyricsStatus,'ready');assert.equal(e.requests.filter(x=>x.url===endpoint(A)).length,1);
 });
 await test('rotating timestamp Browser-Token updates auxiliary context without clearing lyrics',async()=>{
  const e=env({exposed:false});await seed(e);const a=e.api.ensure(A);await drain();const token=e.api.observationToken();
  await seed(e,{...one,'Browser-Token':'synthetic-next-timestamp'});e.api.ensure(A);await drain();assert.equal(a.lyricsStatus,'ready');assert.equal(e.api.observationToken(),token);
  e.api.ensure(B);await drain();assert.equal(e.requests[3].init.headers['Browser-Token'],'synthetic-next-timestamp');assert.equal(e.requests.filter(x=>x.url===endpoint(A)).length,1);
 });
 await test('202 processing waits five seconds then recovers',async()=>{
  const e=env({exposed:false,responses:[reply(),reply(202,{}),reply()]});await seed(e);const a=e.api.ensure(A);await drain();assert.equal(a.lyricsStatus,'loading');assert.equal(a.lyricsHttpStatus,202);await e.advance(4999);e.api.ensure(A);await drain();assert.equal(e.requests.length,2);await e.advance(1);e.api.ensure(A);await drain();assert.equal(a.lyricsStatus,'ready');
 });
 await test('modern official fetch success repopulates after switch and rejects late host response',async()=>{
  let finish;const e=env({exposed:false,responses:[reply(),()=>new Promise(r=>finish=r),reply()]});await seed(e);const a=e.api.ensure(A);await drain();
  await e.window.fetch(endpoint(A),{headers:two});await drain();assert.equal(a.lyricsStatus,'ready');assert.equal(a.lyricsSource,'native-fetch');
  assert.equal(e.api.observeLyrics(A,{aligned_lyrics:[{text:'old host',start_s:0,end_s:9}]},200,e.api.observationToken(),'webview'),false);
  finish(reply(401));await drain();assert.equal(a.lyricsStatus,'ready');assert.equal(a.lines[0].text,'first');
 });
 await test('observed202 preserves ready lyrics and avoids unavailable five-minute state',async()=>{
  const e=env({exposed:false});e.api.observeLyrics(A,{},202,e.api.observationToken());assert.equal(e.api.ensure(A).lyricsStatus,'loading');e.api.observeLyrics(A,lyrics,200,e.api.observationToken());assert.equal(e.api.observeLyrics(A,{},202,e.api.observationToken()),false);assert.equal(e.api.ensure(A).lyricsStatus,'ready');
 });
 console.log(JSON.stringify({suite:'native-auth',passed,failed:0,syntheticOnly:true}));
})().catch(error=>{console.error(error);process.exitCode=1;});
