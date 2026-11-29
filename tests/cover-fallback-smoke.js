const fs = require('fs');
const path = require('path');
const vm = require('vm');
const code = fs.readFileSync(path.join(__dirname, '..', 'player-bridge.js'),'utf8');
const ID = '11111111-2222-3333-4444-555555555555';

function makeContext({rowCover='', mediaCover='', legacyCover=''}) {
  let preloaded = [];
  const audio = {paused:true, ended:false, currentTime:0, duration:123, readyState:4, currentSrc:'https://cdn1.suno.ai/a.mp3', volume:.5};
  const titleLink = {
    textContent:'Test song', href:`https://suno.com/song/${ID}`,
    getAttribute(name){ return name === 'href' ? `/song/${ID}` : ''; }
  };
  const artistLink = {textContent:'Artist'};
  const image = rowCover ? {currentSrc:rowCover, src:rowCover, getAttribute(){return '';}} : null;
  const row = {
    innerText:'Test song\n2:03',
    querySelector(sel){
      if (sel === 'a[href^="/song/"]') return titleLink;
      if (sel === 'a[href^="/@"]') return artistLink;
      if (sel === 'img') return image;
      if (sel.startsWith('[aria-label^="Play ')) return null;
      return null;
    }
  };
  const list = {
    getAttribute(name){ return name === 'aria-label' ? '1 song' : ''; },
    querySelectorAll(sel){ return sel === '[role="group"][data-clip-status]' ? [row] : []; }
  };
  const legacyImg = legacyCover ? {tagName:'IMG', currentSrc:legacyCover, src:legacyCover, getAttribute(){return '';}} : null;
  const document = {
    querySelector(sel){
      if (sel === 'audio#active-audio-play') return audio;
      if (sel === '[aria-label^="Playbar: Title for "]') return titleLink;
      if (sel === '[aria-label^="Playbar: Artist for "]') return artistLink;
      if (sel === '[aria-label^="Playbar: Cover image for "]') return legacyImg;
      if (sel === 'main h1') return {textContent:'Playlist'};
      return null;
    },
    querySelectorAll(sel){
      if (sel === 'main ul[aria-label]') return [list];
      if (sel === 'a[aria-label^="Playbar: Title for "]') return [titleLink];
      return [];
    },
    addEventListener(){}
  };
  function Image(){ this.onload=null; this.onerror=null; Object.defineProperty(this,'src',{set(v){preloaded.push(v); this._src=v;},get(){return this._src||'';}}); }
  const context = {
    window:{SunoMiniMedia:{ensure(){return {id:ID,image:mediaCover,video:'',lines:[]};}}},
    document,
    location:{hostname:'suno.com',pathname:'/playlist/test',href:'https://suno.com/playlist/test'},
    Image, URL, Date, Math, Number, setTimeout, clearTimeout, console
  };
  context.window.window = context.window;
  vm.createContext(context);
  vm.runInContext(code, context);
  return {state:context.window.SunoMini.state({}), preloaded, api:context.window.SunoMini, audio};
}

function assertEq(actual, expected, label){if(actual!==expected){throw new Error(`${label}: expected ${expected}, got ${actual}`)}}

let r = makeContext({rowCover:'https://cdn2.suno.ai/row.jpg', mediaCover:'https://cdn2.suno.ai/media.jpg'});
assertEq(r.state.track.cover,'https://cdn2.suno.ai/row.jpg','playlist fallback');
assertEq(r.preloaded[0],'https://cdn2.suno.ai/row.jpg','playlist preload');

r = makeContext({rowCover:'', mediaCover:'https://cdn2.suno.ai/media.jpg'});
assertEq(r.state.track.cover,'https://cdn2.suno.ai/media.jpg','metadata fallback');
assertEq(r.preloaded[0],'https://cdn2.suno.ai/media.jpg','metadata preload');

r = makeContext({rowCover:'https://cdn2.suno.ai/row.jpg', mediaCover:'https://cdn2.suno.ai/media.jpg', legacyCover:'https://cdn2.suno.ai/live.jpg'});
assertEq(r.state.track.cover,'https://cdn2.suno.ai/live.jpg','playbar priority');

console.log('cover fallback smoke tests: PASS');

for (const percent of [0,0.1,0.2,1.3,2.7,8.4,25.5,99.9,100]) {
  r.api.configure({volume:percent/100});
  if(Math.abs(r.audio.volume-percent/100)>1e-12)throw Error('fractional volume: '+percent);
}
r.api.configure({volume:20});assertEq(r.audio.volume,1,'upper volume clamp');
r.api.configure({volume:-1});assertEq(r.audio.volume,0,'lower volume clamp');
console.log('fractional volume bridge tests: 11 PASS');
