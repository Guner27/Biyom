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
  chrome.contextMenus?.removeAll(() => {
    for (const [id, item] of Object.entries(fileMenu))
      chrome.contextMenus.create({id, title:item.title, contexts:[item.image ? 'image' : 'link'],
        targetUrlPatterns:['http://*/*','https://*/*'], documentUrlPatterns:['http://*/*','https://*/*']});
  });
}
chrome.runtime.onInstalled?.addListener(installFileMenus);
chrome.runtime.onStartup?.addListener(installFileMenus);

chrome.contextMenus?.onClicked.addListener((info, tab) => {
  if (!Object.hasOwn(fileMenu, info.menuItemId)) return;
  const command = fileMenu[info.menuItemId];
  if (command.image ? info.mediaType !== 'image' : tab?.incognito) return;
  const target = httpFileUrl(command.image ? info.srcUrl : info.linkUrl);
  const page = httpFileUrl(info.frameUrl || info.pageUrl);
  if (!target || !page) return;
  if (command.signedIn && (target.protocol !== 'https:' || target.origin !== page.origin)) {
    badge('Oturumla aktarım aynı HTTPS sitesi için kullanılabilir.', tab);
    return;
  }
  // Request the optional permission directly in the user gesture.
  const permitted = command.signedIn ? chrome.permissions.request({permissions:['cookies']}) : Promise.resolve(true);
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
    const request = fileRequest(command.action, target, tab?.incognito ? null : page, '', cookie);
    if (command.image) request.mime = 'image/*';
    const response = await native(request);
    badge(response.message, tab);
  })().catch(() => badge('Biyom aktarımı başlatılamadı.', tab));
});

async function rememberAttachment(details) {
  const target = httpFileUrl(details.url);
  if (!target) return;
  const key = attachmentKey + target.href;
  const header = details.responseHeaders?.find(item=>item.name.toLowerCase()==='content-disposition')?.value || '';
  const mime = details.responseHeaders?.find(item=>item.name.toLowerCase()==='content-type')?.value?.split(';')[0]?.trim().toLowerCase() || '';
  if (details.method !== 'GET') {
    observedFiles.delete(key);
    if (!inPrivateContext) await chrome.storage.session.remove(key);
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
  if (inPrivateContext) return;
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

function isCurrentDownloadContext(item) {
  if (!item) return false;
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

async function handoffBrowserDownload(id, automatic, suggestedName = '') {
  if (!Number.isInteger(id) || handoffs.has(id)) return {ok:false,message:'Bu indirme zaten işleniyor.'};
  handoffs.add(id);
  let paused = false;
  try {
    if (automatic && offeredDownloads.has(id)) return {ok:false,quiet:true};
    if (automatic && (await chrome.storage.local.get('takeoverFiles')).takeoverFiles === false)
      return {ok:false,message:'Otomatik aktarım kapalı.'};
    let [item] = await chrome.downloads.search({id});
    if (!isCurrentDownloadContext(item)) return {ok:false,quiet:true,message:'Bu tarayıcı indirmesi aktarılamıyor.'};
    if (item.danger !== 'safe')
      return {ok:false,message:'Tarayıcının güvenlik denetimi devam ediyor veya dosya uyarı aldı.'};
    const target = downloadTarget(item);
    if (!target) return {ok:false,message:'Bu tarayıcı indirmesi Biyom’a aktarılamıyor.'};
    let page = httpFileUrl(item.referrer);
    const key = attachmentKey + target.href;
    let observed;
    for (let attempt=0;attempt<(automatic?4:1);attempt++) {
      observed = observedFiles.get(key);
      if (!observed && !inPrivateContext) observed = (await chrome.storage.session.get(key))[key];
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
          !isCurrentDownloadContext(item))
        return {ok:false,message:'Tarayıcı indirmesi artık otomatik aktarım için beklemiyor.'};
    }
    if (verifiedGet) {
      observedFiles.delete(key);
      if (!inPrivateContext) await chrome.storage.session.remove(key);
      page ||= httpFileUrl(observed.page);
    }
    if (verifiedGet && item.state === 'in_progress' && !item.paused) {
      try { await chrome.downloads.pause(id); paused = true; } catch { /* A fast download may already have completed. */ }
    }
    if (automatic && !paused) {
      const [latest] = await chrome.downloads.search({id});
      if (downloadTarget(latest)?.href !== target.href || latest.state !== 'in_progress' ||
          !isCurrentDownloadContext(latest))
        return {ok:false,message:'Dosya Biyom devralmadan önce tarayıcıda tamamlandı.'};
    }
    if (automatic) {
      if (offeredDownloads.size >= 256) offeredDownloads.delete(offeredDownloads.values().next().value);
      offeredDownloads.add(id);
    }
    const response = await native(fileRequest('offer-file',target,inPrivateContext ? null : page,item.filename || suggestedName));
    if (response.ok && verifiedGet) {
      // A completed browser file stays on disk. Only the original pending transfer is cancelled.
      const [latest] = await chrome.downloads.search({id});
      if (latest?.state === 'in_progress' && latest.danger === 'safe' && isCurrentDownloadContext(latest)) {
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
      if (inPrivateContext) {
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

async function lastBrowserHandoff() {
  const saved = inPrivateContext ? privateFileHandoff : (await chrome.storage.session.get(lastFileHandoff))[lastFileHandoff];
  return saved && Date.now()-saved.time<=600000 ? saved.message : '';
}

async function listBrowserDownloads() {
  const items = await chrome.downloads.search({limit:20,orderBy:['-startTime']});
  return items.filter(item=>isCurrentDownloadContext(item) && downloadTarget(item)).slice(0,8).map(item=>({
    id:item.id, name:item.filename?.split(/[\\/]/).at(-1) || httpFileUrl(item.finalUrl || item.url)?.hostname,
    complete:item.state === 'complete'
  }));
}

async function offerPageFiles(tabId) {
  const tab = await chrome.tabs.get(tabId);
  const page = httpFileUrl(tab?.url);
  if (!page || tab.incognito) return {ok:false,message:'Bu sekmeden dosya aktarılamıyor.'};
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
  return native({action:'offer-batch',links,sourcePage:page.href,requestId:crypto.randomUUID()});
}

