(() => {
  'use strict';
  if (globalThis.biyomOverlay) { globalThis.biyomOverlay.scan(); return; }
  const overlays = new Map();
  let stopped = false, scheduled = false;
  const style = `
    :host{font-family:"Segoe UI",Arial,sans-serif;color:#16373d}
    *{box-sizing:border-box}[hidden]{display:none!important}
    button,select{font:inherit;color:inherit}
    button{pointer-events:auto;cursor:pointer;border:1px solid transparent;background:none}
    button:focus-visible,select:focus-visible{outline:2px solid #185f64;outline-offset:2px}
    .trigger{display:inline-flex;align-items:center;gap:5px;min-height:34px;border-color:#d4e5e7;border-radius:10px;
      background:#f9ffff;color:#172e36;padding:3px 11px 3px 7px;font-size:13px;font-weight:650;box-shadow:0 2px 12px #17323835}
    .trigger:hover,.trigger[aria-expanded=true]{background:#e8f8f9}.trigger img{width:23px;height:23px;object-fit:contain}
    .panel{position:absolute;pointer-events:auto;display:flex;flex-direction:column;gap:10px;overflow:auto;overscroll-behavior:contain;
      padding:14px;background:linear-gradient(150deg,#f6ffff,#e4f5f7);border:1px solid #c5dde1;border-radius:18px;
      box-shadow:0 12px 34px #17323840;font:13px/1.4 "Segoe UI",Arial,sans-serif;overflow-wrap:anywhere}
    .panel>*{flex-shrink:0}
    .preview{margin:0;aspect-ratio:16/9;overflow:hidden;border-radius:10px;background:#cbe1e4}
    .preview img,.preview canvas{display:block;width:100%;height:100%;object-fit:cover}
    .intro{display:flex;align-items:flex-start;justify-content:space-between;gap:8px}
    .title{font-size:15px;line-height:1.3;font-weight:650;margin:1px 0 0;display:-webkit-box;-webkit-line-clamp:2;-webkit-box-orient:vertical;overflow:hidden}
    .close,.back{background:#fbffff;border:1px solid #c5dde1;border-radius:8px}
    .close{flex:none;width:26px;height:26px;font-size:18px;line-height:1}.back{align-self:flex-start;padding:4px 8px}
    .close:hover,.back:hover{background:#e0f0f3}
    .format{display:flex;align-items:center;gap:8px;font-size:12px;color:#35585e}
    .format select{background:white;border:1px solid #c1d9dc;border-radius:7px;padding:4px 7px;cursor:pointer}
    .group{border-top:1px solid #c8dee2;padding-top:8px}.group+.group{margin-top:10px}
    .group-title{font-size:11px;font-weight:650;color:#35585e;margin:0 0 6px}
    .choices{display:grid;grid-template-columns:repeat(2,minmax(0,1fr));gap:6px}
    .choice{min-width:0;display:flex;align-items:flex-start;gap:6px;padding:6px;text-align:left;border-radius:9px;background:#faffff;
      border-color:#c7dde1;font-weight:650;line-height:1.3;color:#17363d}
    .choice:hover{border-color:#689ca3;background:#e1f1f3}
    .badge{flex:none;font-size:10px;letter-spacing:.03em;border-radius:5px;padding:3px 5px;background:#d6e9ec;color:#19454c}
    .choice[data-output=audio] .badge{background:#efdefb;color:#563272}
    .choice[data-output=stream] .badge{background:#fae9d5;color:#69491e}
    .choice-body{min-width:0;align-self:center}.choice-detail{display:block;color:#45626a;font-size:10px;font-weight:500;margin-top:3px}
    .status{font-size:11px;color:#395a60}.status:empty{display:none}
  `;
  const overlayStyle = new CSSStyleSheet();
  overlayStyle.replaceSync(style);
  const fileTypes = {'video/mp4':'MP4','video/webm':'WEBM','video/ogg':'OGG','video/x-matroska':'MKV'};
  async function send(message) {
    try { return await chrome.runtime.sendMessage(message); }
    catch {
      return {ok:false,message:'Eklenti güncellenmiş olabilir. Sayfayı yenileyip yeniden deneyin.'};
    }
  }
  function sources(video) {
    const url = video.currentSrc || video.src || video.querySelector('source')?.src || '';
    const source = [...video.querySelectorAll('source')].find(s => s.src === url);
    return {url,mime:source?.type || ''};
  }
  function mediaTitle(video) {
    const title = video.getAttribute('title')?.trim() || document.title.trim().replace(/^\(\d+\)\s*/, '').replace(/\s*-\s*YouTube$/i, '');
    return title || 'Video';
  }
  function add(video) {
    if (overlays.has(video)) return;
    const host = document.createElement('akis-download-overlay');
    for (const [property,value] of Object.entries({
      all:'initial',position:'fixed','z-index':'2147483647','pointer-events':'none',display:'block',
      'font-family':'Segoe UI,Arial,sans-serif'
    })) host.style.setProperty(property,value,'important');
    const shadow = host.attachShadow({mode:'open'});
    shadow.adoptedStyleSheets = [overlayStyle];
    const button = document.createElement('button');
    button.type = 'button'; button.className = 'trigger'; button.title = 'Biyom indirme seçenekleri';
    const icon = document.createElement('img');
    icon.src = chrome.runtime.getURL('icons/indir.png'); icon.alt = '';
    button.append(icon,'İndir');
    button.setAttribute('aria-label','İndir');
    const panel = document.createElement('section'); panel.className = 'panel'; panel.id = 'download-options';
    panel.setAttribute('aria-labelledby','video-title');
    button.setAttribute('aria-controls',panel.id);
    shadow.append(button,panel);
    const item = {host,button,panel,video,busy:false,open:false,epoch:0,refreshing:false,lastKey:'',youtube:null};
    panel.hidden=true;
    function close(refocus=false) {
      if(!item.open)return;
      item.open=false;item.epoch++;panel.hidden=true;button.setAttribute('aria-expanded','false');
      if(refocus)button.focus();
    }
    item.close=close;
    const preview=document.createElement('figure');preview.className='preview';preview.hidden=true;
    const image=document.createElement('img');image.alt='';image.referrerPolicy='no-referrer';
    const frame=document.createElement('canvas');frame.width=384;frame.height=216;frame.hidden=true;
    preview.append(image,frame);
    image.addEventListener('load',()=>{ if(frame.hidden)preview.hidden=false; });
    image.addEventListener('error',()=>{ if(frame.hidden)preview.hidden=true; });
    const intro=document.createElement('header');intro.className='intro';
    const title=document.createElement('h2');title.id='video-title';title.className='title';
    const dismiss=document.createElement('button');dismiss.className='close';dismiss.type='button';
    dismiss.textContent='×';dismiss.setAttribute('aria-label','İndirme seçeneklerini kapat');
    dismiss.addEventListener('click',event=>{ if(event.isTrusted)close(true); });
    intro.append(title,dismiss);
    function updatePreview() {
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
    video.addEventListener('loadeddata',previewLoaded);
    const list=document.createElement('div');
    const status=document.createElement('div');status.className='status';status.setAttribute('role','status');
    const container=document.createElement('select');
    container.setAttribute('aria-label','Video çıktı biçimi');
    for (const ext of ['mkv','mp4']) { const option=document.createElement('option');option.value=ext;option.textContent=ext.toUpperCase();container.append(option); }
    const formatLabel=document.createElement('label');formatLabel.className='format';
    formatLabel.append('Video biçimi ',container);
    const back=document.createElement('button');
    back.type='button';back.className='back';back.textContent='← Video kaynakları';back.hidden=true;
    back.addEventListener('click',event=>{
      if(!event.isTrusted || item.busy)return;
      item.epoch++;item.stream=null;item.youtube=null;void refresh(true);
    });
    container.addEventListener('change',()=>{
      if(item.youtube) render(item.youtube);
    });
    panel.replaceChildren(preview,intro,back,formatLabel,list,status);formatLabel.hidden=true;
    async function refresh(force=false) {
      if(!item.open || item.busy || item.refreshing)return;
      const page=AkisMedia.youtubePage(location.href);
      const selected=sources(video);
      const key=page||selected.url;
      if(item.lastKey!==key){item.youtube=null;item.stream=null;item.nextInspect=0;item.lastKey=key;formatLabel.hidden=true;list.replaceChildren();status.textContent='Kaynaklar aranıyor…';updatePreview();}
      const epoch=item.epoch;
      back.hidden=!item.stream;
      item.refreshing=true;
      try {
        let result;
        if(page || item.stream) {
          if(item.youtube && !force)return;
          if(!force && (item.stream || Date.now()<(item.nextInspect||0)))return;
          item.nextInspect=Date.now()+15000;
          result=item.stream ? await send({type:'AKIS_STREAM_FORMATS',url:item.stream.url}) :
            await send({type:'AKIS_YOUTUBE_FORMATS',url:page});
        } else result=await send({type:'AKIS_RESOLVE',...selected});
        if(!item.open||epoch!==item.epoch||key!==(AkisMedia.youtubePage(location.href)||sources(video).url))return;
        if(!result?.ok){status.textContent=result?.message||'Kaynaklar alınamadı.';return;}
        if(page || item.stream)item.youtube=result;
        render(result);
      } finally { item.refreshing=false; if(item.open && epoch!==item.epoch) void refresh(true); }
    }
    function render(result) {
        const page=AkisMedia.youtubePage(location.href);
        const selection=page || item.stream?.url;
        const videos=selection?(result.options||[]):[];
        const audio=page?(result.audioBitrates||[]).filter(rate=>[320,256].includes(rate)):[];
        const choices=selection?[...audio.map(rate=>({height:0,audioBitrate:rate,label:`MP3 · ${rate} kbps`})),
          ...videos.filter(option=>!option.container || option.container===container.value)]:
          [...(result.candidates||[]),...(result.streams||[])];
        formatLabel.hidden=!videos.length;
        const signature=JSON.stringify([selection,selection?container.value:null,choices]);
        if(item.signature===signature && list.childElementCount)return;
        item.signature=signature;list.replaceChildren();
        status.textContent=choices.length ? '':
          (selection?'Bu video biçimi için seçenek bulunamadı.':'Henüz uygun kaynak bulunamadı. Videoyu oynatıp kalitesini değiştirin.');
        const groups=new Map();
        const ordered=[...choices].sort((a,b)=>Number(!!a.audioBitrate)-Number(!!b.audioBitrate));
        for(const media of ordered){
          const kind=media.audioBitrate?'audio':media.stream?'stream':'video';
          if(!groups.has(kind)){
            const group=document.createElement('section');group.className='group';
            const heading=document.createElement('h3');heading.className='group-title';
            heading.textContent={video:'Video',audio:'Ses',stream:'Yayın kaynakları'}[kind];
            const grid=document.createElement('div');grid.className='choices';group.append(heading,grid);
            list.append(group);groups.set(kind,grid);
          }
          const choice=document.createElement('button');choice.type='button';choice.className='choice';
          choice.dataset.output=kind;
          const badge=document.createElement('span');badge.className='badge';
          badge.textContent=media.audioBitrate?'MP3':media.stream|| (selection?container.value.toUpperCase():fileTypes[media.mime]||'VİDEO');
          const body=document.createElement('span');body.className='choice-body';
          const [quality,...metadata]=selection && !media.audioBitrate?media.label.split(' · '):[];
          body.textContent=media.audioBitrate?`${media.audioBitrate} kbps`:media.stream?'Kaliteleri göster':quality||media.name;
          const info=metadata.join(' · ')||(media.stream?media.name:media.size?`${(media.size/1048576).toFixed(1)} MB`:'');
          if(info){
            const detail=document.createElement('span');detail.className='choice-detail';detail.textContent=info;body.append(detail);
          }
          choice.append(badge,body);
          choice.addEventListener('click',event=>{
            if(!event.isTrusted||item.busy)return;
            event.preventDefault();event.stopPropagation();
            if(!selection && media.stream){
              item.epoch++;item.stream=media;item.youtube=null;list.replaceChildren();status.textContent='Yayın kaliteleri aranıyor…';void refresh(true);return;
            }
            void download(selection?{...media,type:page?'AKIS_YOUTUBE_DOWNLOAD':'AKIS_STREAM_DOWNLOAD',url:selection,
              container:media.audioBitrate?'mp3':container.value}:media);
          });groups.get(kind).append(choice);
        }
        schedule();
    }
    item.refresh=refresh;
    overlays.set(video,item);
    async function download(media) {
      item.busy=true;status.textContent="Biyom'a gönderiliyor…";
      try {
        const result=await send(media.type?
          {type:media.type,url:media.url,height:media.height,container:media.container,audioBitrate:media.audioBitrate,
            videoId:media.videoId,audioId:media.audioId,title:mediaTitle(video)}:
          {type:'AKIS_DOWNLOAD',url:media.url,mime:media.mime,title:mediaTitle(video)});
        if(item.open)status.textContent=result?.message||'Aktarım yanıtı alınamadı.';
      } finally { item.busy=false; }
    }
    button.setAttribute('aria-expanded','false');
    button.addEventListener('click',event=>{
      if(!event.isTrusted)return;
      event.preventDefault();event.stopPropagation();
      if(item.open){close();return;}
      item.open=true;item.epoch++;panel.hidden=false;button.setAttribute('aria-expanded','true');
      updatePreview();schedule();void refresh(true);
    });
    const outside=event=>{if(item.open&&!event.composedPath().includes(host))close();};
    document.addEventListener('pointerdown',outside,true);
    item.cleanup=()=>{document.removeEventListener('pointerdown',outside,true);video.removeEventListener('loadeddata',previewLoaded);};
    const observer = new ResizeObserver(schedule); observer.observe(video); item.observer=observer;
  }
  function layout() {
    scheduled=false;
    if (stopped) return;
    const fullscreen = document.fullscreenElement;
    const youtube = AkisMedia.youtubePage(location.href);
    for (const [video,item] of overlays) {
      if (!video.isConnected) { item.observer.disconnect(); item.cleanup(); item.host.remove(); overlays.delete(video); continue; }
      const player = youtube ? video.closest('.html5-video-player, #movie_player') : null;
      const playerRect = player?.getBoundingClientRect();
      const rect = playerRect?.width >= 180 && playerRect.height >= 100 ? playerRect : video.getBoundingClientRect();
      const hidden = rect.width<180 || rect.height<100 || rect.bottom<=0 || rect.top>=innerHeight || rect.right<=0 || rect.left>=innerWidth || (fullscreen && !fullscreen.contains(video));
      if (hidden) { item.host.style.setProperty('display','none','important'); continue; }
      // The browser's native video fullscreen surface cannot contain an HTML overlay.
      if (fullscreen === video) { item.host.style.setProperty('display','none','important'); continue; }
      const parent = fullscreen || document.documentElement;
      if (item.host.parentNode !== parent) parent.append(item.host);
      item.host.style.setProperty('display','block','important');
      const gutter=8, gap=6;
      const width=item.button.offsetWidth, height=item.button.offsetHeight;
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
  function scan() {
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
    if(sender.id!==chrome.runtime.id || message?.type!=='AKIS_OVERLAY_STATUS')return;
    scan();
    layout();
    reply({videos:overlays.size,visible:[...overlays.values()].filter(item=>item.host.style.display==='block').length});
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
