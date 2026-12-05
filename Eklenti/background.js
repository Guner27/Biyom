importScripts('media.js');
importScripts('hls.js');
importScripts('quality-cache.js');
const HOST = 'com.akis.download';
const PREFIX = 'akis-media:';
const inPrivateContext = chrome.extension?.inIncognitoContext === true;
const sharedPrivateContext = chrome.runtime.getURL('').startsWith('moz-extension:');
// Firefox shares its background page across windows. Keep tab-keyed observations in memory.
async function memoryOnlyForTab(tabId, explicit) {
  return (await tabPrivacy(tabId,explicit)) !== false;
}

async function tabPrivacy(tabId, explicit) {
  if (!sharedPrivateContext) return inPrivateContext;
  if (typeof explicit === 'boolean') return explicit;
  const tab = Number.isInteger(tabId) && tabId >= 0 ? await chrome.tabs.get(tabId).catch(() => null) : null;
  return tab?.incognito;
}
const pending = new Set();
const sessions = new Map();
const privateMedia = new Map();
const quality = AkisQualityCache.create(request => native(request),inPrivateContext ? null : chrome.storage.session);
const privateQuality = sharedPrivateContext ? AkisQualityCache.create(request => native(request),null) : quality;
async function qualityForTab(tabId, explicit) {
  return await memoryOnlyForTab(tabId,explicit) ? privateQuality : quality;
}
const keyFor = (tab,frame,documentId) => PREFIX + tab + ':' + frame + ':' + (documentId || 'unknown');
const hls = AkisHls.catalog(scope => {
  const [,tab,frame] = scope.split(':');
  notify(Number(tab),Number(frame));
});
const referrers = new Map();
const mediaUrls = ['http://*/*','https://*/*'];
const probeAttempts = new Map();
let activeMediaProbes = 0;
importScripts('subtitles.js');

function captureReferer(details) {
  if (details.tabId < 0 || details.method !== 'GET') return;
  const header = details.requestHeaders?.find(item => item.name.toLowerCase() === 'referer');
  const referer = httpFileUrl(header?.value);
  if (!referer || referer.protocol === 'https:' && details.url.startsWith('http:')) return;
  if (referrers.size >= 384) referrers.delete(referrers.keys().next().value);
  referrers.set(details.requestId,{url:details.url,tab:details.tabId,frame:details.frameId,
    documentId:details.documentId,referer:referer.href,time:Date.now()});
}

if (chrome.webRequest.onSendHeaders) {
  const filter = {urls:mediaUrls,types:['media','xmlhttprequest','other','main_frame','sub_frame']};
  try { chrome.webRequest.onSendHeaders.addListener(captureReferer,filter,['requestHeaders','extraHeaders']); }
  catch { chrome.webRequest.onSendHeaders.addListener(captureReferer,filter,['requestHeaders']); }
}

function publicMedia({referer,...source}) { return source; }

function grouped(sources,scope) {
  return AkisHls.sources(sources.filter(source=>!source.fragment).map(publicMedia),url => hls.info(scope,url));
}

function activeDocument(frame) {
  return !frame.documentLifecycle || frame.documentLifecycle === 'active';
}

async function streamPage(tabId,frameId,documentId,fallback) {
  const frame = await chrome.webNavigation.getFrame({tabId,frameId}).catch(() => null);
  if (frame && (!activeDocument(frame) || frame.documentId && documentId && frame.documentId !== documentId)) return null;
  return httpFileUrl(frame?.url || fallback)?.href || '';
}

function streamInspection(source,sourcePage,provider) {
  return {action:'inspect-stream',url:source.url,mime:source.mime,sourcePage,...(provider?{provider}:{})};
}

async function streamFormats(scope,source,sourcePage,foreground,provider) {
  return (await qualityForTab(Number(scope.slice(PREFIX.length).split(':')[0]))).get(scope.slice(PREFIX.length),streamInspection(source,sourcePage,provider),foreground);
}

function sourceEstimate(entry,selection) {
  if (!entry) return null;
  const {result,observedAt}=entry;
  let sourceBytes, durationSeconds, music;
  if (selection.container==='mp3') {
    if (!result.audioBitrates?.includes(selection.audioBitrate)) return null;
    sourceBytes=result.mp3SourceBytes;
    durationSeconds=result.durationSeconds;
    music=result.music || undefined;
    if (!Number.isFinite(durationSeconds) || durationSeconds<=0) return null;
  } else if (['m4a','webm'].includes(selection.container)) {
    sourceBytes=result.sourceAudio?.find(option=>option.container===selection.container &&
      option.audioId===selection.audioId)?.bytes;
  } else if (selection.videoId) {
    sourceBytes=result.options?.find(option=>option.height===selection.height &&
      option.container===selection.container && option.videoId===selection.videoId &&
      (option.audioId || '')===selection.audioId)?.sourceBytes;
  }
  return Number.isSafeInteger(sourceBytes) && sourceBytes>0 ? {sourceBytes,observedAt,durationSeconds,music} : null;
}

async function prepareStream(details,media,scope) {
  if (!activeDocument(details)) return;
  const {tabId,frameId,documentId} = details;
  const sourcePage = await streamPage(tabId,frameId,documentId,details.documentUrl || details.initiator);
  if (!sourcePage || AkisMedia.youtubePage(sourcePage) ||
      (!details.documentUrl && AkisMedia.youtubePage((await chrome.tabs.get(tabId).catch(() => null))?.url))) return;
  let needsNative = true;
  if (media.stream === 'HLS') {
    await hls.prepare(scope,media);
    const preview = hls.info(scope,media.url);
    needsNative = !preview?.options.length || preview.missingVideoQuality || preview.hasExtraTracks;
    const manifests = await stored(tabId,frameId,documentId);
    const master = manifests.find(item => item.stream === 'HLS' && item.url !== media.url && AkisHls.masterName(item.name));
    if (master) await hls.prepare(scope,master);
  }
  const current = grouped(await stored(tabId,frameId,documentId),scope);
  if (!current.some(item => item.url === media.url)) return;
  if (sourcePage !== await streamPage(tabId,frameId,documentId,details.documentUrl || details.initiator)) return;
  if (needsNative) void streamFormats(scope,media,sourcePage,false,'biyom');
  await streamFormats(scope,media,sourcePage,false,'yt-dlp');
}

async function pageSubtitles(tabId, frameId, documentId, source) {
  const scope=keyFor(tabId,frameId,documentId);
  const streams=grouped(await stored(tabId,frameId,documentId),scope).filter(item=>item.stream==='HLS');
  const playerSource=streams.find(item=>item.url===source.url);
  if (!playerSource) return [];
  const target=documentId ? {documentId} : {frameId};
  const reply=await chrome.tabs.sendMessage(tabId,{type:'AKIS_PLAYER_SOURCES'},target).catch(()=>null);
  const items=Array.isArray(reply?.items)?reply.items:[];
  const linked=items.filter(item=>AkisMedia.matchesPlayer(playerSource,item?.url));
  const player=linked.length===1 ? linked[0] : linked.length===0 && items.length===1 && streams.length===1 &&
    /^blob:/i.test(items[0]?.url || '') ? items[0] : null;
  if (!Array.isArray(player?.subtitles)) return [];
  const tracks=new Map();
  for (const track of player.subtitles.slice(0,8)) {
    const address=httpFileUrl(track?.url);
    if (!address || address.href.length>4096 || source.url.startsWith('https:') && address.protocol!=='https:') continue;
    const hash=await crypto.subtle.digest('SHA-256',new TextEncoder().encode(address.href));
    const id='page:'+Array.from(new Uint8Array(hash),byte=>byte.toString(16).padStart(2,'0')).join('');
    const language=String(track.language||'').slice(0,32);
    tracks.set(id,{id,url:address.href,label:String(track.label||language||'Altyazı').slice(0,64),language});
  }
  return [...tracks.values()];
}

function addPageSubtitles(reply, tracks) {
  if (!reply?.ok || !tracks.length || !reply.options?.some(option=>option.streamKey)) return reply;
  const groups=new Map((reply.trackGroups || []).map(group=>[group.id,group]));
  const options=reply.options.map(option=>{
    if (!option.streamKey) return option;
    const id=option.trackGroup || 'page-subtitles';
    const group=groups.get(id) || {id,audio:[],subtitles:[]};
    groups.set(id,{...group,subtitles:[...new Map([...group.subtitles,...tracks.map(({url,...track})=>track)]
      .map(track=>[track.id,track])).values()]});
    return {...option,trackGroup:id};
  });
  return {...reply,options,trackGroups:[...groups.values()]};
}

async function tabMedia(tabId) {
  const frames = await chrome.webNavigation.getAllFrames({tabId});
  const current = (frames || []).filter(activeDocument);
  const lists = await Promise.all(current.map(async frame => {
    const sources = grouped(await stored(tabId,frame.frameId,frame.documentId),keyFor(tabId,frame.frameId,frame.documentId));
    const players = await chrome.tabs.sendMessage(tabId,{type:'AKIS_PLAYER_SOURCES'},{frameId:frame.frameId}).catch(() => null);
    const items = Array.isArray(players?.items) ? players.items : [];
    const subtitles=await subtitleCards(tabId,frame.frameId,frame.documentId,'',items);
    return {subtitles,candidates:sources.map(media => {
      const played = items.find(item => AkisMedia.matchesPlayer(media,item?.url));
      const linked = played || items.find(item=>AkisMedia.playerUrls(item).some(url=>AkisMedia.matchesPlayer(media,url)));
      const height = played && (!media.stream || !media.hlsMaster && media.url===played.url) &&
        Number.isInteger(played.height) && played.height > 0 && played.height <= 8640 ? played.height : undefined;
      return {...media,frameId:frame.frameId,documentId:frame.documentId,playerMatch:!!linked,height};
    })};
  }));
  const candidates=lists.flatMap(list=>list.candidates)
    .sort((a,b) => Number(b.playerMatch)-Number(a.playerMatch) ||
      Number(!!b.hlsMaster)-Number(!!a.hlsMaster) || Number(!!b.stream)-Number(!!a.stream) || b.time-a.time);
  return {candidates,subtitles:lists.flatMap(list=>list.subtitles).map(({entry,...track})=>track)};
}

async function popupSource(message,kind) {
  if (!Number.isInteger(message.tabId) || !Number.isInteger(message.frameId)) return null;
  const frame = await chrome.webNavigation.getFrame({tabId:message.tabId,frameId:message.frameId});
  if (!frame || frame.documentId !== message.documentId || !activeDocument(frame)) return null;
  const source = (await stored(message.tabId,message.frameId,frame.documentId))
    .find(media => !media.fragment && (kind === 'stream' ? media.stream : !media.stream) && media.url === message.url);
  return source && {source,page:frame.url,scope:keyFor(message.tabId,message.frameId,frame.documentId)};
}
const popupSender = sender => sender.id === chrome.runtime.id && sender.url === chrome.runtime.getURL('popup.html');
async function stored(tab, frame, documentId) {
  const key = keyFor(tab,frame,documentId);
  if (await memoryOnlyForTab(tab)) return (privateMedia.get(key) || []).filter(v => Date.now() - v.time < 30*60*1000);
  const data = await chrome.storage.session.get(key);
  return (data[key] || []).filter(v => Date.now() - v.time < 30*60*1000);
}
function notify(tab,frame) {
  chrome.tabs.sendMessage(tab,{type:'AKIS_MEDIA_CHANGED'},{frameId:frame}).catch(() => {});
}
async function probeMedia(url, scope) {
  const id = scope+'\n'+url;
  const now = Date.now();
  const previous = probeAttempts.get(id);
  if (previous && now-previous.time < 60000) return previous.result;
  if (activeMediaProbes >= 2) return '';
  if (probeAttempts.size >= 256) probeAttempts.delete(probeAttempts.keys().next().value);
  const recent = [...probeAttempts].filter(([key,entry])=>key.startsWith(scope+'\n') && now-entry.time < 30000);
  if (recent.length >= 6) return '';
  const result = readPrefix();
  probeAttempts.set(id,{time:now,result});
  return result;

  async function readPrefix() {
    activeMediaProbes++;
    let reader;
    try {
      const response = await fetch(url,{credentials:'omit',redirect:'error',referrerPolicy:'no-referrer',
        headers:{Range:'bytes=0-4095'},signal:AbortSignal.timeout(1800)});
      reader = response.body?.getReader();
      const range = response.headers.get('content-range') || '';
      if (!reader || response.status!==200 && !(response.status===206 && /^bytes 0-\d+\/(?:\*|\d+)$/i.test(range))) return '';
      const prefix = new Uint8Array(4096);
      let used = 0;
      let done = false;
      while (used < prefix.length) {
        const chunk = await reader.read();
        if (chunk.done) { done = true; break; }
        const copy = chunk.value.subarray(0,prefix.length-used);
        prefix.set(copy,used);
        used += copy.byteLength;
      }
      const total = AkisMedia.responseSize(response.status,response.headers.get('content-length'),range);
      return AkisMedia.inspectPrefix(prefix.subarray(0,used),total===used || response.status===200 && done);
    } catch { return ''; }
    finally {
      if (reader) void reader.cancel().catch(()=>{});
      activeMediaProbes--;
    }
  }
}

chrome.webRequest.onHeadersReceived.addListener(details => {
  const origin = referrers.get(details.requestId);
  referrers.delete(details.requestId);
  if (details.tabId < 0 || details.method !== 'GET' || ![200,206].includes(details.statusCode) || !activeDocument(details)) return;
  const header = name => details.responseHeaders?.find(item=>item.name.toLowerCase()===name)?.value || '';
  const type = header('content-type');
  const name = AkisMedia.dispositionName(header('content-disposition'));
  const manifest = AkisMedia.manifest(details.url,type,name);
  const segment = !manifest && !!name && AkisMedia.isSegmentName(name);
  const candidate = manifest || AkisMedia.describe(details.url,type,segment?'':name);
  const key = keyFor(details.tabId,details.frameId,details.documentId);
  const kind = type.split(';')[0].trim().toLowerCase();
  const manifestHint = !candidate && /^(?:|application\/octet-stream|text\/plain|application\/xml|text\/xml)$/.test(kind) &&
    /(?:^|[./_-])(?:manifest|playlist|master)(?=$|[./_?-])/i.test(new URL(details.url).pathname);
  const ambiguous = !segment && details.type==='xmlhttprequest' && (candidate?.mime==='video/mp4' || manifestHint);
  if (!candidate && !ambiguous) return;
  const sample = ambiguous ? probeMedia(details.url,key) : '';
  const referer = origin && origin.url === details.url &&
    origin.tab === details.tabId && origin.frame === details.frameId && origin.documentId === details.documentId &&
    Date.now()-origin.time < 60000 ? origin.referer : '';
  const previous = sessions.get(key) || Promise.resolve();
  const next = previous.then(async () => {
    const kind = await sample;
    if (!sessions.has(key)) return;
    const media = kind==='hls' || kind==='dash'
      ? AkisMedia.manifest(details.url,kind==='hls'?'application/vnd.apple.mpegurl':'application/dash+xml',name)
      : candidate;
    if (!media) return;
    const sources = await stored(details.tabId,details.frameId,details.documentId);
    if (!sessions.has(key)) return;
    const fragment = segment || kind==='fragment' || !media.stream && sources.some(item=>item.url===media.url && item.fragment);
    const size = AkisMedia.responseSize(details.statusCode,header('content-length'),header('content-range'));
    const entries = [...sources.filter(item=>item.url!==media.url),{...media,fragment,
      referer:media.mime==='video/mp4'?referer:'',size,time:Date.now()}];
    const updated = [...entries.filter(item=>!item.fragment).slice(-40),...entries.filter(item=>item.fragment).slice(-16)];
    if (await memoryOnlyForTab(details.tabId,details.incognito)) {
      privateMedia.delete(key);
      privateMedia.set(key,updated);
      if (privateMedia.size > 128) privateMedia.delete(privateMedia.keys().next().value);
    } else {
      await chrome.storage.session.set({[key]:updated});
    }
    notify(details.tabId,details.frameId);
    if (media.stream && !sources.some(source => source.url === media.url))
      void prepareStream(details,media,key).catch(() => {});
  }).catch(() => {}).finally(() => { if (sessions.get(key) === next) sessions.delete(key); });
  sessions.set(key,next);
},{urls:['http://*/*','https://*/*']},['responseHeaders']);
async function clearTab(tabId) {
  hls.clear(PREFIX+tabId+':');
  quality.clear(tabId+':');
  if (sharedPrivateContext) privateQuality.clear(tabId+':');
  for (const key of probeAttempts.keys()) if (key.startsWith(PREFIX+tabId+':')) probeAttempts.delete(key);
  for (const [id,item] of referrers) if (item.tab === tabId) referrers.delete(id);
  if (sharedPrivateContext || inPrivateContext) {
    for (const key of sessions.keys()) if (key.startsWith(PREFIX + tabId + ':')) sessions.delete(key);
    for (const key of privateMedia.keys()) if (key.startsWith(PREFIX + tabId + ':')) privateMedia.delete(key);
    for (const key of subtitleMemory.keys()) if (key.startsWith(PREFIX + tabId + ':')) subtitleMemory.delete(key);
    if (inPrivateContext) return;
  }
  const data = await chrome.storage.session.get(null);
  const keys = Object.keys(data).filter(k => k.startsWith(PREFIX + tabId + ':'));
  if (keys.length) await chrome.storage.session.remove(keys);
}
chrome.tabs.onRemoved.addListener(tab => { void clearTab(tab); });
chrome.webRequest.onBeforeRequest.addListener(details => {
  if (details.type === 'main_frame') void clearTab(details.tabId);
  else if (sharedPrivateContext) void clearFrame(details.tabId,details.frameId);
},{urls:['http://*/*','https://*/*'],types:['main_frame','sub_frame']});

async function clearFrame(tabId,frameId) {
  const prefix=PREFIX+tabId+':'+frameId+':';
  hls.clear(prefix);
  quality.clear(prefix.slice(PREFIX.length));
  privateQuality.clear(prefix.slice(PREFIX.length));
  for (const key of sessions.keys()) if (key.startsWith(prefix)) sessions.delete(key);
  for (const key of privateMedia.keys()) if (key.startsWith(prefix)) privateMedia.delete(key);
  for (const key of subtitleMemory.keys()) if (key.startsWith(prefix)) subtitleMemory.delete(key);
  for (const key of probeAttempts.keys()) if (key.startsWith(prefix)) probeAttempts.delete(key);
  for (const [id,item] of referrers) if (item.tab===tabId && item.frame===frameId) referrers.delete(id);
  const data=await chrome.storage.session.get(null);
  const keys=Object.keys(data).filter(key=>key.startsWith(prefix));
  if (keys.length) await chrome.storage.session.remove(keys);
}
async function native(request, chunks) {
  try {
    if (!chrome.runtime.connectNative) {
      if (chunks) return {ok:false,message:'Tarayıcı görsel aktarımını desteklemiyor.'};
      return await chrome.runtime.sendNativeMessage(HOST,request);
    }
    return await new Promise((resolve, reject) => {
      const port = chrome.runtime.connectNative(HOST);
      port.onMessage.addListener(response => { resolve(response); port.disconnect(); });
      port.onDisconnect.addListener(() => reject(new Error(port.error?.message || chrome.runtime.lastError?.message || 'Biyom köprüsü kapandı.')));
      try {
        port.postMessage(request);
        if (chunks) for (const data of chunks) port.postMessage({data});
      } catch (error) { port.disconnect(); reject(error); }
    });
  }
  catch (error) {
    const detail = error?.message || '';
    if (/host not found|not registered/i.test(detail))
      return {ok:false,message:'Biyom köprüsü tarayıcıda kayıtlı değil. EklentiyiKur.cmd dosyasını çalıştırın.'};
    if (/forbidden|not allowed|access.*denied/i.test(detail))
      return {ok:false,message:'Bu uzantı kimliği için Biyom köprüsünü EklentiyiKur.cmd ile yeniden kaydedin.'};
    return {ok:false,message:'Biyom köprüsü açılamadı. EklentiyiKur.cmd ile köprü kaydını onarın.'};
  }
}
async function validatedYoutubePage(value, sender) {
  const requested = AkisMedia.youtubePage(value);
  if (!requested || !Number.isInteger(sender.frameId)) return null;
  // History navigation can change the current page without recreating the content script.
  try {
    const frame = await chrome.webNavigation.getFrame({tabId:sender.tab.id,frameId:sender.frameId});
    if (!frame || (sender.documentId && frame.documentId && sender.documentId !== frame.documentId))
      return null;
    return AkisMedia.youtubePage(frame.url) === requested ? requested : null;
  } catch {
    if (sender.frameId !== 0 || !chrome.tabs.get) return null;
    try {
      const tab = await chrome.tabs.get(sender.tab.id);
      return AkisMedia.youtubePage(tab.url) === requested ? requested : null;
    } catch { return null; }
  }
}
async function refreshVideoOverlay(tabId) {
  if (!Number.isInteger(tabId)) return {ok:false,message:'Aktif sekme bulunamadı.'};
  const tab = await chrome.tabs.get(tabId);
  if (!httpFileUrl(tab.url)) return {ok:false,message:'Önce videonun bulunduğu web sekmesini açın.'};
  const frames = await chrome.webNavigation.getAllFrames({tabId}).catch(() => null);
  const frameIds = (frames?.map(frame=>frame.frameId) || [0]).slice(0,32);
  const statuses = await Promise.allSettled(frameIds.map(frameId => ensureVideoOverlay(tabId,frameId)));
  const available = statuses.flatMap(item=>item.status==='fulfilled' && item.value ? [item.value] : []);
  if (!available.length)
    return {ok:false,message:'Bu siteye erişim sağlanamadı. Biyom’un site erişimini kontrol edin ve sekmeyi yenileyin.'};
  if (available.some(item=>item.visible>0)) return {ok:true,message:'Biyom düğmesi bu sekmede hazır.'};
  const players = available.filter(item=>item.videos>0);
  if (players.length && players.every(item=>item.dismissed===item.videos))
    return {ok:false,message:'Video düğmeleri gizlendi. Yeniden göstermek için sayfayı yenileyin.'};
  if (available.some(item=>item.videos>0))
    return {ok:false,message:'Video bulunuyor. Oynatıcıyı görünür alana getirin ve tarayıcının video tam ekranından çıkın.'};
  return {ok:false,message:'Bu sekmede video algılanmadı. Oynatmayı başlatıp yeniden deneyin.'};
}

async function ensureVideoOverlay(tabId,frameId) {
  const inspect = () => chrome.tabs.sendMessage(tabId,{type:'AKIS_OVERLAY_STATUS'},{frameId});
  const status = await inspect().catch(() => null);
  if (status) return status;
  await chrome.scripting.executeScript({target:{tabId,frameIds:[frameId]},files:['appearance.js','media.js','media-cards.js','content.js']});
  return inspect();
}

function warmYouTube(details) {
  const url = AkisMedia.youtubePage(details.url);
  if (Number.isInteger(details.tabId) && details.tabId >= 0 && url && !AkisMedia.musicHost(url) && activeDocument(details))
    void qualityForTab(details.tabId,details.incognito).then(cache=>cache.get(details.tabId+':youtube',{action:'inspect-youtube',url}));
}

function ensureYouTubeOverlay({tabId,frameId = 0,url}) {
  if (tabId < 0 || !AkisMedia.youtubePage(url) && !AkisMedia.musicHost(url)) return;
  void ensureVideoOverlay(tabId,frameId).catch(() => {});
}
const youtubeNavigation = {url:[{hostSuffix:'youtube.com'},{hostSuffix:'youtube-nocookie.com'},{hostEquals:'youtu.be'}]};
chrome.webNavigation.onCommitted?.addListener(warmYouTube,youtubeNavigation);
chrome.webNavigation.onCompleted?.addListener(ensureYouTubeOverlay,youtubeNavigation);
chrome.webNavigation.onHistoryStateUpdated?.addListener(details => {
  warmYouTube(details);
  ensureYouTubeOverlay(details);
},youtubeNavigation);
chrome.tabs.onActivated?.addListener(({tabId}) => {
  void chrome.tabs.get(tabId).then(tab => warmYouTube({tabId,url:tab.url})).catch(() => {});
});
chrome.runtime.onInstalled?.addListener(() => {
  void chrome.tabs.query({url:['*://*.youtube.com/*','*://*.youtube-nocookie.com/*']})
    .then(tabs => tabs.forEach(tab => {
      const details = {tabId:tab.id,url:tab.url};
      if (tab.active) warmYouTube(details);
      ensureYouTubeOverlay(details);
    })).catch(() => {});
});

async function currentMusic(tabId, documentId) {
  if (!Number.isInteger(tabId)) return null;
  const target = {tabId,frameId:0};
  const frame = await chrome.webNavigation.getFrame(target).catch(() => null);
  if (!frame || !activeDocument(frame) || !AkisMedia.musicHost(frame.url) ||
      documentId && frame.documentId && documentId !== frame.documentId) return null;
  const results = await chrome.scripting.executeScript({
    target:frame.documentId ? {tabId,documentIds:[frame.documentId]} : {tabId,frameIds:[0]},world:'MAIN',
    func:() => {
      if (location.origin !== 'https://music.youtube.com') return null;
      const layout = document.querySelector('ytmusic-app-layout');
      const data = document.getElementById('movie_player')?.getVideoData?.() ||
        layout?.playerApi?.getVideoData?.() || layout?.polymerController?.playerApi?.getVideoData?.();
      const playerLink = document.querySelector('ytmusic-player-bar a.title[href], ytmusic-miniplayer a.title[href]');
      const linkedId = playerLink ? new URL(playerLink.href).searchParams.get('v') : '';
      const pathId = location.pathname === '/watch' ? new URL(location.href).searchParams.get('v') : '';
      const id = data?.video_id || linkedId || pathId;
      if (!id) return null;
      const metadata = navigator.mediaSession?.metadata;
      const title = data?.title || playerLink?.textContent?.trim() || '';
      const sameTitle = metadata?.title && (!title || metadata.title.trim()===title.trim());
      const pixels = image => [...image.sizes.matchAll(/([0-9]+)x([0-9]+)/g)]
        .reduce((largest, [,width,height]) => Math.max(largest,Number(width)*Number(height)),0);
      const artwork = sameTitle ? [...(metadata.artwork || [])].sort((a,b)=>pixels(b)-pixels(a))[0]?.src : '';
      return {
        id, title:(sameTitle ? metadata.title : title).slice(0,512),
        artist:(sameTitle ? metadata.artist : data?.author || '').slice(0,512),
        album:(sameTitle ? metadata.album : '').slice(0,512), artwork:artwork?.slice(0,2048)
      };
    }
  }).catch(() => []);
  const result = results.find(entry => entry.frameId === 0)?.result;
  if (typeof result?.id !== 'string' || !/^[A-Za-z0-9_-]{11}$/.test(result.id)) return null;
  const text = value => typeof value === 'string' ? value.trim().slice(0,512) : '';
  return {id:result.id,url:'https://music.youtube.com/watch?v='+result.id, title:text(result.title),
    artist:text(result.artist),album:text(result.album),artwork:AkisMedia.musicArtwork(result.artwork)};
}

async function youtubeSource(message,sender,popup) {
  const requestedMusic = AkisMedia.musicPage(message.url);
  if (requestedMusic) {
    if (!popup && sender.frameId !== 0) return null;
    const music = await currentMusic(popup ? message.tabId : sender.tab.id, popup ? undefined : sender.documentId);
    return music?.url === requestedMusic ? requestedMusic : null;
  }
  if (!popup) return validatedYoutubePage(message.url,sender);
  if (!Number.isInteger(message.tabId)) return null;
  const tab = await chrome.tabs.get(message.tabId);
  const current = AkisMedia.youtubePage(tab.url);
  return current === AkisMedia.youtubePage(message.url) ? current : null;
}

chrome.runtime.onMessage.addListener((message,sender,reply) => {
  if (sender.id !== chrome.runtime.id) return false;
  const popup = popupSender(sender);
  const hasFrame = Number.isInteger(sender.tab?.id);
  if (!popup && !hasFrame) return false;
  const action = async () => {
    if (message?.type === 'AKIS_PING' && popup) return native({action:'ping'});
    if (message?.type === 'AKIS_REFRESH_OVERLAY' && popup) return refreshVideoOverlay(message.tabId);
    if (message?.type === 'AKIS_OFFER_PAGE_FILES' && popup && Number.isInteger(message.tabId))
      return offerPageFiles(message.tabId);
    if (popup && ['AKIS_BROWSER_FILES','AKIS_BROWSER_FILE'].includes(message?.type)) {
      const privacy=await tabPrivacy(message.tabId);
      if (message.type==='AKIS_BROWSER_FILES')
        return {ok:true,items:await listBrowserDownloads(privacy ?? null),lastHandoff:await lastBrowserHandoff(privacy ?? null)};
      if (privacy===undefined) return {ok:false,message:'Tarayıcı sekmesi bulunamadı.'};
      return handoffBrowserDownload(message.id,false,'',privacy);
    }
    if (message?.type === 'AKIS_TAB_SOURCES' && popup && Number.isInteger(message.tabId)) {
      return {ok:true,...await tabMedia(message.tabId)};
    }
    if (message?.type === 'AKIS_YOUTUBE_MUSIC_CURRENT' && (popup || sender.frameId === 0)) {
      const tabId = popup ? message.tabId : sender.tab.id;
      const music = await currentMusic(tabId,popup ? undefined : sender.documentId);
      if (music && !popup && music.url !== message.previous)
        void (await qualityForTab(tabId,sender.tab?.incognito)).get(tabId+':youtube',{action:'inspect-youtube',url:music.url});
      return {ok:true,music};
    }
    if (message?.type === 'AKIS_YOUTUBE_FORMATS' && (hasFrame || popup)) {
      const url = await youtubeSource(message,sender,popup);
      if (!url) return {ok:false,message:'Açık YouTube videosu değişmiş olabilir. Biyom listesini kapatıp yeniden açın.'};
      const tabId=popup ? message.tabId : sender.tab.id;
      return (await qualityForTab(tabId,sender.tab?.incognito)).get(tabId+':youtube',{action:'inspect-youtube',url},true);
    }
    const stream = message?.type === 'AKIS_STREAM_FORMATS' || message?.type === 'AKIS_STREAM_DOWNLOAD';
    if ((stream && (hasFrame || popup)) || (message?.type === 'AKIS_YOUTUBE_DOWNLOAD' && (hasFrame || popup))) {
      let source, page, scope;
      if (stream) {
        if (popup) ({source,page,scope} = await popupSource(message,'stream') || {});
        else {
          source = (await stored(sender.tab.id,sender.frameId,sender.documentId))
            .find(media => media.stream && media.url === message.url);
          page = await streamPage(sender.tab.id,sender.frameId,sender.documentId,sender.url);
          if (page === null) source = null;
          scope = keyFor(sender.tab.id,sender.frameId,sender.documentId);
        }
      }
      const url = stream ? source?.url : await youtubeSource(message,sender,popup);
      if (!url) return {ok:false,message:'Yayın kaynağı artık bu çerçevede bulunamadı. Listeyi yeniden açın.'};
      const context = stream ? {mime:source.mime,sourcePage:httpFileUrl(page)?.href || ''} : {};
      if (message.type === 'AKIS_STREAM_FORMATS') {
        const provider = message.provider;
        if (provider !== undefined && !['biyom','yt-dlp'].includes(provider))
          return {ok:false,message:'İndirme sağlayıcısı geçersiz.'};
        if (provider === 'yt-dlp') return streamFormats(scope,source,context.sourcePage,true,provider);
        if (source.stream === 'HLS') {
          const tabId=popup?message.tabId:sender.tab.id, frameId=popup?message.frameId:sender.frameId;
          const documentId=popup?message.documentId:sender.documentId;
          const [,tracks]=await Promise.all([hls.prepare(scope,source,true),pageSubtitles(tabId,frameId,documentId,source)]);
          const preview = hls.info(scope,url);
          if (preview?.options.length && !preview.missingVideoQuality && !preview.hasExtraTracks && !tracks.length) return {ok:true,options:preview.options};
          const resolved = await streamFormats(scope,source,context.sourcePage,true,provider);
          return resolved?.ok && resolved.options?.length || !preview?.options.length
            ? addPageSubtitles(resolved,tracks) : {ok:true,options:preview.options};
        }
        return streamFormats(scope,source,context.sourcePage,true,provider);
      }
      const height = message.height;
      const audioBitrate = message.audioBitrate ?? 0;
      const separate = message.container === 'mka' || message.container === 'srt';
      const sourceAudio = ['m4a','webm'].includes(message.container);
      const valid = sourceAudio ? !stream && AkisMedia.musicPage(url) && height===0 && audioBitrate===0
        : separate ? stream && audioBitrate===0 && Number.isInteger(height) && height>=0 && height<=8640
        : message.container === 'mp3'
        ? height === 0 && [320,256,128].includes(audioBitrate)
        : audioBitrate === 0 && Number.isInteger(height) && height >= (stream ? 0 : 1) && height <= 8640 && ['mp4','mkv'].includes(message.container);
      if (!valid)
        return {ok:false,message:'Kalite seçimi geçersiz.'};
      const videoId=message.videoId??'', audioId=message.audioId??'';
      const track=/^[A-Za-z0-9][A-Za-z0-9_.:-]{0,79}$/;
      const streamKey = message.streamKey ?? '';
      if (typeof streamKey !== 'string' || streamKey && (!stream || !/^[0-9a-f]{64}$/i.test(streamKey) ||
          videoId || audioId || message.videoPlaylist || message.audioPlaylist))
        return {ok:false,message:'Yerel yayın seçimi geçersiz.'};
      let hlsSelection;
      if (message.videoPlaylist || message.audioPlaylist) {
        if (source?.stream !== 'HLS' || videoId || audioId || audioBitrate)
          return {ok:false,message:'HLS yayın seçimi geçersiz.'};
        await hls.prepare(scope,source,true);
        const selected = hls.info(scope,url)?.options.find(option =>
          option.videoPlaylist === message.videoPlaylist && option.audioPlaylist === (message.audioPlaylist ?? '') &&
          option.height === height && option.container === message.container);
        if (!selected) return {ok:false,message:'Yayın listesi değişti. Kaliteleri tekrar açın.'};
        hlsSelection = {hlsVideoPlaylist:selected.videoPlaylist,hlsAudioPlaylist:selected.audioPlaylist};
      }
      if (typeof videoId!=='string' || typeof audioId!=='string' ||
          (videoId && !track.test(videoId)) || (audioId && (!sourceAudio && !videoId || audioId===videoId || !track.test(audioId))) ||
          (sourceAudio && (videoId || !audioId)) ||
          (audioBitrate && (videoId || stream)) || (stream && !videoId && !hlsSelection && !streamKey))
        return {ok:false,message:'Medya parçası seçimi geçersiz.'};
      let mediaTracks;
      if (message.mediaTracks !== undefined) {
        const {audio,subtitles} = message.mediaTracks || {};
        const validKeys = keys => Array.isArray(keys) && keys.length <= 8 &&
          keys.every(key => typeof key === 'string' && track.test(key)) && new Set(keys).size === keys.length;
        if ((!separate && !['mp4','mkv'].includes(message.container)) || (separate && !streamKey) ||
            hlsSelection || (!streamKey && !videoId) ||
            !validKeys(audio) || !validKeys(subtitles) || audio.length + subtitles.length === 0)
          return {ok:false,message:'Ses ve altyazı seçimi geçersiz.'};
        if (separate && (message.container==='mka' ? audio.length!==1 || subtitles.length!==0 : audio.length!==0 || subtitles.length!==1))
          return {ok:false,message:'Tek bir ses veya altyazı seçin.'};
        const pageIds=subtitles.filter(id=>id.startsWith('page:'));
        let external;
        if (pageIds.length) {
          if (source?.stream!=='HLS' || !streamKey) return {ok:false,message:'Sayfa altyazısı bu yayın için kullanılamıyor.'};
          const tracks=await pageSubtitles(popup?message.tabId:sender.tab.id,popup?message.frameId:sender.frameId,
            popup?message.documentId:sender.documentId,source);
          external=tracks.filter(track=>pageIds.includes(track.id));
          if (external.length!==pageIds.length) return {ok:false,message:'Sayfa altyazısı değişti. Listeyi yeniden açın.'};
        }
        mediaTracks = {audio,subtitles,...(external?{external}:{})};
      }
      if (separate && !mediaTracks) return {ok:false,message:'Ses veya altyazı seçimi gerekli.'};
      const title=String(message.title||'video')+(separate && message.trackLabel?' · '+String(message.trackLabel).slice(0,64):'');
      const music = !stream && message.container==='mp3' && AkisMedia.musicPage(url) && message.music
        ? AkisMedia.musicInfo(null,message.music) : null;
      let estimate;
      if (!mediaTracks && !streamKey && !hlsSelection) {
        const cache=await qualityForTab(popup ? message.tabId : sender.tab.id,sender.tab?.incognito);
        const entry = stream
          ? await cache.peek(scope.slice(PREFIX.length),streamInspection(source,context.sourcePage,'yt-dlp'))
          : await cache.peek((popup ? message.tabId : sender.tab.id)+':youtube',{action:'inspect-youtube',url});
        estimate=sourceEstimate(entry,{container:message.container,height,audioBitrate,videoId,audioId});
      }
      return native({action:stream?'download-stream':'download-youtube',url,title:title.slice(0,512),
        requestId:crypto.randomUUID(),height,container:message.container,audioBitrate,videoId,audioId,
        ...context,...hlsSelection,...(streamKey?{streamKey}:{}),...(mediaTracks?{mediaTracks}:{}),...(music?{music}:{}),...(estimate?{sourceEstimate:estimate}:{})});
    }
    if (message?.type === 'AKIS_RESOLVE' && hasFrame) {
      const sources = await stored(sender.tab.id,sender.frameId,sender.documentId);
      const subtitles=message.url ? await subtitleCards(sender.tab.id,sender.frameId,sender.documentId,message.url) : [];
      const scope = keyFor(sender.tab.id,sender.frameId,sender.documentId);
      const blocked = sources.filter(source=>source.fragment);
      const player = Array.isArray(message.alternatives)
        ? {alternatives:message.alternatives,otherSources:message.otherSources,multiple:message.multiple} : null;
      return {ok:true,...AkisMedia.resolve(message.url,message.mime,[...grouped(sources,scope),...blocked],player),
        subtitles:subtitles.map(({entry,...track})=>track)};
    }
    if (message?.type === 'AKIS_SUBTITLE_DOWNLOAD' && (hasFrame || popup)) {
      const tabId=popup?message.tabId:sender.tab.id, frameId=popup?message.frameId:sender.frameId;
      const documentId=popup?message.documentId:sender.documentId;
      if (!Number.isInteger(tabId) || !Number.isInteger(frameId) || typeof message.videoUrl!=='string' || !message.videoUrl ||
          message.videoUrl.length>8192 || !/^[a-f0-9]{64}$/.test(message.subtitleId || ''))
        return {ok:false,message:'Altyazı seçimi geçersiz.'};
      const sourcePage=await streamPage(tabId,frameId,documentId,popup?'':sender.url);
      if (!sourcePage) return {ok:false,message:'Altyazının açık olduğu sayfa değişti.'};
      const tracks=await subtitleCards(tabId,frameId,documentId,message.videoUrl);
      const track=tracks.find(item=>item.subtitleId===message.subtitleId);
      if (!track) return {ok:false,message:'Altyazı artık oynatıcıda etkin değil. Dili yeniden açıp deneyin.'};
      return native({action:'download-subtitle',url:track.entry.url,mime:track.entry.format,subtitleBytes:track.entry.size,
        sourcePage,title:(String(message.title||'Video').slice(0,440)+' · '+track.label),container:'srt',requestId:crypto.randomUUID()});
    }
    if (message?.type === 'AKIS_DOWNLOAD') {
      const observed = popup ? (await popupSource(message,'file'))?.source :
        (await stored(sender.tab.id,sender.frameId,sender.documentId)).find(item=>item.url===message.url);
      if (popup && !observed) return {ok:false,message:'Video kaynağı artık bu tarayıcı belgesinde bulunmuyor. Listeyi yeniden açın.'};
      if (observed?.fragment || observed?.stream) return {ok:false,message:'Bu adres tek başına bir video dosyası değil.'};
      const media = AkisMedia.describe(message.url,observed?.mime || message.mime);
      if (!media) return {ok:false,message:'Bu bağlantıda doğrudan video dosyası bulunamadı.'};
      const key = (sender.tab?.id ?? 'popup') + ':' + media.url;
      if (pending.has(key)) return {ok:false,message:'Bu video zaten aktarılıyor.'};
      pending.add(key);
      try {
        return await native({action:'download',url:media.url,mime:media.mime,title:String(message.title || media.name).slice(0,512),requestId:crypto.randomUUID(),...(media.mime==='video/mp4' && observed?.referer ? {referer:observed.referer} : {})});
      } finally { pending.delete(key); }
    }
    return {ok:false,message:'Bilinmeyen istek.'};
  };
  action().then(reply).catch(() => reply({ok:false,message:'Video bilgisi alınamadı. Sayfayı yenileyip yeniden deneyin.'}));
  return true;
});
importScripts('files.js');




