const fs=require('node:fs'),path=require('node:path'),http=require('node:http'),assert=require('node:assert/strict'),{spawn}=require('node:child_process');
const root=path.resolve(__dirname,'..');
const runFile=require('node:util').promisify(require('node:child_process').execFile);
let extension=path.join(root,'Eklenti');
const recovery=process.argv.includes('--recover-overlay');
if(recovery){
 const directory=fs.mkdtempSync(path.join(root,'work','overlay-recovery-'));
 fs.cpSync(extension,directory,{recursive:true});
 const manifestPath=path.join(directory,'manifest.json');
 const manifest=JSON.parse(fs.readFileSync(manifestPath,'utf8'));
 delete manifest.content_scripts;
 fs.writeFileSync(manifestPath,JSON.stringify(manifest));
 extension=directory;
}
const profile=fs.mkdtempSync(path.join(__dirname,'edge-profile-'));
const opera=process.argv.includes('--opera');
const browserProgram=process.env.AKIS_BROWSER_TEST_EXE || (opera ?
 path.join(process.env.LOCALAPPDATA,'Programs','Opera','opera.exe') : 'C:\\Program Files (x86)\\Microsoft\\Edge\\Application\\msedge.exe');
const nativeFile=process.argv.includes('--native-file');
const privateFile=process.argv.includes('--private-file');
const liveYouTube=process.argv.includes('--live-youtube');
const desktopRoot=path.join(root,'work','biyom-browser-e2e');
const env=nativeFile ? {...process.env,BIYOM_DATA_HOME:path.join(profile,'biyom-state'),
 BIYOM_DOWNLOAD_HOME:path.join(profile,'biyom-files')} : process.env;
const delay=ms=>new Promise(r=>setTimeout(r,ms));
class CDP {
 constructor(ws) { ws.addEventListener('error',e=>console.log('CDP error',e.message)); this.ws=ws;this.seq=0;this.pending=new Map();ws.addEventListener('message',event=>{
  const m=JSON.parse(String(event.data)); if (m.method==='Runtime.exceptionThrown')console.log('BROWSER EXCEPTION',JSON.stringify(m.params));if(m.id&&this.pending.has(m.id)){const p=this.pending.get(m.id);clearTimeout(p.timer);this.pending.delete(m.id);m.error?p.reject(Error(m.error.message)):p.resolve(m.result);}
 });}
 static async open(url){const ws=new WebSocket(url);await new Promise((r,j)=>{ws.addEventListener('open',r,{once:true});ws.addEventListener('error',j,{once:true});});return new CDP(ws);}
 send(method,params={}){return new Promise((resolve,reject)=>{const id=++this.seq;const timer=setTimeout(()=>{this.pending.delete(id);reject(Error('CDP timeout: '+method));},10000);this.pending.set(id,{resolve,reject,timer});this.ws.send(JSON.stringify({id,method,params}));});}
 async eval(expression){const result=await this.send('Runtime.evaluate',{expression,awaitPromise:true,returnByValue:true});if(result.exceptionDetails)throw Error(JSON.stringify(result.exceptionDetails));return result.result.value;}
 close(){this.ws.close();}
}
(async()=>{
 let browser, page, worker, options, popup, child, desktop, server, privateContext;
 const browserName=path.basename(browserProgram);
 try {
  server=http.createServer((req,res)=>{
   if(req.url.startsWith('/sample.webm')||req.url.startsWith('/quality-')){res.writeHead(200,{'Content-Type':'video/webm','Content-Length':128,'ETag':'"demo"'});res.end(Buffer.alloc(128));}
   else if(req.url==='/export-start'){
    res.writeHead(302,{Location:'/export-final'});res.end();
   }
   else if(req.url.split('?')[0]==='/fixture.zip'||req.url==='/export-final'){
    const headers={'Content-Type':'application/octet-stream','Content-Length':32*65536};
    if(req.url==='/export-final') headers['Content-Disposition']='attachment; filename="sonuc.csv"';
    res.writeHead(200,headers);
    if(req.method==='HEAD') return res.end();
    res.write(Buffer.alloc(65536));
    let sent = 1;
    const timer = setInterval(() => {
     if (++sent === 32) { res.end(Buffer.alloc(65536)); clearInterval(timer); }
     else res.write(Buffer.alloc(65536));
    }, 100);
    res.once('close',()=>clearInterval(timer));
   }
   else if(req.url==='/frame'){res.writeHead(200,{'Content-Type':'text/html; charset=utf-8'});res.end('<video controls style="width:500px;height:270px" src="/sample.webm"></video>');}
   else {res.writeHead(200,{'Content-Type':'text/html; charset=utf-8'});res.end(fs.readFileSync(path.join(__dirname,'demo.html'),'utf8').replace('/sample.mp4','/sample.webm'));}
  });
  await new Promise(r=>server.listen(0,'127.0.0.1',r));
  const base='http://127.0.0.1:'+server.address().port;
  child=spawn(browserProgram,['--headless=new','--no-first-run','--no-default-browser-check','--disable-gpu','--remote-debugging-port=0','--user-data-dir='+profile,'--disable-extensions-except='+extension,'--load-extension='+extension,'about:blank'],{windowsHide:true,stdio:'ignore',env});
  child.on('error',error=>console.error(browserName+': '+error.message));
  const active=path.join(profile,'DevToolsActivePort');
  for(let n=0;n<100&&!fs.existsSync(active);n++)await delay(100);
  if(!fs.existsSync(active))throw Error('Test tarayıcısı açılamadı.');
  const [port,browserPath]=fs.readFileSync(active,'utf8').trim().split(/\r?\n/);
  browser=await CDP.open('ws://127.0.0.1:'+port+browserPath);
  const targets=async()=>(await browser.send('Target.getTargets')).targetInfos.map(t=>({...t,webSocketDebuggerUrl:'ws://127.0.0.1:'+port+'/devtools/page/'+t.targetId}));
  let list=await targets(), wt=list.find(t=>t.type==='service_worker'&&t.url.includes('background.js'));
  if(!wt){
   const id=require('node:crypto').createHash('sha256').update(Buffer.from(JSON.parse(fs.readFileSync(path.join(extension,'manifest.json'),'utf8')).key,'base64')).digest().subarray(0,16);
   const extensionId=[...id].map(b=>String.fromCharCode(97+(b>>4),97+(b&15))).join('');
   await browser.send('Target.createTarget',{url:'chrome-extension://'+extensionId+'/popup.html'});
   await delay(1000); list=await targets();wt=list.find(t=>t.type==='service_worker'&&t.url.includes('background.js'));
  }
  if(!wt)throw Error('Edge test profiline eklenti yüklenemedi. Hedefler: '+JSON.stringify(list.map(t=>({type:t.type,url:t.url}))));
  console.log('PASS Gerçek tarayıcıda Manifest V3 eklentisini yükleme');
  worker=await CDP.open(wt.webSocketDebuggerUrl);
  let tab=(await targets()).find(t=>t.type==='page'&&t.url==='about:blank');
  if(privateFile){
   const id=new URL(wt.url).hostname;
   worker.close();
   worker=undefined;
   const manager=await CDP.open(tab.webSocketDebuggerUrl);
   try{
    await manager.send('Page.navigate',{url:'chrome://extensions/'});
    await waitUntil(manager,"typeof chrome.developerPrivate?.updateExtensionConfiguration === 'function'");
    const settings = await manager.eval(`new Promise((resolve,reject)=>{
     chrome.developerPrivate.updateExtensionConfiguration({extensionId:${JSON.stringify(id)},incognitoAccess:true},()=>{
      if(chrome.runtime.lastError){reject(new Error(chrome.runtime.lastError.message));return;}
      chrome.developerPrivate.getExtensionInfo(${JSON.stringify(id)},info=>resolve({state:info?.state,permission:info?.incognitoAccess}));
     });
    })`);
    assert.equal(settings.permission?.isActive,true,JSON.stringify(settings));
    await manager.send('Page.navigate',{url:base});
    await waitUntil(manager,"document.querySelector('video') !== null");
   }finally{manager.close();}
   let regularWorker;
   for(let attempt=0;attempt<50&&!regularWorker;attempt++){
    regularWorker=(await targets()).find(t=>t.type==='service_worker'&&t.url===wt.url);
    if(!regularWorker)await delay(100);
   }
   assert.ok(regularWorker,'İzin sonrasında Biyom çalışanı yeniden başlamadı.');
   worker=await CDP.open(regularWorker.webSocketDebuggerUrl);
   await worker.eval(`chrome.windows.create({url:${JSON.stringify(base)},incognito:true})`);
   let privateWorker;
   let privateTab;
   for(let attempt=0;attempt<70;attempt++){
    const current=await targets();
    privateTab=current.find(t=>t.type==='page'&&t.url.startsWith(base+'/')&&t.browserContextId!==tab.browserContextId);
    privateWorker=current.find(t=>t.type==='service_worker'&&t.url===wt.url&&privateTab&&t.browserContextId===privateTab.browserContextId);
    if(privateWorker)break;
    await delay(100);
   }
   assert.ok(privateWorker,'Gizli tarayıcı profili için eklenti çalışanı açılmadı.');
   tab=privateTab;
   privateContext=tab.browserContextId;
   worker.close();
   worker=await CDP.open(privateWorker.webSocketDebuggerUrl);
   assert.equal(await worker.eval('chrome.extension.inIncognitoContext'),true);
   console.log('PASS Biyom gizli tarayıcı bağlamında çalışıyor');
  }
  if(nativeFile || process.argv.includes('--native-check')){
   await waitUntil(worker,"typeof native === 'function'");
   const status=await worker.eval("native({action:'ping'})");
   const raw=status.ok ? null : await worker.eval(`new Promise(resolve=>chrome.runtime.sendNativeMessage('com.akis.download',{action:'ping'},
     reply=>resolve(chrome.runtime.lastError?.message || reply?.message || 'Boş yanıt')))`);
   assert.equal(status.ok,true,status.message + (raw ? ' ('+raw+')' : ''));
   assert.match(status.message,/Biyom.*0\.8\.6/);
   console.log('PASS Kayıtlı Biyom.NativeHost.exe ile tarayıcıdan gerçek bağlantı ('+browserName+')');
   if(!nativeFile)return;
  }
  if(!nativeFile && !liveYouTube)
   await worker.eval("globalThis.__akisReceived=[];native=async(request)=>{__akisReceived.push({request});return {ok:true,message:'Dosya eklendi.'};}");
  page=await CDP.open(tab.webSocketDebuggerUrl);await page.send('Page.enable');await page.send('Runtime.enable');await delay(500);
  await page.send('Page.bringToFront');await page.send('Emulation.setDeviceMetricsOverride',{width:1100,height:760,deviceScaleFactor:1,mobile:false});
  await page.send('Page.navigate',{url:base});
  if(nativeFile){
   desktop=spawn(path.join(desktopRoot,'Uygulama','Biyom.exe'),['--from-browser'],{env,windowsHide:true,stdio:'ignore'});
   await (privateContext?page:browser).send(privateContext?'Page.setDownloadBehavior':'Browser.setDownloadBehavior',
    {behavior:'allow',downloadPath:path.join(profile,'downloads')});
   await waitUntil(page,"document.readyState==='complete'");
   for(const [route,name,newTab,confirmed] of [
    ['/fixture.zip','fixture.zip',false,true],['/export-start','sonuc.csv',true,true],['/fixture.zip?fallback','fixture.zip',false,false]
   ]){
    await page.eval(`(()=>{document.getElementById('native-fixture')?.remove();const a=document.createElement('a');
     a.id='native-fixture';a.href=${JSON.stringify(route)};a.textContent='İndir';if(${newTab})a.target='_blank';document.body.prepend(a);})()`);
    await clickAt("document.getElementById('native-fixture')");
    try{
     await runFile('dotnet',[path.join(desktopRoot,'Tests','Biyom.Bridge.Tests.dll'),desktopRoot,
       '--browser-dialog',confirmed?'ConfirmDownload':'CancelDownload'],{windowsHide:true,timeout:15000});
    }catch(error){
     const state=await worker.eval("Promise.all([chrome.downloads.search({limit:6,orderBy:['-startTime']}),lastBrowserHandoff()])");
     throw Error('Biyom dosya onayı açılmadı ('+route+') '+JSON.stringify(state),{cause:error});
    }
    if(confirmed){
     const file=path.join(env.BIYOM_DOWNLOAD_HOME,name.endsWith('.zip')?'Arşiv':'Belge',name);
     for(let n=0;n<160&&!fs.existsSync(file);n++)await delay(100);
     assert.ok(fs.existsSync(file),'Biyom dosyayı kaydetmedi: '+name);
     assert.equal(fs.statSync(file).size,32*65536);
     await waitUntil(worker,`chrome.downloads.search({limit:8,orderBy:['-startTime']}).then(items=>items.some(item=>
       (item.finalUrl || item.url).endsWith(${JSON.stringify(newTab?'/export-final':route)}) && item.state==='interrupted'))`);
    }else{
     await waitUntil(worker,`chrome.downloads.search({limit:8,orderBy:['-startTime']}).then(items=>items.some(item=>
       item.url.endsWith(${JSON.stringify(route)}) && item.state==='complete'))`);
    }
    console.log('PASS Gerçek tıklama > Biyom onayı > '+(confirmed?'Biyom dosyayı kaydetti':'tarayıcı kaldığı yerden indirdi')+' ('+browserName+', '+route+')');
    await page.send('Page.bringToFront');
   }
   return;
  }
  if(liveYouTube){
   await page.send('Page.navigate',{url:'https://www.youtube.com/watch?v=BaW_jenozKc'});
   try{
    await waitUntil(page,"document.querySelector('akis-download-overlay')?.shadowRoot?.querySelector('.trigger')?.getBoundingClientRect().width>0");
   }catch(error){
    throw Error('YouTube düğmesi görülmedi: '+JSON.stringify(await page.eval("({url:location.href,title:document.title,videos:document.querySelectorAll('video').length,overlays:document.querySelectorAll('akis-download-overlay').length})")),{cause:error});
   }
   console.log('PASS Gerçek YouTube izleme sayfasında İndir düğmesi ('+browserName+')');
   return;
  }
  if(recovery){
   await waitUntil(page,"!!document.querySelector('video')");
   assert.equal(await page.eval("document.querySelectorAll('akis-download-overlay').length"),0);
   const script=`chrome.tabs.query({}).then(tabs=>refreshVideoOverlay(tabs.find(tab=>tab.url?.startsWith(${JSON.stringify(base)})).id))`;
   assert.equal((await worker.eval(script)).ok,true);
   assert.equal((await worker.eval(script)).ok,true);
   assert.equal(await page.eval("document.querySelectorAll('akis-download-overlay').length"),1);
   console.log('PASS Açık video sekmesine düğme yeniden ekleniyor ve ikinci yenilemede çoğalmıyor ('+browserName+')');
   return;
  }
  for(let n=0;n<60;n++){if(await page.eval("!!document.querySelector('akis-download-overlay')"))break;await delay(100);}
  const overlayButton="document.querySelector('akis-download-overlay').shadowRoot.querySelector('.trigger')";
  await waitUntil(page,`${overlayButton}?.querySelector('img')?.naturalWidth>0`);
  assert.equal(await page.eval(overlayButton+'.textContent'),'İndir');
  console.log('PASS İndir düğmesi ve Ok ve Tepsi ikonu yüklenir');
  assert.equal(await page.eval(`(()=>{const v=document.querySelector('video').getBoundingClientRect(),b=${overlayButton}.getBoundingClientRect();
   return b.left>=v.left&&Math.abs(b.right-v.right)<1&&b.bottom<=v.top&&v.top-b.bottom<=8;})()`),true);
  console.log('PASS İndir düğmesi video alanının dışında, üst kenara hizalı');
  let rect=await page.eval("(()=>{const r=document.querySelector('akis-download-overlay').shadowRoot.querySelector('button').getBoundingClientRect();return {x:r.x+r.width/2,y:r.y+r.height/2};})()");
  await page.send('Input.dispatchMouseEvent',{type:'mousePressed',...rect,button:'left',clickCount:1});
  await page.send('Input.dispatchMouseEvent',{type:'mouseReleased',...rect,button:'left',clickCount:1});
  for(let n=0;n<40;n++){if(await page.eval("document.querySelector('akis-download-overlay').shadowRoot.querySelectorAll('.choice').length"))break;await delay(100);}
  assert.equal(await worker.eval('__akisReceived.length'),0);
  assert.equal(await page.eval("document.querySelector('akis-download-overlay').shadowRoot.querySelector('.panel').hidden"),false);
  console.log('PASS İlk tıklamada otomatik indirme yerine kaynak listesini açma');
  async function clickAt(expression){
    await page.eval("("+expression+").scrollIntoView({block:'nearest',inline:'nearest'})");
    const point=await page.eval("(()=>{const r=("+expression+").getBoundingClientRect();return{x:r.x+r.width/2,y:r.y+r.height/2};})()");
    await page.send('Input.dispatchMouseEvent',{type:'mousePressed',...point,button:'left',clickCount:1});
    await page.send('Input.dispatchMouseEvent',{type:'mouseReleased',...point,button:'left',clickCount:1});
  }
  await clickAt(overlayButton);await delay(50);
  assert.equal(await page.eval("document.querySelector('akis-download-overlay').shadowRoot.querySelector('.panel').hidden"),true);
  console.log('PASS Aynı butonla açılır alanı kapatma');
  await clickAt(overlayButton);await delay(150);
  await page.eval("fetch('/quality-720.webm')");
  for(let n=0;n<50;n++){if(await page.eval("document.querySelector('akis-download-overlay').shadowRoot.querySelectorAll('.choice').length>=2"))break;await delay(100);}
  assert.equal(await page.eval("document.querySelector('akis-download-overlay').shadowRoot.querySelectorAll('.choice').length>=2"),true);
  console.log('PASS Sayfayı yenilemeden yeni kalite kaynağını açık listeye ekleme');
  await clickAt("document.querySelector('akis-download-overlay').shadowRoot.querySelector('.choice')");
  for(let n=0;n<40;n++){if(await worker.eval('__akisReceived.length'))break;await delay(100);}
  let received=await worker.eval('__akisReceived');
  assert.equal(received.length,1,await page.eval("document.querySelector('akis-download-overlay').shadowRoot.querySelector('.panel').textContent"));assert.equal(received[0].request.url,base+'/sample.webm');
  assert.equal(received[0].request.mime,'video/webm');
  console.log('PASS Gerçek tıklamayla doğru video adresinin native aktarım isteğine dönüşmesi');
  assert.match(await page.eval("document.querySelector('akis-download-overlay').shadowRoot.querySelector('.panel').textContent"),/eklendi/);
  console.log('PASS Aktarım sonucunu video üzerinde gösterme');
  await page.eval("(()=>{let v=document.createElement('video');v.src='/sample.webm?second';v.style='width:500px;height:250px';document.body.append(v);})()");
  await delay(400);
  assert.equal(await page.eval("document.querySelectorAll('akis-download-overlay').length"),2);
  console.log('PASS Sonradan eklenen videoyu algılama');
  await page.eval("(()=>{const f=document.createElement('iframe');f.src='/frame';f.style='width:600px;height:360px';document.body.append(f);})()");
  for(let n=0;n<50;n++){if(await page.eval("!!document.querySelector('iframe')?.contentDocument?.querySelector('akis-download-overlay')"))break;await delay(100);}
  assert.equal(await page.eval("!!document.querySelector('iframe').contentDocument.querySelector('akis-download-overlay')"),true);
  assert.equal(await page.eval("(()=>{const frame=document.querySelector('iframe').contentDocument;return frame.querySelector('akis-download-overlay').shadowRoot.querySelector('.trigger').getBoundingClientRect().top>=frame.querySelector('video').getBoundingClientRect().bottom;})()"),true);
  console.log('PASS Iframe içindeki videoya buton ekleme');
  await page.eval("document.querySelectorAll('video')[1].remove();document.querySelector('iframe').remove()");
  await delay(200);
  await browser.send('Browser.setDownloadBehavior',{behavior:'allow',downloadPath:path.join(profile,'downloads')});

  await page.eval("(()=>{const a=document.createElement('a');a.id='fixture';a.textContent='Deneme arşivi';a.href='/fixture.zip';document.body.prepend(a);})()");
  await clickAt("document.getElementById('fixture')");
  for(let n=0;n<60;n++) {
   if (await worker.eval("__akisReceived.some(item=>item.request.action==='offer-file')")) break;
   await delay(100);
  }
  const transferred=await worker.eval("__akisReceived.find(item=>item.request.action==='offer-file')");
  assert.equal(transferred?.request.url,base+'/fixture.zip');
  assert.equal(transferred?.request.cookie,'');
  console.log('PASS Gerçek dosya indirmesinin Biyoma aktarılması ('+browserName+')');
  await page.eval("(()=>{const a=document.createElement('a');a.id='export';a.textContent='CSV dışa aktar';a.href='/export-start';a.target='_blank';document.body.prepend(a);})()");
  await clickAt("document.getElementById('export')");
  await waitUntil(worker,"__akisReceived.some(item=>item.request.action==='offer-file' && item.request.url.endsWith('/export-final'))");
  assert.equal(await worker.eval("__akisReceived.filter(item=>item.request.action==='offer-file' && item.request.url.endsWith('/export-final')).length"),1);
  console.log('PASS Yeni sekme ve yönlendirme üzerinden açılan dosyayı tek kez aktarma ('+browserName+')');
  await page.send('Page.bringToFront');
  await page.eval("(()=>{const a=document.createElement('a');a.href='/kilavuz.pdf';a.textContent='Kılavuz';document.body.append(a);})()");
  await worker.eval("chrome.tabs.query({active:true}).then(([tab])=>offerPageFiles(tab.id))");
  const batch=await worker.eval("__akisReceived.find(item=>item.request.action==='offer-batch')");
  assert.deepEqual(batch?.request.links,[base+'/fixture.zip',base+'/kilavuz.pdf']);
  console.log('PASS Sayfadan gerçek dosya bağlantılarını toplu aktarma ('+browserName+')');
  const shot=await page.send('Page.captureScreenshot',{format:'png'});
  fs.writeFileSync(path.join(profile,'biyom-video-button.png'),Buffer.from(shot.data,'base64'));

  const extensionOrigin=new URL(wt.url).host;
  async function openExtensionPage(file){
   const {targetId}=await browser.send('Target.createTarget',{url:`chrome-extension://${extensionOrigin}/${file}`});
   return CDP.open('ws://127.0.0.1:'+port+'/devtools/page/'+targetId);
  }
  async function waitUntil(connection, expression){
   for(let n=0;n<60;n++){
    if(await connection.eval(expression))return;
    await delay(100);
   }
   throw Error('Tarayıcıda beklenen durum oluşmadı: '+expression);
  }
  options=await openExtensionPage('options.html');
  popup=await openExtensionPage('popup.html');
  const toggle="document.getElementById('takeover')";
  await waitUntil(options,`${toggle}?.checked && !${toggle}.disabled`);
  await waitUntil(popup,`${toggle}?.checked && !${toggle}.disabled`);
  await options.eval(`${toggle}.click()`);
  await waitUntil(popup,`!${toggle}.checked`);
  await popup.eval(`${toggle}.click()`);
  await waitUntil(options,`${toggle}.checked`);
  assert.equal(await worker.eval("chrome.storage.local.get('takeoverFiles').then(value=>value.takeoverFiles)"),true);
  console.log('PASS Tarayıcı aktarımı tercihi seçenekler sayfası ve eklenti menüsü arasında eşzamanlı kaydedilir');

  const youtube='https://www.youtube.com/watch?v=BaW_jenozKc';
  const body=Buffer.from('<!doctype html><title>Dağ yolları - YouTube</title><div id="movie_player"><video width="620" height="348" poster="https://i.ytimg.com/vi/BaW_jenozKc/mqdefault.jpg"></video></div>').toString('base64');
  const poster=Buffer.from('<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 640 360"><rect width="640" height="360" fill="#658baf"/><circle cx="454" cy="102" r="42" fill="#f0c9a2"/><path d="M0 269 182 102 325 270 443 168 640 300v60H0" fill="#326475"/><path d="M0 301 235 218 383 312 640 252v108H0" fill="#204b55"/></svg>').toString('base64');
  page.ws.addEventListener('message',event=>{
   const request=JSON.parse(String(event.data));
   if(request.method==='Fetch.requestPaused'){
    const thumbnail=request.params.request.url.startsWith('https://i.ytimg.com/');
    void page.send('Fetch.fulfillRequest',{requestId:request.params.requestId,responseCode:200,
      responseHeaders:[{name:'Content-Type',value:thumbnail?'image/svg+xml':'text/html; charset=utf-8'},
        {name:'Content-Security-Policy',value:"style-src 'none'"}],body:thumbnail?poster:body});
   }
  });
  await page.send('Fetch.enable',{patterns:[{urlPattern:'https://www.youtube.com/*'},{urlPattern:'https://i.ytimg.com/*'}]});
  await worker.eval("native=async request=>{__akisReceived.push({request});return request.action==='inspect-youtube'?{ok:true,options:[{height:1080,label:'1080p · 60 FPS · avc1'},{height:720,label:'720p · 30 FPS · avc1'}],audioBitrates:[320,256,128]}:{ok:true,message:'Dosya eklendi.'};}");
  await page.send('Page.bringToFront');
  await page.send('Page.navigate',{url:youtube});
  await waitUntil(page,"!!document.querySelector('akis-download-overlay')?.shadowRoot?.querySelector('button')");
  assert.equal(await page.eval(`getComputedStyle(${overlayButton}).display`),'inline-flex',
    'YouTube CSP altında Biyom düğmesinin görünümü kayboldu.');
  await clickAt(overlayButton);
  const panel="document.querySelector('akis-download-overlay').shadowRoot";
  await waitUntil(page,`${panel}.querySelectorAll('.choice').length===5 && !${panel}.querySelector('.preview').hidden`);
  assert.equal(await page.eval(`${panel}.querySelector('.title').textContent`),'Dağ yolları');
  assert.deepEqual(await page.eval(`[...${panel}.querySelectorAll('.group-title')].map(title=>title.textContent)`),['Video','Ses']);
  await page.eval(`(()=>{const select=${panel}.querySelector('select');select.value='mp4';select.dispatchEvent(new Event('change'));})()`);
  assert.deepEqual(await page.eval(`[...${panel}.querySelectorAll('.choice .badge')].map(badge=>badge.textContent)`),['MP4','MP4','MP3','MP3','MP3']);
  const previewShot=await page.send('Page.captureScreenshot',{format:'png'});
  fs.writeFileSync(path.join(profile,'biyom-video-menu.png'),Buffer.from(previewShot.data,'base64'));
  console.log('PASS Menü önizlemesi, temiz başlık, video ve ses grupları ile biçim rozetleri');
  for(const [index,bitrate] of [320,256,128].entries()){
   await clickAt(`${panel}.querySelectorAll('[data-output=audio]')[${index}]`);
   await waitUntil(worker,`__akisReceived.some(item=>item.request.action==='download-youtube' && item.request.container==='mp3' && item.request.height===0 && item.request.audioBitrate===${bitrate})`);
   await waitUntil(page,`${panel}.querySelector('.panel').textContent.includes('eklendi')`);
  }
  await clickAt(`${panel}.querySelectorAll('[data-output=video]')[1]`);
  await waitUntil(worker,"__akisReceived.some(item=>item.request.action==='download-youtube' && item.request.container==='mp4' && item.request.height===720 && item.request.audioBitrate===0)");
  console.log('PASS YouTube menüsünde üç MP3 seçimi video biçiminden bağımsız aktarılır');
  await clickAt(`${panel}.querySelector('.close')`);
  assert.equal(await page.eval(`${panel}.querySelector('.panel').hidden`),true);
  console.log('PASS Menüde kapatma düğmesi');
  console.log('SONUÇ: 17 gerçek tarayıcı testi başarılı. Native API bu tarayıcı testinde test yanıtıyla değiştirildi; Windows köprüsü ayrıca test edilir.');
 } finally {
  if(page)page.close();if(worker)worker.close();if(options)options.close();if(popup)popup.close();
  if(browser){try{await browser.send('Browser.close');}catch{}browser.close();}
  if(child&&!child.killed)child.kill();
  if(desktop&&!desktop.killed)desktop.kill();
  if(server)server.closeAllConnections?.();
  if(server)await new Promise(r=>server.close(r));
 }
})().catch(e=>{console.error(e.stack);process.exitCode=1;});











