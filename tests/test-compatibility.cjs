'use strict';
const fs = require('node:fs');
const path = require('node:path');
const assert = require('node:assert/strict');
const {harness: cover} = require('./test-cover.cjs');
const checks=[];
async function test(name,fn){await fn();checks.push(name);console.log('PASS '+name);}
(async()=>{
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
