const status = document.getElementById('status');
document.getElementById('check').addEventListener('click',async event => {
  event.target.disabled = true;
  try { const result = await chrome.runtime.sendMessage({type:'AKIS_PING'}); status.textContent=result.message; }
  catch { status.textContent='Eklenti bağlantısı kesildi. Sayfayı yenileyin.'; }
  finally { event.target.disabled=false; }
});
async function sendDownload(message, button) {
  button.disabled = true;
  status.textContent = 'Biyom’a gönderiliyor…';
  try {
    const reply = await chrome.runtime.sendMessage(message);
    status.textContent = reply.message;
  } catch {
    status.textContent = 'Aktarım başarısız. Bağlantıyı denetleyin.';
  } finally { button.disabled = false; }
}

const cardStyle=new CSSStyleSheet();
cardStyle.replaceSync(AkisMediaCards.styles);
document.adoptedStyleSheets=[...document.adoptedStyleSheets,cardStyle];

(async () => {
  const sources=document.getElementById('sources');
  try {
    const [tab]=await chrome.tabs.query({active:true,currentWindow:true});
    if (!Number.isInteger(tab?.id)) return;
    let title=tab.title || 'Video', track, details;
    const cards=AkisMediaCards.createList(sources,{
      showProviderDiagnostic:true,
      send: message=>chrome.runtime.sendMessage(message),
      onMusicInfo: (_url,info)=>{
        details=AkisMedia.musicInfo(track,info);
        if (details.title) title=details.title;
      },
      onDownload: (request,button)=>sendDownload({...request,title,
        ...(details && request.container==='mp3' ? {music:details} : {})},button)
    });
    if (AkisMedia.musicHost(tab.url)) {
      cards.reset('Çalan parça aranıyor…');
      const reply=await chrome.runtime.sendMessage({type:'AKIS_YOUTUBE_MUSIC_CURRENT',tabId:tab.id});
      const music=reply?.music;
      if (!music) { cards.reset('YouTube Music’te bir parça oynat.'); return; }
      track=music;
      details=AkisMedia.musicInfo(track);
      title=details.title || 'Müzik';
      cards.setSources([{youtube:true,music:true,tabId:tab.id,url:music.url}]);
      return;
    }
    const youtube=AkisMedia.youtubePage(tab.url);
    const youtubeSources=youtube ? [{youtube:true,tabId:tab.id,url:youtube}] : [];
    if (youtube) cards.setSources(youtubeSources,'pending');
    else cards.reset('Kaliteler hazırlanıyor…');
    const result=await chrome.runtime.sendMessage({type:'AKIS_TAB_SOURCES',tabId:tab.id}).catch(()=>null);
    if (!result?.ok) {
      if (youtube) cards.setSources(youtubeSources,'failed');
      else cards.reset(result?.message || 'Bu sekmedeki medya listesi okunamadı.');
      return;
    }
    const candidates=(result.candidates||[]).map(source=>({...source,tabId:tab.id}));
    const matched=youtube ? candidates.filter(source=>source.playerMatch)
      .map(source=>({...source,nativeOnly:true})) : candidates;
    cards.setSources([...matched,...youtubeSources,...(result.subtitles || [])]);
  } catch { sources.textContent='Bu sekmedeki medya listesi okunamadı.'; }
})();

(async () => {
  const list = document.getElementById('file-list');
  try {
    const [tab] = await chrome.tabs.query({active:true,currentWindow:true});
    const reply = await chrome.runtime.sendMessage({type:'AKIS_BROWSER_FILES',tabId:tab?.id});
    const last = document.getElementById('file-handoff-status');
    if (reply.lastHandoff) {
      last.textContent = 'Son otomatik aktarım · ' + reply.lastHandoff;
      last.hidden = false;
    }
    if (!reply.items?.length) { list.textContent = 'Aktarılabilir indirme bulunamadı.'; return; }
    for (const item of reply.items) {
      const button = document.createElement('button');
      button.textContent = item.name + (item.complete ? ' · Yeniden indir' : ' · Biyom’a aktar');
      button.addEventListener('click', async () => {
        button.disabled = true;
        status.textContent = 'Dosya seçenekleri Biyom’ta açılıyor…';
        try { status.textContent = (await chrome.runtime.sendMessage({type:'AKIS_BROWSER_FILE',id:item.id,tabId:tab?.id})).message; }
        catch { status.textContent = 'Aktarım tamamlanamadı.'; }
        finally { button.disabled = false; }
      });
      list.append(button);
    }
  } catch { list.textContent = 'İndirme listesi okunamadı.'; }
})();

document.getElementById('refresh-overlay').addEventListener('click', async event => {
  event.target.disabled = true;
  try {
    const [tab] = await chrome.tabs.query({active:true,currentWindow:true});
    const reply = await chrome.runtime.sendMessage({type:'AKIS_REFRESH_OVERLAY',tabId:tab?.id});
    status.textContent = reply.message;
  } catch { status.textContent = 'Video düğmesi denetlenemedi. Video sekmesini yeniden yükleyin.'; }
  finally { event.target.disabled = false; }
});

document.getElementById('page-files').addEventListener('click', async event => {
  event.target.disabled = true;
  status.textContent = 'Sayfa bağlantıları aranıyor…';
  try {
    const [tab] = await chrome.tabs.query({active:true,currentWindow:true});
    if (!Number.isInteger(tab?.id)) { status.textContent = 'Aktif sekme bulunamadı.'; return; }
    status.textContent = (await chrome.runtime.sendMessage({type:'AKIS_OFFER_PAGE_FILES',tabId:tab.id})).message;
  } catch { status.textContent = 'Sayfadaki dosyalar aktarılamadı.'; }
  finally { event.target.disabled = false; }
});
