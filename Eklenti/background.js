importScripts('media.js');
const HOST = 'com.akis.download';
const PREFIX = 'akis-media:';
const inPrivateContext = chrome.extension?.inIncognitoContext === true;
const pending = new Set();
const sessions = new Map();
const privateMedia = new Map();
const keyFor = (tab,frame,documentId) => PREFIX + tab + ':' + frame + ':' + (documentId || 'unknown');
const popupSender = sender => sender.id === chrome.runtime.id && sender.url === chrome.runtime.getURL('popup.html');
async function stored(tab, frame, documentId) {
  const key = keyFor(tab,frame,documentId);
  if (inPrivateContext) return (privateMedia.get(key) || []).filter(v => Date.now() - v.time < 30*60*1000);
  const data = await chrome.storage.session.get(key);
  return (data[key] || []).filter(v => Date.now() - v.time < 30*60*1000);
}
function notify(tab,frame) {
  chrome.tabs.sendMessage(tab,{type:'AKIS_MEDIA_CHANGED'},{frameId:frame}).catch(() => {});
}
chrome.webRequest.onHeadersReceived.addListener(details => {
  if (details.tabId < 0 || details.method !== 'GET' || ![200,206].includes(details.statusCode)) return;
  const type = details.responseHeaders?.find(h => h.name.toLowerCase() === 'content-type')?.value || '';
  const media = AkisMedia.describe(details.url,type) || AkisMedia.manifest(details.url,type);
  if (!media) return;
  const key = keyFor(details.tabId,details.frameId,details.documentId);
  const previous = sessions.get(key) || Promise.resolve();
  const next = previous.then(async () => {
    const sources = await stored(details.tabId,details.frameId,details.documentId);
    const total = details.responseHeaders?.find(h=>h.name.toLowerCase()==='content-range')?.value?.match(/\/(\d+)$/)?.[1];
    const size = total || details.responseHeaders?.find(h => h.name.toLowerCase() === 'content-length')?.value;
    const updated = [...sources.filter(v => v.url !== media.url),{...media,size:Number(size)||0,time:Date.now()}].slice(-40);
    if (inPrivateContext) {
      privateMedia.delete(key);
      privateMedia.set(key,updated);
      if (privateMedia.size > 128) privateMedia.delete(privateMedia.keys().next().value);
    } else {
      await chrome.storage.session.set({[key]:updated});
    }
    notify(details.tabId,details.frameId);
  }).catch(() => {}).finally(() => { if (sessions.get(key) === next) sessions.delete(key); });
  sessions.set(key,next);
},{urls:['http://*/*','https://*/*']},['responseHeaders']);
async function clearTab(tabId) {
  if (inPrivateContext) {
    for (const key of privateMedia.keys()) if (key.startsWith(PREFIX + tabId + ':')) privateMedia.delete(key);
    return;
  }
  const data = await chrome.storage.session.get(null);
  const keys = Object.keys(data).filter(k => k.startsWith(PREFIX + tabId + ':'));
  if (keys.length) await chrome.storage.session.remove(keys);
}
chrome.tabs.onRemoved.addListener(tab => { void clearTab(tab); });
chrome.webRequest.onBeforeRequest.addListener(details => {
  if (details.type === 'main_frame') void clearTab(details.tabId);
},{urls:['http://*/*','https://*/*'],types:['main_frame']});
async function native(request) {
  try {
    if (!chrome.runtime.connectNative) return await chrome.runtime.sendNativeMessage(HOST,request);
    return await new Promise((resolve, reject) => {
      const port = chrome.runtime.connectNative(HOST);
      port.onMessage.addListener(response => { resolve(response); port.disconnect(); });
      port.onDisconnect.addListener(() => reject(new Error(chrome.runtime.lastError?.message || 'Biyom köprüsü kapandı.')));
      port.postMessage(request);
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
  if (available.some(item=>item.visible>0)) return {ok:true,message:'İndir düğmesi bu sekmede hazır.'};
  if (available.some(item=>item.videos>0))
    return {ok:false,message:'Video bulunuyor. Oynatıcıyı görünür alana getirin ve tarayıcının video tam ekranından çıkın.'};
  return {ok:false,message:'Bu sekmede video algılanmadı. Oynatmayı başlatıp yeniden deneyin.'};
}

async function ensureVideoOverlay(tabId,frameId) {
  const inspect = () => chrome.tabs.sendMessage(tabId,{type:'AKIS_OVERLAY_STATUS'},{frameId});
  const status = await inspect().catch(() => null);
  if (status) return status;
  await chrome.scripting.executeScript({target:{tabId,frameIds:[frameId]},files:['media.js','content.js']});
  return inspect();
}

function ensureYouTubeOverlay({tabId,frameId = 0,url}) {
  if (tabId < 0 || !AkisMedia.youtubePage(url)) return;
  void ensureVideoOverlay(tabId,frameId).catch(() => {});
}
const youtubeNavigation = {url:[{hostSuffix:'youtube.com'},{hostSuffix:'youtube-nocookie.com'},{hostEquals:'youtu.be'}]};
chrome.webNavigation.onCompleted?.addListener(ensureYouTubeOverlay,youtubeNavigation);
chrome.webNavigation.onHistoryStateUpdated?.addListener(ensureYouTubeOverlay,youtubeNavigation);
chrome.runtime.onInstalled?.addListener(() => {
  void chrome.tabs.query({url:['*://*.youtube.com/*','*://*.youtube-nocookie.com/*']})
    .then(tabs => tabs.forEach(tab => ensureYouTubeOverlay({tabId:tab.id,url:tab.url}))).catch(() => {});
});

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
    if (message?.type === 'AKIS_BROWSER_FILES' && popup)
      return {ok:true,items:await listBrowserDownloads(),lastHandoff:await lastBrowserHandoff()};
    if (message?.type === 'AKIS_BROWSER_FILE' && popup)
      return handoffBrowserDownload(message.id,false);
    if (message?.type === 'AKIS_TAB_SOURCES' && popup && Number.isInteger(message.tabId)) {
      const entries = inPrivateContext ? [...privateMedia] : Object.entries(await chrome.storage.session.get(null));
      const all = entries.filter(([k]) => k.startsWith(PREFIX+message.tabId+':')).flatMap(([,v])=>v);
      return {ok:true,candidates:[...new Map(all.filter(v=>!v.stream&&Date.now()-v.time<30*60*1000).map(v=>[v.url,v])).values()]};
    }
    if (message?.type === 'AKIS_YOUTUBE_FORMATS' && hasFrame) {
      const url=await validatedYoutubePage(message.url,sender);
      if (!url) return {ok:false,message:'Açık YouTube videosu değişmiş olabilir. Biyom listesini kapatıp yeniden açın.'};
      return native({action:'inspect-youtube',url});
    }
    if (['AKIS_STREAM_FORMATS','AKIS_STREAM_DOWNLOAD','AKIS_YOUTUBE_DOWNLOAD'].includes(message?.type) && hasFrame) {
      const stream=message.type.startsWith('AKIS_STREAM');
      const source=stream ? (await stored(sender.tab.id,sender.frameId,sender.documentId)).find(media=>media.stream && media.url===message.url) : null;
      const url=stream ? source?.url : await validatedYoutubePage(message.url,sender);
      if (!url) return {ok:false,message:'Kaynak bu video çerçevesinde bulunamadı. Biyom listesini yeniden açın.'};
      if (message.type==='AKIS_STREAM_FORMATS') return native({action:'inspect-stream',url,mime:source.mime});
      const height = message.height;
      const audioBitrate = message.audioBitrate ?? 0;
      const valid = message.container === 'mp3'
        ? height === 0 && [320,256].includes(audioBitrate)
        : audioBitrate === 0 && Number.isInteger(height) && height >= 1 && height <= 8640 && ['mp4','mkv'].includes(message.container);
      if (!valid)
        return {ok:false,message:'Kalite seçimi geçersiz.'};
      const videoId=message.videoId??'', audioId=message.audioId??'';
      const track=/^[A-Za-z0-9][A-Za-z0-9_.:-]{0,79}$/;
      if (typeof videoId!=='string' || typeof audioId!=='string' ||
          (videoId && !track.test(videoId)) || (audioId && (!videoId || audioId===videoId || !track.test(audioId))) ||
          (audioBitrate && (videoId || stream)) || (stream && !videoId))
        return {ok:false,message:'Medya parçası seçimi geçersiz.'};
      return native({action:stream?'download-stream':'download-youtube',url,title:String(message.title||'video').slice(0,512),
        requestId:crypto.randomUUID(),height,container:message.container,audioBitrate,videoId,audioId,
        ...(stream ? {mime:source.mime,sourcePage:sender.url} : {})});
    }
    if (message?.type === 'AKIS_RESOLVE' && hasFrame) {
      const sources = await stored(sender.tab.id,sender.frameId,sender.documentId);
      return {ok:true,...AkisMedia.resolve(message.url,message.mime,sources)};
    }
    if (message?.type === 'AKIS_DOWNLOAD') {
      const media = AkisMedia.describe(message.url,message.mime);
      if (!media) return {ok:false,message:'Bu bağlantıda doğrudan video dosyası bulunamadı.'};
      // A page can suggest a media URL, but never headers, paths or executable arguments.
      const key = (sender.tab?.id ?? 'popup') + ':' + media.url;
      if (pending.has(key)) return {ok:false,message:'Bu video zaten aktarılıyor.'};
      pending.add(key);
      try {
        return await native({action:'download',url:media.url,mime:media.mime,title:String(message.title || media.name).slice(0,512),requestId:crypto.randomUUID()});
      } finally { pending.delete(key); }
    }
    return {ok:false,message:'Bilinmeyen istek.'};
  };
  action().then(reply).catch(() => reply({ok:false,message:'Video bilgisi alınamadı. Sayfayı yenileyip yeniden deneyin.'}));
  return true;
});
importScripts('files.js');




