const status = document.getElementById('status');
document.getElementById('check').addEventListener('click',async event => {
  event.target.disabled = true;
  try { const result = await chrome.runtime.sendMessage({type:'AKIS_PING'}); status.textContent=result.message; }
  catch { status.textContent='Eklenti bağlantısı kesildi. Sayfayı yenileyin.'; }
  finally { event.target.disabled=false; }
});
(async () => {
  const [tab] = await chrome.tabs.query({active:true,currentWindow:true});
  if (!tab?.id) return;
  if(AkisMedia.youtubePage(tab.url)){
    document.getElementById('sources').textContent='YouTube video ve MP3 seçenekleri için oynatıcının üstündeki İndir düğmesini kullanın.';
    return;
  }
  const result = await chrome.runtime.sendMessage({type:'AKIS_TAB_SOURCES',tabId:tab.id});
  if (!result.candidates?.length) { document.getElementById('sources').textContent='Henüz dosya görülmedi. Videoyu oynatıp bu pencereyi yeniden açın.'; return; }
  for (const media of result.candidates) {
    const button = document.createElement('button'); button.textContent=media.name+' · '+media.mime.replace('video/','');
    button.title=new URL(media.url).host;
    button.addEventListener('click',async () => {
      button.disabled=true; status.textContent="Biyom'a gönderiliyor…";
      try {
        const reply = await chrome.runtime.sendMessage({type:'AKIS_DOWNLOAD',url:media.url,mime:media.mime,title:media.name});
        status.textContent=reply.message;
      } catch { status.textContent='Aktarım başarısız. Bağlantıyı denetleyin.'; }
      finally { button.disabled=false; }
    });
    document.getElementById('sources').append(button);
  }
})();

(async () => {
  const list = document.getElementById('file-list');
  try {
    const reply = await chrome.runtime.sendMessage({type:'AKIS_BROWSER_FILES'});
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
        try { status.textContent = (await chrome.runtime.sendMessage({type:'AKIS_BROWSER_FILE',id:item.id})).message; }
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
  } catch { status.textContent = 'İndir düğmesi yenilenemedi. Video sekmesini yeniden yükleyin.'; }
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
