(() => {
  'use strict';
  if (globalThis.biyomOverlay) { globalThis.biyomOverlay.scan(); return; }
  const overlays = new Map();
  const musicSite = AkisMedia.musicHost(location.href);
  const dismissedVideos = new WeakSet();
  let appearance;
  let stopped = false, scheduled = false;
  const style = `
    :host{font-family:"Segoe UI",Arial,sans-serif}
    .panel{color:var(--ink);color-scheme:var(--scheme)}
    *{box-sizing:border-box}[hidden]{display:none!important}
    button,select{font:inherit;color:inherit}
    button{pointer-events:auto;cursor:pointer;border:1px solid transparent;background:none}
    button:focus-visible,select:focus-visible{outline:2px solid var(--focus);outline-offset:2px}
    .toolbar button:hover,.trigger[aria-expanded=true]{filter:brightness(var(--video-highlight))}
    .toolbar button:active{filter:brightness(var(--video-pressed))}
    .toolbar button:focus-visible{position:relative;z-index:1}
    .panel{position:absolute;pointer-events:auto;display:flex;flex-direction:column;gap:10px;overflow:auto;overscroll-behavior:contain;
      padding:14px;background:var(--glass);border:1px solid var(--control-line);border-radius:18px;
      box-shadow:0 12px 34px var(--shadow);font:13px/1.4 "Segoe UI",Arial,sans-serif;overflow-wrap:anywhere}
    .panel>*{flex-shrink:0}
    .preview{margin:0;aspect-ratio:16/9;overflow:hidden;border-radius:10px;background:var(--section)}
    .preview img,.preview canvas{display:block;width:100%;height:100%;object-fit:cover}
    .music-heading{display:flex;align-items:flex-start;gap:12px}
    .music-heading .preview{width:68px;flex:0 0 68px;aspect-ratio:1}
    .music-heading .intro{flex:1;min-width:0}
    .music-meta{color:var(--muted);font-size:12px;margin:4px 0 0}
    .music-meta:empty{display:none}
    .intro{display:flex;align-items:flex-start;justify-content:space-between;gap:8px}
    .title{font-size:15px;line-height:1.3;font-weight:650;margin:1px 0 0;display:-webkit-box;-webkit-line-clamp:2;-webkit-box-orient:vertical;overflow:hidden}
    .close{flex:none;width:26px;height:26px;font-size:18px;line-height:1;background:var(--field);border:1px solid var(--line);border-radius:8px}
    .close:hover{background:var(--hover)}
    .status{font-size:11px;color:var(--muted)}.status:empty{display:none}
  `;
  const overlayStyle = new CSSStyleSheet();
  overlayStyle.replaceSync(BiyomAppearance.styles + style + BiyomAppearance.buttonStyles + AkisMediaCards.styles);
  async function send(message) {
    try { return await chrome.runtime.sendMessage(message); }
    catch {
      return {ok:false,message:'Eklenti güncellenmiş olabilir. Sayfayı yenileyip yeniden deneyin.'};
    }
  }
  function sources(video) {
    const alternatives = [...video.querySelectorAll('source[src]')].slice(0,12).map(source=>({url:source.src,mime:source.type}));
    if (video.src && !alternatives.some(source=>source.url===video.src)) alternatives.unshift({url:video.src,mime:''});
    const url = video.currentSrc || video.src || alternatives[0]?.url || '';
    const mime = alternatives.find(source=>source.url===url)?.mime || '';
    return {url,mime,alternatives:alternatives.slice(0,12)};
  }
  const activeSubtitleTimes=new WeakMap();
  function activeSubtitles(video) {
    return [...(video.textTracks || [])].filter(track=>track.mode==='showing' && ['subtitles','captions'].includes(track.kind))
      .slice(0,8).map(track=>({url:[...video.querySelectorAll('track[src]')].find(element=>element.track===track)?.src || '',
        language:track.language,label:track.label,started:activeSubtitleTimes.get(track) || 0}));
  }
  function mediaTitle(video) {
    const title = video.getAttribute('title')?.trim() || document.title.trim().replace(/^\(\d+\)\s*/, '').replace(/\s*-\s*YouTube$/i, '');
    return title || 'Video';
  }
  function add(video) {
    if (overlays.has(video)) return;
    const music = musicSite && video === document.documentElement;
    const host = document.createElement('akis-download-overlay');
    for (const [property,value] of Object.entries({
      all:'initial',position:'fixed','z-index':'2147483647','pointer-events':'none',display:'block',
      'font-family':'Segoe UI,Arial,sans-serif'
    })) host.style.setProperty(property,value,'important');
    const shadow = host.attachShadow({mode:'open'});
    shadow.adoptedStyleSheets = [overlayStyle];
    const button = document.createElement('button');
    button.type = 'button'; button.className = 'trigger biyom-video-trigger'; button.title = 'Biyom indirme seçenekleri';
    const icon = document.createElement('img');
    icon.src = chrome.runtime.getURL('icons/indir.png'); icon.alt = '';
    const label = document.createElement('span');
    label.className = 'trigger-label';
    button.append(icon,label);
    button.setAttribute('aria-label','Biyom ile indir');
    const hideTrigger = document.createElement('button');
    hideTrigger.type = 'button'; hideTrigger.className = 'hide-trigger biyom-video-hide';
    const cross = document.createElement('span');
    cross.className = 'biyom-video-cross';
    cross.setAttribute('aria-hidden','true');
    hideTrigger.append(cross);
    hideTrigger.title = music ? 'YouTube Music’te Biyom düğmesini sayfa yenilenene kadar gizle'
      : 'Bu videodaki Biyom düğmesini sayfa yenilenene kadar gizle';
    hideTrigger.setAttribute('aria-label',hideTrigger.title);
    const toolbar = document.createElement('div');
    toolbar.className = 'toolbar biyom-video-button';
    toolbar.append(button,hideTrigger);
    const panel = document.createElement('section'); panel.className = 'panel'; panel.id = 'download-options';
    panel.setAttribute('aria-labelledby','video-title');
    button.setAttribute('aria-controls',panel.id);
    shadow.append(toolbar,panel);
    const item = {host,toolbar,label,panel,music,busy:false,open:false,epoch:0,refreshing:false,lastKey:''};
    applyAppearance(item);
    panel.hidden=true;
    function close(refocus=false) {
      if(!item.open)return;
      item.open=false;item.epoch++;cards.reset();panel.hidden=true;button.setAttribute('aria-expanded','false');
      if(refocus)button.focus();
    }
    item.close=close;
    hideTrigger.addEventListener('click',event=>{
      if (!event.isTrusted) return;
      event.preventDefault();event.stopPropagation();
      dismissedVideos.add(video);
      close();
      host.style.setProperty('display','none','important');
    });
    const preview=document.createElement('figure');preview.className='preview';preview.hidden=true;
    const image=document.createElement('img');image.alt='';image.referrerPolicy='no-referrer';
    const frame=document.createElement('canvas');frame.width=384;frame.height=216;frame.hidden=true;
    preview.append(image,frame);
    image.addEventListener('load',()=>{ if(frame.hidden)preview.hidden=false; });
    image.addEventListener('error',()=>{
      const fallback=music && item.track ? 'https://i.ytimg.com/vi/'+item.track.id+'/mqdefault.jpg' : '';
      if (fallback && image.src!==fallback) image.src=fallback;
      else if(frame.hidden)preview.hidden=true;
    });
    const intro=document.createElement('header');intro.className='intro';
    const title=document.createElement('h2');title.id='video-title';title.className='title';
    const dismiss=document.createElement('button');dismiss.className='close';dismiss.type='button';
    dismiss.textContent='×';dismiss.setAttribute('aria-label','İndirme seçeneklerini kapat');
    dismiss.addEventListener('click',event=>{ if(event.isTrusted)close(true); });
    const musicMeta=document.createElement('p');musicMeta.className='music-meta';
    const info=document.createElement('div');
    info.append(title,musicMeta);
    intro.append(music ? info : title,dismiss);
    function updatePreview() {
      if (music) {
        const track=item.track;
        const details=AkisMedia.musicInfo(track,item.musicInfo);
        title.textContent=details.title || 'YouTube Music';
        musicMeta.textContent=[details.artist,details.album,details.year].filter(Boolean).join(' · ');
        const poster=track ? details.artwork ||
          'https://i.ytimg.com/vi/'+track.id+'/mqdefault.jpg' : '';
        if (poster===item.artwork) return;
        item.artwork=poster;preview.hidden=true;image.alt='Albüm kapağı';
        if (poster) image.src=poster;
        else image.removeAttribute('src');
        return;
      }
      title.textContent=mediaTitle(video);
      if(video.readyState>=2 && video.videoWidth && video.videoHeight) {
        try {
          const scale=Math.max(frame.width/video.videoWidth,frame.height/video.videoHeight);
          const width=video.videoWidth*scale, height=video.videoHeight*scale;
          frame.getContext('2d').drawImage(video,(frame.width-width)/2,(frame.height-height)/2,width,height);
          frame.hidden=false;image.hidden=true;preview.hidden=false;
          return;
        } catch { /* A poster can still be used while the frame is unavailable. */ }
      }
      frame.hidden=true;image.hidden=false;
      const youtube=AkisMedia.youtubePage(location.href);
      const poster=/^https?:\/\//i.test(video.poster)?video.poster:youtube?
        'https://i.ytimg.com/vi/'+new URL(youtube).searchParams.get('v')+'/mqdefault.jpg':'';
      if(poster && image.src!==poster)image.src=poster;
      if(!poster)image.removeAttribute('src');
      preview.hidden=!poster || !image.complete || !image.naturalWidth;
    }
    const previewLoaded=()=>{if(item.open)updatePreview();};
    const qualityLoaded=()=>{if(item.open)void refresh();};
    function captionsChanged() {
      for (const track of video.textTracks || []) {
        if (track.mode==='showing') {
          if (!activeSubtitleTimes.has(track)) activeSubtitleTimes.set(track,Date.now());
        } else activeSubtitleTimes.delete(track);
      }
      qualityLoaded();
    }
    video.textTracks?.addEventListener('change',captionsChanged);
    video.textTracks?.addEventListener('addtrack',captionsChanged);
    video.addEventListener('loadeddata',previewLoaded);
    video.addEventListener('loadedmetadata',qualityLoaded);
    const choices=document.createElement('div');
    const status=document.createElement('div');status.className='status';status.setAttribute('role','status');
    const cards=AkisMediaCards.createList(choices,{send,onDownload:download,onUpdate:schedule,
      preferredFormat:AkisMedia.youtubePage(location.href)?'mkv':'mp4',
      onMusicInfo:(url,details)=>{
        if (item.track?.url===url) { item.musicInfo=details; updatePreview(); }
      }});
    if (music) {
      const header=document.createElement('div');header.className='music-heading';
      header.append(preview,intro);panel.replaceChildren(header,choices,status);
    } else panel.replaceChildren(preview,intro,choices,status);

    async function refreshMusic() {
      if (item.refreshing || dismissedVideos.has(video)) return;
      item.refreshing=true;
      try {
        const result=await send({type:'AKIS_YOUTUBE_MUSIC_CURRENT',previous:item.track?.url});
        if (!result?.ok) return;
        const next=result.music;
        if (item.track?.url!==next?.url) {
          item.musicInfo=null;
          item.lastKey='';
          status.textContent='';
          cards.reset(next ? 'Kaliteler hazırlanıyor…' : '');
          if (!next) close();
        }
        item.track=next;
        if (!item.open) return;
        updatePreview();
        if (next && item.lastKey!==next.url) {
          item.lastKey=next.url;
          cards.setSources([{youtube:true,music:true,url:next.url}]);
        }
      } finally { item.refreshing=false;schedule(); }
    }

    async function refresh() {
      if (music) return refreshMusic();
      if (!item.open || item.busy || item.refreshing) return;
      const page=AkisMedia.youtubePage(location.href);
      const selected=sources(video);
      const peers = [...overlays.keys()].filter(other=>other!==video && other.isConnected);
      const otherSources = peers.slice(0,12).flatMap(other=>AkisMedia.playerUrls(sources(other))).slice(0,12).map(url=>({url}));
      const context = {...selected,otherSources,multiple:peers.length>0};
      const key = JSON.stringify([page,context]);
      const changed=item.lastKey!==key;
      if (changed) {
        item.lastKey=key;
        cards.reset('Kaliteler hazırlanıyor…');
        status.textContent='';
        updatePreview();
      }
      const youtube=page ? [{youtube:true,url:page}] : [];
      if (page && changed) cards.setSources(youtube);
      const epoch=item.epoch;
      item.refreshing=true;
      try {
        const result=await send({type:'AKIS_RESOLVE',...context});
        if (!item.open || epoch!==item.epoch || page!==AkisMedia.youtubePage(location.href) ||
            JSON.stringify(selected)!==JSON.stringify(sources(video))) return;
        if (!result?.ok) {
          if (page) cards.setSources(youtube);
          else cards.reset(result?.message || 'Medya seçenekleri alınamadı.');
          return;
        }
        const streams=(result.streams||[]).map(source=>!source.hlsMaster && source.url===selected.url && video.videoHeight>0
          ? {...source,height:video.videoHeight} : source);
        const linked=streams.find(stream=>AkisMedia.matchesPlayer(stream,selected.url));
        if (page) {
          const native = linked ? [{...linked,nativeOnly:true}] : result.direct && !result.direct.stream &&
            result.direct.url===selected.url ? [{...result.direct,height:video.videoHeight}] : [];
          cards.setSources([...native,...youtube,...(result.subtitles || [])]);
          return;
        }
        const files=(result.candidates||[]).map(file=>file.url===video.currentSrc && video.videoHeight>0 ?
          {...file,height:video.videoHeight} : file);
        cards.setSources([...files,...(linked?[linked,...streams.filter(stream=>stream!==linked)]:streams),...(result.subtitles || [])]);
      } finally {
        item.refreshing=false;
        if (item.open && epoch!==item.epoch) void refresh();
      }
    }
    item.refresh=refresh;
    overlays.set(video,item);
    if (music) void refreshMusic();
    else captionsChanged();

    async function download(request,button,event) {
      if (!event.isTrusted || item.busy) return;
      event.preventDefault();
      event.stopPropagation();
      item.busy=true;button.disabled=true;status.textContent="Biyom'a gönderiliyor…";
      try {
        const details=music ? AkisMedia.musicInfo(item.track,item.musicInfo) : null;
        const musicTag=details && request.container==='mp3' ? {...details,artwork:details.artwork || item.artwork} : null;
        const result=await send({...request,title:details ? details.title || 'Müzik' : mediaTitle(video),
          ...(musicTag ? {music:musicTag} : {})});
        if (item.open && (!music || request.url===item.track?.url)) status.textContent=result?.message||'Aktarım yanıtı alınamadı.';
      } finally { item.busy=false;button.disabled=false; }
    }
    button.setAttribute('aria-expanded','false');
    button.addEventListener('click',event=>{
      if(!event.isTrusted)return;
      event.preventDefault();event.stopPropagation();
      if(item.open){close();return;}
      item.open=true;item.epoch++;item.lastKey='';status.textContent='';
      panel.hidden=false;button.setAttribute('aria-expanded','true');
      updatePreview();schedule();void refresh();
    });
    const outside=event=>{if(item.open&&!event.composedPath().includes(host))close();};
    document.addEventListener('pointerdown',outside,true);
    item.cleanup=()=>{
      document.removeEventListener('pointerdown',outside,true);
      video.removeEventListener('loadeddata',previewLoaded);
      video.removeEventListener('loadedmetadata',qualityLoaded);
      video.textTracks?.removeEventListener('change',captionsChanged);
      video.textTracks?.removeEventListener('addtrack',captionsChanged);
    };
    const observer = new ResizeObserver(schedule); observer.observe(video); item.observer=observer;
  }
  function musicAnchor() {
    const candidates=document.querySelectorAll('ytmusic-player-page #player, ytmusic-player-page #song-image, ytmusic-player-bar, ytmusic-miniplayer, ytmusic-wiz-player-controls');
    return [...candidates].find(element => {
      const rect=element.getBoundingClientRect();
      return rect.width>=120 && rect.height>=20 && rect.bottom>0 && rect.top<innerHeight &&
        getComputedStyle(element).visibility==='visible' && (!document.fullscreenElement || document.fullscreenElement.contains(element));
    });
  }
  function layout() {
    scheduled=false;
    if (stopped) return;
    const fullscreen = document.fullscreenElement;
    const youtube = AkisMedia.youtubePage(location.href);
    for (const [video,item] of overlays) {
      if (!video.isConnected) { item.observer.disconnect(); item.cleanup(); item.host.remove(); overlays.delete(video); continue; }
      if (dismissedVideos.has(video) || item.music && !item.track) { item.host.style.setProperty('display','none','important'); continue; }
      const player = item.music ? musicAnchor() : youtube ? video.closest('.html5-video-player, #movie_player') : null;
      const playerRect = player?.getBoundingClientRect();
      const rect = item.music ? playerRect : playerRect?.width >= 180 && playerRect.height >= 100 ? playerRect : video.getBoundingClientRect();
      const hidden = !rect || !item.music && (rect.width<180 || rect.height<100 || fullscreen && !fullscreen.contains(video)) ||
        rect.bottom<=0 || rect.top>=innerHeight || rect.right<=0 || rect.left>=innerWidth;
      if (hidden) { item.host.style.setProperty('display','none','important'); continue; }
      // The browser's native video fullscreen surface cannot contain an HTML overlay.
      if (fullscreen === video) { item.host.style.setProperty('display','none','important'); continue; }
      const parent = fullscreen || document.documentElement;
      if (item.host.parentNode !== parent) parent.append(item.host);
      item.host.style.setProperty('display','block','important');
      const gutter=8, gap=6;
      const width=item.toolbar.offsetWidth, height=item.toolbar.offsetHeight;
      const viewportWidth=document.documentElement.clientWidth;
      const viewportHeight=document.documentElement.clientHeight;
      const left=Math.max(gutter,Math.min(rect.right-width,viewportWidth-width-gutter));
      const above=Math.floor(rect.top-gap-height);
      const below=Math.ceil(rect.bottom+gap);
      const top=above>=gutter?above:below+height<=viewportHeight-gutter?below:gutter;
      item.host.style.setProperty('left',left+'px','important');
      item.host.style.setProperty('top',top+'px','important');
      const panelWidth=Math.min(332,viewportWidth-2*gutter);
      const panelLeft=Math.max(gutter,Math.min(left+width-panelWidth,viewportWidth-panelWidth-gutter));
      const roomAbove=top-gutter-gap, roomBelow=viewportHeight-top-height-gap-gutter;
      const openAbove=roomBelow<280 && roomAbove>roomBelow;
      item.panel.style.width=panelWidth+'px';
      item.panel.style.left=(panelLeft-left)+'px';
      item.panel.style.maxHeight=Math.max(0,Math.min(540,openAbove?roomAbove:roomBelow))+'px';
      item.panel.style.top=openAbove?'auto':(height+gap)+'px';
      item.panel.style.bottom=openAbove?(height+gap)+'px':'auto';
    }
  }
  function schedule() { if (!scheduled && !stopped) { scheduled=true; requestAnimationFrame(layout); } }
  function applyAppearance({host,toolbar,label}) {
    BiyomAppearance.applyTheme(host,appearance.extensionTheme);
    toolbar.dataset.biyomDesign = appearance.videoButtonDesign;
    BiyomAppearance.applyButtonLabel(label,appearance.videoButtonStyle);
  }
  BiyomAppearance.observe(settings=>{
    appearance = settings;
    overlays.forEach(applyAppearance);
    if (overlays.size) schedule();
  });
  function scan() {
    if (musicSite) {
      if (window===window.top) add(document.documentElement);
      schedule();return;
    }
    document.querySelectorAll('video').forEach(add);
    // Some players render in an open shadow tree.
    function visit(root) {
      root.querySelectorAll('*').forEach(el => {
        if (el.localName === 'akis-download-overlay') return;
        if (el.shadowRoot) { el.shadowRoot.querySelectorAll('video').forEach(add); visit(el.shadowRoot); }
      });
    }
    visit(document); schedule();
  }
  const observer = new MutationObserver(changes => { if (changes.some(c => [...c.addedNodes].some(n => n.nodeType===1 && n.localName!=='akis-download-overlay'))) scan(); else schedule(); });
  observer.observe(document.documentElement,{childList:true,subtree:true});
  addEventListener('scroll',schedule,true); addEventListener('resize',schedule);
  document.addEventListener('fullscreenchange',schedule);
  document.addEventListener('loadedmetadata',schedule,true);
  if (musicSite && window===window.top)
    document.addEventListener('playing',()=>overlays.forEach(item=>void item.refresh()),true);
  chrome.runtime.onMessage.addListener(message => { if (message?.type==='AKIS_MEDIA_CHANGED') {overlays.forEach(item=>void item.refresh());schedule();} });
  const interval = setInterval(()=>{scan();overlays.forEach(item=>void item.refresh());},1500);
  document.addEventListener('keydown',event=>{
    if(event.key==='Escape')overlays.forEach(item=>item.close(event.composedPath().includes(item.host)));
  });
  addEventListener('pagehide',() => {
    // Keep listeners alive for back/forward cache; pageshow will restore positioning.
    overlays.forEach(item => item.host.style.setProperty('display','none','important'));
  });
  addEventListener('pageshow',scan);
  globalThis.biyomOverlay = {scan};
  chrome.runtime.onMessage.addListener((message,sender,reply)=>{
    if (sender.id!==chrome.runtime.id || message?.type!=='AKIS_PLAYER_SOURCES') return;
    const items=[...overlays.keys()].filter(video=>video.isConnected && /^(?:https?:\/\/|blob:)/i.test(video.currentSrc))
      .slice(0,32).map(video=>({...sources(video),height:video.videoHeight,activeSubtitles:activeSubtitles(video),
        subtitles:[...video.querySelectorAll('track[src]')].filter(track=>['subtitles','captions'].includes(track.kind))
          .slice(0,8).map(track=>({url:track.src,label:track.label,language:track.srclang}))}));
    reply({items});
  });
  chrome.runtime.onMessage.addListener((message,sender,reply)=>{
    if(sender.id!==chrome.runtime.id || message?.type!=='AKIS_OVERLAY_STATUS')return;
    scan();
    layout();
    const visible = [...overlays.values()].filter(item=>item.host.style.display==='block').length;
    const dismissed = [...overlays.keys()].filter(video=>dismissedVideos.has(video)).length;
    reply({videos:overlays.size,visible,dismissed});
  });
  scan();
  chrome.runtime.onMessage.addListener((message,sender,reply) => {
    if (sender.id !== chrome.runtime.id || message?.type !== 'AKIS_SCAN_PAGE_FILES') return;
    const links = new Set();
    for (const anchor of document.querySelectorAll('a[href]')) {
      try {
        const url = new URL(anchor.href);
        if (!['http:','https:'].includes(url.protocol) || url.username || url.password ||
            (!anchor.hasAttribute('download') && !AkisMedia.isFilePath(url.pathname))) continue;
        url.hash = '';
        links.add(url.href);
        if (links.size === 100) break;
      } catch { /* Ignore non-file links. */ }
    }
    reply({links:[...links]});
  });
})();
