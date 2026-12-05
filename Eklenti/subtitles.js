/* A browser response is only a candidate until it matches a showing track in its document. */
const subtitleLimit = 4 * 1024 * 1024;
const subtitleMemory = new Map();
const subtitleMime = {'text/vtt':'vtt','application/x-subrip':'srt','text/srt':'srt','application/ttml+xml':'ttml'};

function subtitleKey(tabId,frameId,documentId) {
  return keyFor(tabId,frameId,documentId)+':text';
}

async function observedSubtitles(tabId,frameId,documentId) {
  const key=subtitleKey(tabId,frameId,documentId);
  const saved=await memoryOnlyForTab(tabId) ? subtitleMemory.get(key) : (await chrome.storage.session.get(key))[key];
  return (saved || []).filter(entry=>Date.now()-entry.time<=30*60*1000);
}

async function rememberSubtitle(details) {
  if (details.tabId<0 || details.method!=='GET' || details.statusCode!==200 || !activeDocument(details)) return;
  const address=httpFileUrl(details.url);
  if (!address || address.href.length>4096) return;
  const headers=new Map((details.responseHeaders || []).map(header=>[header.name.toLowerCase(),header.value || '']));
  if (headers.has('content-range')) return;
  const mime=(headers.get('content-type') || '').split(';')[0].trim().toLowerCase();
  const suffix=/\.(vtt|srt|ttml|dfxp)$/i.exec(address.pathname)?.[1]?.toLowerCase();
  const format=subtitleMime[mime] || (['','text/plain','application/octet-stream'].includes(mime) ?
    (suffix==='dfxp'?'ttml':suffix) : null);
  if (!format) return;
  const size=/^(?:\d+)$/.test(headers.get('content-length') || '') &&
    ['', 'identity'].includes((headers.get('content-encoding') || '').toLowerCase()) ? Number(headers.get('content-length')) : null;
  if (size!==null && (!size || size>subtitleLimit)) return;
  const key=subtitleKey(details.tabId,details.frameId,details.documentId);
  const previous=sessions.get(key) || Promise.resolve();
  const writing=previous.then(async()=>{
    const values=await observedSubtitles(details.tabId,details.frameId,details.documentId);
    if (!sessions.has(key)) return;
    const entry={url:address.href, format, size:size || 0, labelLanguage:headers.get('content-language') || '',
      time:Date.now()};
    const updated=[...values.filter(value=>value.url!==entry.url),entry].slice(-20);
    if (await memoryOnlyForTab(details.tabId,details.incognito)) {
      subtitleMemory.delete(key);subtitleMemory.set(key,updated);
      if (subtitleMemory.size>128) subtitleMemory.delete(subtitleMemory.keys().next().value);
    } else await chrome.storage.session.set({[key]:updated});
    notify(details.tabId,details.frameId);
  }).finally(()=>{if(sessions.get(key)===writing)sessions.delete(key);});
  sessions.set(key,writing);
  await writing;
}

chrome.webRequest.onCompleted?.addListener(details=>{void rememberSubtitle(details).catch(()=>{});},
  {urls:mediaUrls},['responseHeaders']);

function matchesSubtitleLanguage(entry, language) {
  if (!/^[a-z]{2,3}(?:[-_][a-z0-9]{2,8})*$/i.test(language)) return false;
  const wanted=language.toLowerCase().replaceAll('_','-');
  const equal=value=>value.toLowerCase().replaceAll('_','-')===wanted;
  const url=new URL(entry.url);
  if (entry.labelLanguage.split(',').some(value=>equal(value.trim()))) return true;
  for (const key of ['lang','language','locale','srclang'])
    if (url.searchParams.has(key) && equal(url.searchParams.get(key))) return true;
  return new RegExp('(?:^|[/_.])'+wanted.replaceAll('-','[-_]')+'(?=[/_.]|$)','i').test(url.pathname);
}

async function subtitleCards(tabId, frameId, documentId, sourceUrl, players) {
  const observed=await observedSubtitles(tabId,frameId,documentId);
  if (!observed.length) return [];
  if (!players) {
    const reply=await chrome.tabs.sendMessage(tabId,{type:'AKIS_PLAYER_SOURCES'},documentId?{documentId}:{frameId}).catch(()=>null);
    players=Array.isArray(reply?.items)?reply.items:[];
  }
  const result=new Map();
  for (const item of players.filter(player=>!sourceUrl || player.url===sourceUrl)) {
    if (!Array.isArray(item.activeSubtitles)) continue;
    for (const track of item.activeSubtitles.slice(0,8)) {
      const direct=httpFileUrl(track.url);
      let entry=direct ? observed.find(candidate=>candidate.url===direct.href) : null;
      if (!direct && players.length===1 && item.activeSubtitles.length===1) {
        const candidates=observed.filter(candidate=>!/(?:^|[/_.-])(?:seg(?:ment)?|chunk|frag(?:ment)?|part)[_-]?\d/i.test(new URL(candidate.url).pathname));
        const recent=candidates.filter(candidate=>Number.isFinite(track.started) && Math.abs(candidate.time-track.started)<=15000);
        const languageMatches=recent.filter(candidate=>matchesSubtitleLanguage(candidate,track.language || ''));
        const matches=languageMatches.length>0 ? languageMatches : recent.filter(candidate=>!candidate.labelLanguage &&
          Math.abs(candidate.time-track.started)<=6000);
        if (matches.length===1) entry=matches[0];
      }
      if (!entry) continue;
      const hash=await crypto.subtle.digest('SHA-256',new TextEncoder().encode(entry.url+'\n'+item.url));
      const subtitleId=Array.from(new Uint8Array(hash),byte=>byte.toString(16).padStart(2,'0')).join('');
      result.set(subtitleId,{subtitleId,videoUrl:item.url,tabId,frameId,documentId,
        language:String(track.language || '').slice(0,32),label:String(track.label || track.language || 'Altyazı').slice(0,64),entry});
    }
  }
  return [...result.values()];
}
