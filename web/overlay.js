'use strict';
const $ = id => document.getElementById(id);
let last = null, received = 0, image = '';
const time = value => {const seconds = Math.max(0, Math.floor(Number(value) || 0));return `${Math.floor(seconds/60)}:${String(seconds%60).padStart(2,'0')}`;};
async function poll() {
  try {
    const response = await fetch('/state', {cache:'no-store',signal:AbortSignal.timeout(2500)});
    if(!response.ok) throw Error('offline');
    const value = await response.json(); last = value.connected ? value.track : null; received = performance.now();
    $('card').hidden = !last;
    if(last) {
      $('title').textContent = last.title || ''; $('title').title = last.title || '';
      $('artist').textContent = last.artist || ''; $('state').textContent = last.playing ? 'NOW PLAYING' : 'PAUSED';
      $('queue').textContent = value.index >= 0 && value.count ? `${String(value.index+1).padStart(2,'0')} / ${String(value.count).padStart(2,'0')}` : '';
      document.body.dataset.playing=String(last.playing);
      if(last.cover !== image) {image=last.cover || ''; $('cover').hidden=true; if(image) {$('cover').onload=()=> $('cover').hidden=false; $('cover').onerror=()=> $('cover').hidden=true; $('cover').src=image;}}
    }
  } catch {last=null;$('card').hidden=true;}
  setTimeout(poll,750);
}
setInterval(()=> {if(!last)return;const position=Math.min(last.duration||0,last.position+(last.playing?Math.min(1.5,(performance.now()-received)/1000):0));$('time').textContent=`${time(position)} / ${time(last.duration)}`;$('progress').style.width=`${last.duration?position/last.duration*100:0}%`;},250);
poll();
