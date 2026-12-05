/* Automatic handoff requires a safe browser download and an observed HTTP GET response. */
const fileMenu = Object.freeze({
  'akis-image': {title:'Görseli Biyom ile indir…', image:true, action:'offer-file'},
  'akis-file': {title:'Biyom ile indir…', signedIn:false, action:'offer-file'},
  'akis-file-session': {title:'Tarayıcı oturumuyla Biyom’a gönder…', signedIn:true, action:'offer-file'},
  'akis-refresh': {title:'Biyom’a yenileme bağlantısı gönder', signedIn:false, action:'refresh-file'},
  'akis-refresh-session': {title:'Oturumla yenileme bağlantısı gönder', signedIn:true, action:'refresh-file'}
});
const attachmentKey = 'akis-attachment:';
const handoffs = new Set();
const observedFiles = new Map();
const automaticHandoffs = new Map();
const offeredDownloads = new Set();
const downloadPrivacy = new Map();
const lastFileHandoff = 'biyom-last-file-handoff';
let privateFileHandoff;

function httpFileUrl(value) {
  try {
    const url = new URL(value);
    if (!['https:', 'http:'].includes(url.protocol) || url.username || url.password || url.href.length > 8192) return null;
    url.hash = '';
    return url;
  } catch { return null; }
}

function fileRequest(action, url, page, name = '', cookie = '') {
  return {action, url:url.href, fileName:String(name).split(/[\\/]/).at(-1).slice(0,512),
    sourcePage:page?.href || '', cookie, requestId:crypto.randomUUID()};
}

function badge(message, tab) {
  if (!chrome.action) return;
  const title = {title:message};
  if (Number.isInteger(tab?.id)) title.tabId = tab.id;
  chrome.action.setTitle(title).catch(() => {});
}

function installFileMenus() {
  const createMenus = () => {
    const pages = ['http://*/*','https://*/*'];
    for (const [id, item] of Object.entries(fileMenu)) {
      const menu = {id, title:item.title, contexts:[item.image ? 'image' : 'link'], documentUrlPatterns:pages};
      if (!item.image) menu.targetUrlPatterns = pages;
      chrome.contextMenus.create(menu);
    }
  };
  if (chrome.runtime.getURL('').startsWith('moz-extension:')) {
    void chrome.contextMenus.removeAll().then(createMenus).catch(() => {});
  } else chrome.contextMenus?.removeAll(createMenus);
}
chrome.runtime.onInstalled?.addListener(installFileMenus);
chrome.runtime.onStartup?.addListener(installFileMenus);

const browserImageMaxBytes = 16 * 1024 * 1024;
const browserImageChunkBytes = 32 * 1024;

// This function also runs in the clicked frame's isolated world.
async function readBrowserImage(url, maxBytes, chunkBytes) {
  const imageType = /^image\/[a-z0-9+._-]{1,122}$/;
  const response = await fetch(url, {signal:AbortSignal.timeout(15000)});
  if (!response.ok) return {error:'Tarayıcıdaki görsel okunamadı.'};
  const blob = await response.blob();
  if (blob.size > maxBytes) return {error:'Bu görsel 16 MiB aktarım sınırını aşıyor.'};
  if (blob.size === 0) return {error:'Tarayıcıdaki görsel boş.'};
  let mime = blob.type.split(';')[0].trim().toLowerCase();
  if (!imageType.test(mime)) {
    // Blob producers sometimes omit the media type entirely.
    const prefix = new Uint8Array(await blob.slice(0, 128).arrayBuffer());
    const text = new TextDecoder().decode(prefix);
    const match = (...signature) => signature.every((byte,index) => prefix[index] === byte);
    if (match(0x89,0x50,0x4e,0x47,0x0d,0x0a,0x1a,0x0a)) mime = 'image/png';
    else if (match(0xff,0xd8,0xff)) mime = 'image/jpeg';
    else if (/^GIF8[79]a/.test(text)) mime = 'image/gif';
    else if (/^RIFF....WEBP/s.test(text)) mime = 'image/webp';
    else if (/^....ftyp(?:avif|avis)/s.test(text)) mime = 'image/avif';
    else if (text.startsWith('BM')) mime = 'image/bmp';
    else if (match(0,0,1,0)) mime = 'image/x-icon';
    else if (match(0x49,0x49,0x2a,0) || match(0x4d,0x4d,0,0x2a)) mime = 'image/tiff';
    else if (/^\s*(?:<\?xml[^>]*>\s*)?<svg[\s>]/i.test(text)) mime = 'image/svg+xml';
    else return {error:'Tarayıcıdaki görselin biçimi belirlenemedi.'};
  }
  const chunks = [];
  for (let offset = 0; offset < blob.size; offset += chunkBytes) {
    const bytes = new Uint8Array(await blob.slice(offset, offset + chunkBytes).arrayBuffer());
    chunks.push(btoa(String.fromCharCode(...bytes)));
  }
  return {mime,length:blob.size,chunks};
}

async function offerBrowserImage(info, tab) {
  const url = info.srcUrl;
  const scheme = url.startsWith('blob:') ? 'blob:' : 'data:';
  let image;
  try {
    if (scheme === 'blob:') {
      if (!Number.isInteger(tab?.id) || url.length > 8192) return;
      const frameId = info.frameId ?? 0;
      const results = await chrome.scripting.executeScript({target:{tabId:tab.id,frameIds:[frameId]},
        func:readBrowserImage,args:[url,browserImageMaxBytes,browserImageChunkBytes]});
      image = results.find(result => result.frameId === frameId)?.result;
    } else if (url.length <= browserImageMaxBytes * 3 + 8192) {
      image = await readBrowserImage(url,browserImageMaxBytes,browserImageChunkBytes);
    } else {
      badge('Bu görsel 16 MiB aktarım sınırını aşıyor.', tab);
      return;
    }
  } catch { /* A blob can expire when a page removes it or navigates. */ }
  if (!image || image.error) {
    badge(image?.error || 'Tarayıcıdaki görsel okunamadı. Görseli yeniden açıp deneyin.', tab);
    return;
  }
  if (!/^image\/[a-z0-9+._-]{1,122}$/.test(image.mime) || !Number.isInteger(image.length) ||
      image.length < 1 || image.length > browserImageMaxBytes || !Array.isArray(image.chunks) ||
      image.chunks.length !== Math.ceil(image.length / browserImageChunkBytes) ||
      !image.chunks.every((chunk, index) => typeof chunk === 'string' &&
        chunk.length === Math.ceil(Math.min(browserImageChunkBytes, image.length - index * browserImageChunkBytes) / 3) * 4)) {
    badge('Tarayıcıdaki görsel eksik aktarıldı.', tab);
    return;
  }
  const response = await native({action:'offer-image',url:scheme,mime:image.mime,imageLength:image.length,
    requestId:crypto.randomUUID()},image.chunks);
  badge(response.message, tab);
}

chrome.contextMenus?.onClicked.addListener((info, tab) => {
  if (!Object.hasOwn(fileMenu, info.menuItemId)) return;
  const command = fileMenu[info.menuItemId];
  if (command.image ? info.mediaType !== 'image' : tab?.incognito && !sharedPrivateContext) return;
  const page = httpFileUrl(info.frameUrl) || httpFileUrl(info.pageUrl);
  if (command.image && page && /^(?:blob|data):/i.test(info.srcUrl || '')) {
    void offerBrowserImage(info, tab).catch(() => badge('Biyom görsel aktarımı başlatılamadı.', tab));
    return;
  }
  const target = httpFileUrl(command.image ? info.srcUrl : info.linkUrl);
  if (!target || !page) return;
  if (command.signedIn && (target.protocol !== 'https:' || target.origin !== page.origin)) {
    badge('Oturumla aktarım aynı HTTPS sitesi için kullanılabilir.', tab);
    return;
  }
  // Request the optional permission directly in the user gesture.
  const sessionPermissions = {permissions:['cookies']};
  if (sharedPrivateContext) sessionPermissions.data_collection = ['authenticationInfo'];
  const permitted = command.signedIn ? chrome.permissions.request(sessionPermissions) : Promise.resolve(true);
  void (async () => {
    if (!await permitted) { badge('Tarayıcı oturum izni verilmedi.', tab); return; }
    let cookie = '';
    if (command.signedIn) {
      const stores = await chrome.cookies.getAllCookieStores();
      const store = stores.find(item => item.tabIds.includes(tab.id));
      if (!store) { badge('Bu sekmenin tarayıcı oturumu bulunamadı.', tab); return; }
      const cookies = await chrome.cookies.getAll({url:target.href, storeId:store.id});
      cookie = cookies.filter(item => !item.partitionKey &&
        /^[!#$%&'*+\-.^_\x60|~0-9A-Za-z]+$/.test(item.name) &&
        /^[\x21-\x3a\x3c-\x7e]*$/.test(item.value))
        .map(item => item.name + '=' + item.value).join('; ');
      if (!cookie || cookie.length > 8192) {
        badge('Bu dosya için aktarılabilir bir tarayıcı oturumu bulunamadı.', tab);
        return;
      }
    }
    const request = fileRequest(command.action, target, tab?.incognito && !command.signedIn ? null : page, '', cookie);
    if (command.image) request.mime = 'image/*';
    const response = await native(request);
    badge(response.message, tab);
  })().catch(() => badge('Biyom aktarımı başlatılamadı.', tab));
});

async function rememberAttachment(details) {
  const target = httpFileUrl(details.url);
  if (!target) return;
  const privacy=await tabPrivacy(details.tabId,details.incognito ??
    (details.cookieStoreId === 'firefox-private' ? true : undefined));
  if (privacy===undefined) return;
  const key = observedFileKey(target,privacy);
  const header = details.responseHeaders?.find(item=>item.name.toLowerCase()==='content-disposition')?.value || '';
  const mime = details.responseHeaders?.find(item=>item.name.toLowerCase()==='content-type')?.value?.split(';')[0]?.trim().toLowerCase() || '';
  if (details.method !== 'GET') {
    observedFiles.delete(key);
    if (!privacy) await chrome.storage.session.remove(key);
    return;
  }
  const pageResponse = ['text/html','application/xhtml+xml'].includes(mime);
  const isFile = /^\s*attachment(?:\s*;|\s*$)/i.test(header) ||
    (details.type !== 'media' && !pageResponse && (AkisMedia.isFilePath(target.pathname) ||
      /^(?:application\/[^/]+|audio\/[^/]+|video\/[^/]+|image\/[^/]+)$/.test(mime) ||
      ['main_frame','sub_frame','other'].includes(details.type)));
  if (!isFile || ![200,206].includes(details.statusCode)) return;
  // A browser download can have no tab or close its temporary tab before onCreated.
  const initiatedBy = httpFileUrl(details.initiator);
  const observation = {time:Date.now(),page:initiatedBy?.href || ''};
  if (observedFiles.size >= 256) observedFiles.delete(observedFiles.keys().next().value);
  observedFiles.set(key,observation);
  if (privacy) return;
  const all = await chrome.storage.session.get(null);
  const keys = Object.keys(all).filter(name => name.startsWith(attachmentKey));
  const aged = keys.filter(name => Date.now()-all[name].time>120000);
  const excess = keys.filter(name => !aged.includes(name)).sort((a,b)=>all[b].time-all[a].time).slice(255);
  aged.push(...excess);
  if (aged.length) await chrome.storage.session.remove(aged);
  if (observedFiles.get(key) === observation) await chrome.storage.session.set({[key]:observation});
}
chrome.webRequest.onHeadersReceived.addListener(details => { void rememberAttachment(details).catch(() => {}); },
  {urls:['http://*/*','https://*/*']}, ['responseHeaders']);

function rememberDownloadPrivacy(item) {
  if (!Number.isInteger(item.id) || typeof item.incognito !== 'boolean') return;
  const incognito = item.incognito || downloadPrivacy.get(item.id) === true;
  downloadPrivacy.delete(item.id);
  downloadPrivacy.set(item.id,incognito);
  if (downloadPrivacy.size > 256) downloadPrivacy.delete(downloadPrivacy.keys().next().value);
}

function observedFileKey(target,privacy) {
  return (sharedPrivateContext && privacy ? 'private:' : '') + attachmentKey + target.href;
}

function isPrivateDownload(item) {
  return downloadPrivacy.get(item.id) ?? item.incognito ?? false;
}

function isCurrentDownloadContext(item, expectedPrivacy = inPrivateContext) {
  if (!item) return false;
  if (sharedPrivateContext) return expectedPrivacy!==null && isPrivateDownload(item)===expectedPrivacy;
  const eventPrivacy = downloadPrivacy.get(item.id);
  // A private worker can also see regular items through search(). Opera's
  // search() flag is unreliable, so require a private download event here.
  if (inPrivateContext) return eventPrivacy === true;
  return !(eventPrivacy ?? item.incognito);
}

function downloadTarget(item) {
  return item && item.danger === 'safe' && item.state !== 'interrupted' &&
    httpFileUrl(item.finalUrl || item.url);
}

async function handoffBrowserDownload(id, automatic, suggestedName = '', expectedPrivacy) {
  if (!Number.isInteger(id) || handoffs.has(id)) return {ok:false,message:'Bu indirme zaten işleniyor.'};
  handoffs.add(id);
  let paused = false;
  try {
    if (automatic && offeredDownloads.has(id)) return {ok:false,quiet:true};
    if (automatic && (await chrome.storage.local.get('takeoverFiles')).takeoverFiles === false)
      return {ok:false,message:'Otomatik aktarım kapalı.'};
    let [item] = await chrome.downloads.search({id});
    if (sharedPrivateContext && automatic && item) rememberDownloadPrivacy(item);
    const privacy = sharedPrivateContext && automatic && item ? isPrivateDownload(item) : expectedPrivacy ?? inPrivateContext;
    if (!isCurrentDownloadContext(item,privacy)) return {ok:false,quiet:true,message:'Bu tarayıcı indirmesi aktarılamıyor.'};
    if (item.danger !== 'safe')
      return {ok:false,message:'Tarayıcının güvenlik denetimi devam ediyor veya dosya uyarı aldı.'};
    const target = downloadTarget(item);
    if (!target) return {ok:false,message:'Bu tarayıcı indirmesi Biyom’a aktarılamıyor.'};
    let page = httpFileUrl(item.referrer);
    const key = observedFileKey(target,privacy);
    let observed;
    for (let attempt=0;attempt<(automatic?4:1);attempt++) {
      observed = observedFiles.get(key);
      if (!observed && !privacy) observed = (await chrome.storage.session.get(key))[key];
      if (observed) break;
      if (automatic && attempt<3) await new Promise(resolve=>setTimeout(resolve,75));
    }
    const verifiedGet = observed && Date.now()-observed.time <= 120000 &&
      (!page || !observed.page || httpFileUrl(observed.page)?.origin === page.origin);
    if (automatic && !verifiedGet)
      return {ok:false,message:'Bu dosya için tarayıcıda doğrulanmış HTTP GET isteği bulunamadı.'};
    if (automatic) {
      [item] = await chrome.downloads.search({id});
      if (downloadTarget(item)?.href !== target.href || item.state !== 'in_progress' || item.paused ||
          !isCurrentDownloadContext(item,privacy))
        return {ok:false,message:'Tarayıcı indirmesi artık otomatik aktarım için beklemiyor.'};
    }
    if (verifiedGet) {
      observedFiles.delete(key);
      if (!privacy) await chrome.storage.session.remove(key);
      page ||= httpFileUrl(observed.page);
    }
    if (verifiedGet && item.state === 'in_progress' && !item.paused) {
      try { await chrome.downloads.pause(id); paused = true; } catch { /* A fast download may already have completed. */ }
    }
    if (automatic && !paused) {
      const [latest] = await chrome.downloads.search({id});
      if (downloadTarget(latest)?.href !== target.href || latest.state !== 'in_progress' ||
          !isCurrentDownloadContext(latest,privacy))
        return {ok:false,message:'Dosya Biyom devralmadan önce tarayıcıda tamamlandı.'};
    }
    if (automatic) {
      if (offeredDownloads.size >= 256) offeredDownloads.delete(offeredDownloads.values().next().value);
      offeredDownloads.add(id);
    }
    const response = await native(fileRequest('offer-file',target,privacy ? null : page,item.filename || suggestedName));
    if (response.ok && verifiedGet) {
      // A completed browser file stays on disk. Only the original pending transfer is cancelled.
      const [latest] = await chrome.downloads.search({id});
      if (latest?.state === 'in_progress' && latest.danger === 'safe' && isCurrentDownloadContext(latest,privacy)) {
        try { await chrome.downloads.cancel(id); } catch { /* The browser can complete concurrently. */ }
      }
    }
    return response;
  } catch {
    return {ok:false,message:'Tarayıcı dosyası aktarılırken bir hata oluştu.'};
  } finally {
    if (paused) {
      try {
        const [latest] = await chrome.downloads.search({id});
        if (latest?.state === 'in_progress' && latest.paused) await chrome.downloads.resume(id);
      } catch { /* The browser may already have closed the transfer. */ }
    }
    handoffs.delete(id);
  }
}

function automaticHandoff(id, suggestedName = '') {
  if (automaticHandoffs.has(id)) return automaticHandoffs.get(id);
  const request = handoffBrowserDownload(id,true,suggestedName).then(async result => {
    if (result.message && !result.quiet) {
      const status = {message:result.message,time:Date.now()};
      if (inPrivateContext || sharedPrivateContext && downloadPrivacy.get(id) === true) {
        privateFileHandoff = status;
      } else {
        badge(result.message);
        await chrome.storage.session.set({[lastFileHandoff]:status}).catch(() => {});
      }
    }
    return result;
  }).finally(() => automaticHandoffs.delete(id));
  automaticHandoffs.set(id,request);
  return request;
}

chrome.downloads?.onDeterminingFilename?.addListener((item,suggest) => {
  rememberDownloadPrivacy(item);
  if (!isCurrentDownloadContext(item) || !downloadTarget(item)) { suggest(); return; }
  // Let Biyom offer its dialog before the browser asks for the destination.
  void automaticHandoff(item.id,item.filename).finally(() => suggest());
  return true;
});
chrome.downloads?.onCreated.addListener(item => {
  rememberDownloadPrivacy(item);
  void automaticHandoff(item.id,item.filename);
});
chrome.downloads?.onChanged.addListener(change => {
  if (change.filename || change.finalUrl || change.state?.current === 'in_progress' || change.danger?.current === 'safe')
    void automaticHandoff(change.id);
});

if (sharedPrivateContext) chrome.windows?.onRemoved.addListener(() => {
  void chrome.windows.getAll().then(windows => {
    if (windows.some(window => window.incognito)) return;
    privateFileHandoff = undefined;
    for (const key of observedFiles.keys()) if (key.startsWith('private:')) observedFiles.delete(key);
  }).catch(() => {});
});

async function lastBrowserHandoff(privacy = inPrivateContext) {
  if (privacy===null) return '';
  const saved = privacy ? privateFileHandoff : (await chrome.storage.session.get(lastFileHandoff))[lastFileHandoff];
  return saved && Date.now()-saved.time<=600000 ? saved.message : '';
}

async function listBrowserDownloads(privacy = inPrivateContext) {
  const items = await chrome.downloads.search({limit:20,orderBy:['-startTime']});
  return items.filter(item=>isCurrentDownloadContext(item,privacy) && downloadTarget(item)).slice(0,8).map(item=>({
    id:item.id, name:item.filename?.split(/[\\/]/).at(-1) || httpFileUrl(item.finalUrl || item.url)?.hostname,
    complete:item.state === 'complete'
  }));
}

async function offerPageFiles(tabId) {
  const tab = await chrome.tabs.get(tabId);
  const page = httpFileUrl(tab?.url);
  if (!page || tab.incognito && !sharedPrivateContext) return {ok:false,message:'Bu sekmeden dosya aktarılamıyor.'};
  let found;
  try { found = await chrome.tabs.sendMessage(tabId,{type:'AKIS_SCAN_PAGE_FILES'},{frameId:0}); }
  catch { return {ok:false,message:'Bağlantı listesi alınamadı. Sayfayı yenileyip deneyin.'}; }
  if (!Array.isArray(found?.links)) return {ok:false,message:'Bu sayfada aktarılabilir dosya bağlantısı bulunamadı.'};
  const links = [];
  const seen = new Set();
  let wireSize = 0;
  for (const value of found.links) {
    const url = httpFileUrl(value);
    if (!url || seen.has(url.href)) continue;
    const size = new TextEncoder().encode(JSON.stringify(url.href)).length;
    if (wireSize + size > 24000 || links.length === 100) break;
    seen.add(url.href);
    links.push(url.href);
    wireSize += size;
  }
  if (links.length === 0) return {ok:false,message:'Bu sayfada aktarılabilir dosya bağlantısı bulunamadı.'};
  return native({action:'offer-batch',links,sourcePage:tab.incognito ? '' : page.href,requestId:crypto.randomUUID()});
}

