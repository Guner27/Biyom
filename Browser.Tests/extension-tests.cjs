const fs = require('node:fs'), vm = require('node:vm'), assert = require('node:assert/strict'), path = require('node:path');
const folder = path.resolve(__dirname,'../Eklenti');
let passed=0;
function test(name,fn) { fn(); passed++; console.log('PASS '+name); }
const context = vm.createContext({URL,TextDecoder});
vm.runInContext(fs.readFileSync(path.join(folder,'media.js'),'utf8'),context);
const media=context.AkisMedia;
test('MP4, WebM ve Ogg bağlantılarını tanıma',()=> {
 for (const [ext,mime] of [['mp4','video/mp4'],['webm','video/webm'],['ogv','video/ogg']])
  assert.equal(media.describe('https://example.test/video.'+ext+'?token=abc').mime,mime);
});
test('URL uzantısı olmadan MIME ile tanıma',()=>assert.equal(media.describe('https://cdn.test/get?id=3','video/mp4; charset=binary').mime,'video/mp4'));
test('HLS/DASH parçalarını reddetme',()=>{for(const ext of ['m3u8','mpd','ts','m4s'])assert.equal(media.describe('https://x.test/a.'+ext,'video/mp4'),null);});
test('Yerel dosya, javascript, data ve kimlik bilgili URL reddi',()=>{for(const url of ['file:///c:/secret','javascript:alert(1)','data:video/mp4,a','https://user:pass@x.test/a.mp4'])assert.equal(media.describe(url),null);});
test('HTML yanıtını video saymama',()=>assert.equal(media.describe('https://x.test/a.mp4','text/html'),null));
test('Doğrudan video ile ilgisiz kaynağı karıştırmama',()=> {
 const own='https://x.test/main.mp4', ad='https://x.test/ad.mp4';
 assert.equal(media.resolve(own,'',[media.describe(ad)]).direct.url,own);
});
test('Blob oynatıcıda reklamı otomatik seçmeme',()=> {
 const result=media.resolve('blob:https://x.test/id','',[media.describe('https://x.test/ad.mp4')]);
 assert.equal(result.direct,null); assert.equal(result.candidates.length,1);
});
test('Doğrudan kaynak bulununca diğer kaliteleri kaybetmeme',()=>{
 const a=media.describe('https://x.test/360.mp4'),b=media.describe('https://x.test/720.mp4');
 assert.equal(media.resolve(a.url,'',[a,b]).candidates.length,2);
});
test('MKV dosyası ve MIME desteği',()=>assert.equal(media.describe('https://x.test/a.mkv').mime,'video/x-matroska'));
test('YouTube adresi normalleştirme ve sahte alan adını reddetme',()=>{
 assert.equal(media.youtubePage('https://www.youtube.com/watch?v=BaW_jenozKc&list=abc'),'https://www.youtube.com/watch?v=BaW_jenozKc');
 assert.equal(media.youtubePage('https://youtube.com.evil.test/watch?v=BaW_jenozKc'),null);
});
test('Yayın manifestleri MIME ile bulunur, başlangıç ve medya parçaları dosya sayılmaz',()=> {
  assert.equal(media.manifest('https://cdn.test/watch?x=1','application/mpegurl').stream,'HLS');
  for (const name of ['init.mp4','init-42.mp4','segment_12.mp4','chunk12.mp4','a.cmfv','a.m4f'])
    assert.equal(media.describe('https://cdn.test/'+name,'video/mp4'),null);
  assert.ok(media.describe('https://cdn.test/initiation.mp4','video/mp4'));
});
test('Başlık, aralık ve medya imzası aday türünü doğrular',()=> {
  const opaque='https://cdn.test/object?id=42';
  const filename=media.dispositionName("inline; filename=movie.bin; filename*=UTF-8''Sahne%20Bir.mp4");
  assert.equal(filename,'Sahne Bir.mp4');
  assert.equal(media.describe(opaque,'application/octet-stream',filename).mime,'video/mp4');
  assert.equal(media.manifest(opaque,'application/octet-stream','master.m3u8').stream,'HLS');
  assert.equal(media.manifest(opaque,'application/octet-stream','video.mpd').stream,'DASH');
  assert.equal(media.responseSize(206,'4096','bytes 0-4095/340002'),340002);
  assert.equal(media.responseSize(206,'4096','bytes 0-4095/*'),0);
  assert.equal(media.responseSize(206,'4096','bytes 0-10/340002'),0);
  const box=name=>Buffer.from([0,0,0,8,...Buffer.from(name)]);
  assert.equal(media.inspectPrefix(Buffer.concat([box('styp'),box('moof')]),false),'fragment');
  assert.equal(media.inspectPrefix(Buffer.concat([box('ftyp'),box('moov')]),true),'fragment');
  assert.equal(media.inspectPrefix(Buffer.concat([box('ftyp'),box('moov'),box('moof'),box('mdat')]),true),'');
  assert.equal(media.inspectPrefix(Buffer.from('#EXTM3U\n#EXT-X-TARGETDURATION:6\n'),false),'hls');
  assert.equal(media.inspectPrefix(Buffer.from('<?xml version="1.0"?><MPD id="test">'),false),'dash');
});
test('Kalite başına bir varsayılan seçenek, H.264 ve sesli aday öncelikli',()=> {
  const a={height:1080,videoCodec:'av01.0.08M.08',frameRate:25,hasAudio:true};
  const b={height:1080,videoCodec:'vp09.00.40.08',frameRate:25,hasAudio:true};
  const c={height:1080,videoCodec:'avc1.640028',frameRate:25,hasAudio:true};
  const d={height:1080,videoCodec:'avc1.640028',frameRate:50,hasAudio:false};
  const e={height:720,videoCodec:'avc1',frameRate:25,hasAudio:true};
  const groups=media.qualityGroups([a,b,c,d,e]);
  assert.equal(groups.length,2);
  assert.equal(groups[0][0],c);
  assert.equal(groups[0][1],a);
  assert.equal(groups[0][2],b);
  assert.equal(groups[0][3],d);
});
vm.runInContext(fs.readFileSync(path.join(folder,'media-cards.js'),'utf8'),context);
const cards=context.AkisMediaCards;
const visible=value=>JSON.parse(JSON.stringify(value));
test('Medya kartı biçim, kalite, boyut, FPS ve codec bilgilerini ayrı alanlarda gösterir',()=>{
  const video={height:1080,container:'mp4',frameRate:25,videoCodec:'av01.0.08M.08',
    label:'1080p · 25 FPS · AV1 · AAC · Türkçe ses · ≈ 902.1 MB'};
  const expected={kind:'video',format:'mp4',quality:'1080p',size:'≈ 902,1 MiB',fps:'25 FPS',detail:'AV1 · AAC · Türkçe ses',engine:'yt-dlp'};
  for (const source of [{youtube:true},{stream:'HLS'},{stream:'DASH'}])
    assert.deepEqual(visible(cards.describe(source,video)),expected);
});
test('Doğrudan MP4 ve MP3 kartları eksik bilgileri boş bırakır',()=>{
  assert.deepEqual(visible(cards.describe({mime:'video/mp4',name:'klip.mp4'},{size:8*1024*1024})),
    {kind:'video',format:'mp4',quality:'Kaynak kalitesi',size:'8 MiB',fps:'',detail:'klip.mp4',engine:'biyom'});
  assert.deepEqual(visible(cards.describe({youtube:true},{audioBitrate:320,container:'mp3'})),
    {kind:'audio',format:'mp3',quality:'320 kbps',size:'',fps:'',detail:'',engine:'yt-dlp'});
});
test('Kart motoru doğrudan, yerel akış, HLS öncelikli ve yt-dlp yollarını ayırır',()=>{
  assert.equal(cards.describe({stream:'HLS'},{height:720,container:'mp4',videoPlaylist:'https://site.test/high.m3u8'}).engine,'biyom-first');
  assert.equal(cards.describe({stream:'DASH'},{height:720,container:'mp4',streamKey:'a'.repeat(64)}).engine,'biyom');
  assert.equal(cards.describe({stream:'DASH'},{height:720,container:'mp4',videoId:'video-1'}).engine,'yt-dlp');
  assert.match(cards.styles,/data-engine\^=biyom.*border-right:3px solid var\(--provider\)/);
});
const manifest=JSON.parse(fs.readFileSync(path.join(folder,'manifest.json'),'utf8'));
test('Manifest V3 ve gerekli en az izinler',()=> {
 assert.equal(manifest.manifest_version,3); assert.equal(manifest.content_scripts[0].all_frames,true);
 assert.ok(manifest.content_scripts[0].js.indexOf('media-cards.js') < manifest.content_scripts[0].js.indexOf('content.js'));
 assert.ok(manifest.content_scripts[0].js.indexOf('appearance.js') >= 0);
 assert.ok(manifest.content_scripts[0].js.indexOf('appearance.js') < manifest.content_scripts[0].js.indexOf('content.js'));
 assert.equal(manifest.permissions.includes('cookies'),false); assert.equal(manifest.permissions.includes('webRequestBlocking'),false);
});
const handlers={}, memory={}, calls=[], downloads=new Map(), operations=[], menus=new Map();
let takeover=false, allowCookies=false, navigation=null, frames=[], pageFiles=null, tabUrl='https://site.test/page';
const hlsBodies=new Map(), hlsReads=[], playerSources=new Map();
const chrome={
  extension:{inIncognitoContext:false},
 runtime:{id:'test-id',getURL:p=>'chrome-extension://test-id/'+p,
 onMessage:{addListener:fn=>handlers.message=fn},sendNativeMessage:async(host,request)=>{calls.push({host,request});return {ok:true,message:'eklendi'};}},
  tabs:{onRemoved:{addListener:fn=>handlers.removed=fn},sendMessage:async(tabId,message,options)=> message?.type==='AKIS_SCAN_PAGE_FILES' ? pageFiles : playerSources.get(options?.frameId ?? frames.find(frame=>frame.documentId===options?.documentId)?.frameId),get:async()=>({url:tabUrl})},
 contextMenus:{onClicked:{addListener:fn=>handlers.context=fn},removeAll:callback=>{menus.clear();callback();},create:item=>menus.set(item.id,item)},
 permissions:{request:async()=>{operations.push('permission');return allowCookies;}},
 cookies:{getAllCookieStores:async()=>[{id:'normal',tabIds:[7]}],
  getAll:async query=>{operations.push(query);return [{name:'session',value:'fixture'},{name:'partitioned',value:'skip',partitionKey:{}}];}},
 downloads:{
  onCreated:{addListener:fn=>handlers.created=fn},onChanged:{addListener:fn=>handlers.downloadChanged=fn},
  onDeterminingFilename:{addListener:fn=>handlers.filename=fn},
  search:async query=>query.id===undefined?[...downloads.values()]:[downloads.get(query.id)].filter(Boolean),
  pause:async id=>{operations.push('pause');downloads.get(id).paused=true;},
  cancel:async id=>{operations.push('cancel');downloads.get(id).state='interrupted';},
  resume:async id=>{operations.push('resume');downloads.get(id).paused=false;}
 },
 storage:{local:{get:async()=>({takeoverFiles:takeover})},session:{get:async key=>key===null?{...memory}:{[key]:memory[key]},set:async data=>Object.assign(memory,data),remove:async keys=>{for(const key of keys)delete memory[key];}}},
 webNavigation:{getFrame:async({frameId})=>frames.find(frame=>frame.frameId===frameId)||navigation,getAllFrames:async()=>frames,
  onCommitted:{addListener:fn=>handlers.committed=fn},onHistoryStateUpdated:{addListener:fn=>handlers.history=fn}},
 webRequest:{onCompleted:{addListener:fn=>handlers.subtitleCompleted=fn},onSendHeaders:{addListener:fn=>handlers.sendHeaders=fn},onHeadersReceived:{addListener:fn=>{const previous=handlers.headers;handlers.headers=details=>{previous?.(details);fn(details);};}},onBeforeRequest:{addListener:fn=>handlers.before=fn}}
};
const worker=vm.createContext({chrome,URL,crypto:require('node:crypto').webcrypto,console,Date,Map,Set,
  TextEncoder,TextDecoder,AbortController,AbortSignal,btoa,setTimeout,clearTimeout,fetch:async (url,options)=>{
    if (/^(?:data|blob):/.test(url)) return fetch(url,options);
    hlsReads.push({url,options});
    return hlsBodies.has(url) ? new Response(hlsBodies.get(url)) : new Response(null,{status:404});
  }});
worker.importScripts=(...scripts)=>scripts.forEach(script=>vm.runInContext(fs.readFileSync(path.join(folder,script),'utf8'),worker));
vm.runInContext(fs.readFileSync(path.join(folder,'background.js'),'utf8'),worker);
const sender=(frame=0,doc='doc1')=>({id:'test-id',tab:{id:7},frameId:frame,documentId:doc,url:'https://site.test/'});
function message(request,from=sender()) { return new Promise(resolve=>{const async=handlers.message(request,from,resolve);if(!async)resolve(null);}); }
(async()=> {
 async function check(name,fn){await fn();passed++;console.log('PASS '+name);}
 await check('Uzantı görünümü varsayılanları, saklanan seçimler ve açık sayfalara güncelleme',async()=>{
   let notify,load;
   const sandbox = vm.createContext({chrome:{storage:{
     onChanged:{addListener:listener=>{notify=listener;}},
     local:{get:()=>new Promise(resolve=>{load=resolve;})}
   }}});
   vm.runInContext(fs.readFileSync(path.join(folder,'appearance.js'),'utf8'),sandbox);
   const appearance = sandbox.BiyomAppearance;
   const labels = visible(appearance.labels);
   assert.deepEqual(labels,{icon:'',short:'İndir',full:'Biyom ile indir'});
   const states=[];
   appearance.observe(state=>states.push(visible(state)));
   assert.deepEqual(states.at(-1),{extensionTheme:'system',videoButtonStyle:'full',videoButtonDesign:'copper'});
   notify({extensionTheme:{newValue:'dark'},videoButtonDesign:{newValue:'mist'}},'local');
   load({extensionTheme:'light',videoButtonStyle:'icon',videoButtonDesign:'petrol'});
   await Promise.resolve();
   assert.deepEqual(states.at(-1),{extensionTheme:'dark',videoButtonStyle:'icon',videoButtonDesign:'mist'});
   notify({videoButtonStyle:{newValue:'short'}},'session');
   assert.equal(states.at(-1).videoButtonStyle,'icon');
   notify({videoButtonStyle:{newValue:'short'},extensionTheme:{},videoButtonDesign:{newValue:'unknown'}},'local');
   assert.deepEqual(states.at(-1),{extensionTheme:'system',videoButtonStyle:'short',videoButtonDesign:'copper'});
 });
 handlers.headers({tabId:7,frameId:0,documentId:'doc1',type:'media',method:'GET',statusCode:200,url:'https://cdn.test/main.mp4',responseHeaders:[{name:'Content-Type',value:'video/mp4'}]});
 await new Promise(r=>setImmediate(r));
 await check('Ağ kaynağı yakalama ve doğru video ile eşleştirme',async()=>{const r=await message({type:'AKIS_RESOLVE',url:'https://cdn.test/main.mp4'});assert.equal(r.direct.url,'https://cdn.test/main.mp4');});
 await check('Iframe ve belge kimlikleri arasında kaynak sızdırmama',async()=> {
  assert.equal((await message({type:'AKIS_RESOLVE',url:'blob:x'},sender(1))).candidates.length,0);
  assert.equal((await message({type:'AKIS_RESOLVE',url:'blob:x'},sender(0,'newdoc'))).candidates.length,0);
 });
 await check('Yalnızca gerekli alanları native köprüye aktarma',async()=> {
  const r=await message({type:'AKIS_DOWNLOAD',url:'https://cdn.test/main.mp4',mime:'video/mp4',title:'test',folder:'C:/',headers:{Cookie:'secret'}});
  assert.equal(r.ok,true);assert.equal(calls.length,1);assert.equal(calls[0].host,'com.akis.download');
  assert.equal(calls[0].request.folder,undefined);assert.equal(calls[0].request.headers,undefined);assert.ok(calls[0].request.requestId);
 });
 await check('Desteklenmeyen bağlantıyı native uygulamaya göndermeme',async()=> {
  const r=await message({type:'AKIS_DOWNLOAD',url:'https://x.test/a.m3u8',mime:'video/mp4'});
  assert.equal(r.ok,false);assert.equal(calls.length,1);
 });
 await check('Diğer eklentiden gelen mesajı reddetme',async()=>assert.equal(await message({type:'AKIS_DOWNLOAD'},{id:'other'}),null));
 await check('Köprü hatasını kullanıcıya anlaşılır bildirme',async()=> {
  chrome.runtime.sendNativeMessage=async()=>{throw Error('not registered');};
  const r=await message({type:'AKIS_DOWNLOAD',url:'https://x.test/a.webm',mime:'video/webm'});
  assert.equal(r.ok,false);assert.match(r.message,/EklentiyiKur/);
 });
 await check('Sekme kapanınca geçici kaynak listesini silme',async()=>{handlers.removed(7);await new Promise(r=>setImmediate(r));assert.equal(Object.keys(memory).length,0);});
 const popup={id:'test-id',url:'chrome-extension://test-id/popup.html'};
 const target='https://site.test/archive.zip';
 const example=()=>({id:15, url:target, filename:'C:\\Downloads\\archive.zip',state:'in_progress',danger:'safe'});
 const allowFile=()=>{ memory['akis-attachment:'+target]={page:'https://site.test/page',time:Date.now()}; };
 const wait=()=>new Promise(resolve=>setImmediate(resolve));
 await check('Görsel menüsü gerçek kaynak URL’sini ve yalnızca görsel bağlamını kullanır',async()=>{
  vm.runInContext('installFileMenus()',worker);
  assert.deepEqual(Array.from(menus.get('akis-image').contexts),['image']);
  assert.deepEqual(Array.from(menus.get('akis-file').contexts),['link']);
  assert.equal(menus.get('akis-image').title,'Görseli Biyom ile indir…');
  const handed=[];
  chrome.runtime.sendNativeMessage=async(_host,request)=>{handed.push(request);return {ok:true,message:'eklendi'};};
  const click={menuItemId:'akis-image',mediaType:'image',pageUrl:'https://page.test/gallery',
    frameUrl:'https://frame.test/album',srcUrl:'https://cdn.test/no-extension?id=12',linkUrl:'https://page.test/article'};
  handlers.context(click,{id:7});
  assert.equal(menus.get('akis-image').targetUrlPatterns,undefined);
  handlers.context({...click,mediaType:'video'},{id:7});
  handlers.context({...click,srcUrl:'https://cdn.test/icon.svg#preview'},{id:8,incognito:true});
  await wait();
  assert.equal(handed.length,2);
  assert.equal(handed[0].action,'offer-file');
  assert.equal(handed[0].mime,'image/*');
  assert.equal(handed[0].url,'https://cdn.test/no-extension?id=12');
  assert.equal(handed[0].sourcePage,'https://frame.test/album');
  assert.equal(handed[0].cookie,'');
  assert.equal(handed[1].url,'https://cdn.test/icon.svg');
  assert.equal(handed[1].sourcePage,'');
 });
 await check('Blob ve data görselleri özgün baytlarıyla aynı menüden aktarılır',async()=>{
  const data=Buffer.from('<svg xmlns="http://www.w3.org/2000/svg"><!--'+'p'.repeat(80000)+'--></svg>');
  const blob=URL.createObjectURL(new Blob([data],{type:'image/svg+xml'}));
  const transfers=[];
  let title;
  chrome.action={setTitle:async value=>{title=value.title;}};
  chrome.scripting={executeScript:async ({target,func,args})=>{
   assert.equal(target.tabId,7);assert.equal(target.frameIds[0],4);assert.equal(args[0],blob);
   return [{frameId:4,result:await func(...args)}];
  }};
  chrome.runtime.connectNative=host=>{
   assert.equal(host,'com.akis.download');
   let respond;
   const sent=[];
   return {onMessage:{addListener:fn=>respond=fn},onDisconnect:{addListener:()=>{}},disconnect(){},
    postMessage(message){
     sent.push(message);
     if (sent.length===1+Math.ceil(sent[0].imageLength/32768)) {
      transfers.push(sent);
      respond({ok:true,message:'eklendi'});
     }
    }};
  };
  const click={menuItemId:'akis-image',mediaType:'image',pageUrl:'https://page.test/gallery',
    frameUrl:'https://frame.test/album',frameId:4};
  try {
   handlers.context({...click,srcUrl:blob},{id:7});
   handlers.context({...click,srcUrl:'data:image/svg+xml,'+encodeURIComponent(data.toString())},{id:7,incognito:true});
   for (let i=0;i<40 && transfers.length<2;i++) await wait();
   assert.deepEqual(transfers.map(([request])=>request.url).sort(),['blob:','data:']);
   for (const [request,...chunks] of transfers) {
    assert.equal(request.action,'offer-image');
    assert.equal(request.mime,'image/svg+xml');
    assert.equal(request.imageLength,data.length);
    assert.equal(request.sourcePage,undefined);
    assert.equal(request.cookie,undefined);
    assert.deepEqual(Buffer.concat(chunks.map(({data})=>Buffer.from(data,'base64'))),data);
   }
   handlers.context({...click,srcUrl:'data:text/html,not-an-image'},{id:7});
   for (let i=0;i<40 && title==='eklendi';i++) await wait();
   assert.match(title,/biçimi belirlenemedi/);
   assert.equal(transfers.length,2);
  } finally {
   URL.revokeObjectURL(blob);
   delete chrome.scripting;delete chrome.runtime.connectNative;delete chrome.action;
  }
 });
 await check('Arşiv aktarımı ve tarayıcı indirmesini ancak uygulama kabul edince kapatma',async()=>{
  downloads.set(15,example());allowFile();operations.length=0;
  chrome.runtime.sendNativeMessage=async(host,request)=>{
   operations.push('offer');assert.equal(request.action,'offer-file');assert.equal(request.fileName,'archive.zip');
   assert.equal(request.cookie,'');assert.equal(downloads.get(15).paused,true);return {ok:true,message:'eklendi'};
  };
  const result=await message({type:'AKIS_BROWSER_FILE',id:15},popup);
  assert.equal(result.ok,true);assert.deepEqual(operations,['pause','offer','cancel']);
 });
 await check('Aktarım reddedilince tarayıcının indirmesini sürdürme',async()=>{
  downloads.set(15,example());allowFile();operations.length=0;
  chrome.runtime.sendNativeMessage=async()=>({ok:false,message:'iptal'});
  assert.equal((await message({type:'AKIS_BROWSER_FILE',id:15},popup)).ok,false);
  assert.deepEqual(operations,['pause','resume']);
 });
 await check('Güvenlik uyarılı ve GET olarak doğrulanmamış dosyaları otomatik devralmama',async()=>{
  takeover=true;operations.length=0;
  downloads.set(15,{...example(),danger:'uncommon'});allowFile();
  assert.equal((await vm.runInContext('handoffBrowserDownload(15,true)',worker)).ok,false);
  delete memory['akis-attachment:'+target];downloads.set(15,example());
  assert.equal((await vm.runInContext('handoffBrowserDownload(15,true)',worker)).ok,false);
  assert.deepEqual(operations,[]);
 });
 await check('Sekmesiz indirmede dosya adı tarayıcıya tek kez ve Biyom yanıtından sonra bırakılır',async()=>{
  const url='https://site.test/export';
  const item={...example(),id:34,url,filename:'sonuc.csv'};
  downloads.set(item.id,item);operations.length=0;
  handlers.headers({tabId:-1,type:'other',method:'GET',statusCode:200,url,initiator:'https://site.test',
    responseHeaders:[{name:'Content-Disposition',value:'attachment; filename="sonuc.csv"'}]});
  await wait();
  let completeOffer;
  chrome.runtime.sendNativeMessage=async(host,request)=>{
   assert.equal(request.url,url);operations.push('offer');
   return new Promise(resolve=>{completeOffer=resolve;});
  };
  handlers.created(item);
  let saved=0;
  assert.equal(handlers.filename(item,()=>{operations.push('suggest');saved++;}),true);
  await wait();
  assert.deepEqual(operations,['pause','offer']);
  completeOffer({ok:false,message:'Aktarım iptal edildi.'});
  await wait();
  assert.deepEqual(operations,['pause','offer','resume','suggest']);
  assert.equal(saved,1);
  handlers.downloadChanged({id:item.id,filename:{current:'sonuc.csv'}});
  await wait();
  assert.deepEqual(operations,['pause','offer','resume','suggest']);
  const status=await message({type:'AKIS_BROWSER_FILES'},popup);
  assert.equal(status.lastHandoff,'Aktarım iptal edildi.');
 });
 await check('Opera’nın çelişkili gizli pencere işaretinde normal indirme olayını kullanma',async()=>{
  const received=[];
  chrome.runtime.sendNativeMessage=async(host,request)=>{received.push(request);return {ok:true,message:'eklendi'};};
  for(const [id,eventPrivate,listPrivate,expected] of [
   [40,false,true,true],[41,true,false,false]
  ]){
   const item={...example(),id,incognito:listPrivate};
   downloads.set(id,item);allowFile();
   const count=received.length;
   handlers.created({...item,incognito:eventPrivate});
   await wait();
   assert.equal(received.length-count,Number(expected));
   assert.equal(downloads.get(id).state,expected?'interrupted':'in_progress');
  }
 });
 await check('Oturum izni yalnızca açıkça seçilen aynı HTTPS sitesi için istenir',async()=>{
  const sent=[];chrome.runtime.sendNativeMessage=async(host,request)=>{sent.push(request);return {ok:true,message:'eklendi'};};
  operations.length=0;
  handlers.context({menuItemId:'akis-file-session',pageUrl:'https://other.test/page', linkUrl:target},{id:7});
  await wait();assert.deepEqual(operations,[]);assert.equal(sent.length,0);
  handlers.context({menuItemId:'akis-file-session',pageUrl:'https://site.test/page',linkUrl:target},{id:7});
  await wait();assert.deepEqual(operations,['permission']);assert.equal(sent.length,0);
  allowCookies=true;
  handlers.context({menuItemId:'akis-file-session',pageUrl:'https://site.test/page',linkUrl:target},{id:7});
  await wait();assert.equal(sent.length,1);assert.equal(sent[0].cookie,'session=fixture');
  assert.equal(operations.at(-1).url,target);assert.equal(operations.at(-1).storeId,'normal');
  assert.equal(JSON.stringify(memory).includes('session=fixture'),false);
 });
 await check('YouTube aynı belge içinde video değiştirince eski gönderici adresi reddedilmez',async()=>{
  const previous='https://www.youtube.com/watch?v=BaW_jenozKc';
  const next='https://www.youtube.com/watch?v=dQw4w9WgXcQ';
  const yt={...sender(),url:previous};
  navigation={url:next,documentId:'doc1'};
  const received=[];
  chrome.runtime.sendNativeMessage=async(host,request)=>{received.push(request);return {ok:true};};
  const result=await message({type:'AKIS_YOUTUBE_FORMATS',url:next},yt);
  assert.equal(result.ok,true);
  assert.equal(received[0].url,next);
  assert.equal((await message({type:'AKIS_YOUTUBE_FORMATS',url:previous},yt)).ok,false);
  navigation={url:next,documentId:'another-document'};
  assert.equal((await message({type:'AKIS_YOUTUBE_FORMATS',url:next},yt)).ok,false);
  assert.equal(received.length,1);
 });
 await check('YouTube gömülü ve canlı kayıt adresleri doğrulanır',async()=>{
  const yt={...sender(1,'doc1'),url:'https://www.youtube-nocookie.com/embed/BaW_jenozKc'};
  navigation={url:yt.url,documentId:'doc1'};
  assert.equal((await message({type:'AKIS_YOUTUBE_FORMATS',url:yt.url},yt)).ok,true);
  assert.equal(media.youtubePage('https://www.youtube.com/live/BaW_jenozKc/'),'https://www.youtube.com/watch?v=BaW_jenozKc');
  assert.equal(media.youtubePage('https://www.youtube-nocookie.com/watch?v=BaW_jenozKc'),null);
 });
 await check('YouTube MP3 üç bit hızını iletir ve geçersiz karışık seçimi engeller',async()=>{
  const url='https://www.youtube.com/watch?v=BaW_jenozKc';
  const yt={...sender(),url};
  navigation={url,documentId:'doc1'};
  const received=[];
  chrome.runtime.sendNativeMessage=async(host,request)=>{received.push(request);return {ok:true};};
  const mp3={type:'AKIS_YOUTUBE_DOWNLOAD',url,height:0,container:'mp3'};
  for(const audioBitrate of [320,256,128]) assert.equal((await message({...mp3,audioBitrate},yt)).ok,true);
  assert.equal((await message({...mp3,audioBitrate:192},yt)).ok,false);
  assert.equal((await message({...mp3,audioBitrate:320,height:720},yt)).ok,false);
  assert.equal((await message({...mp3,audioBitrate:320,height:720,container:'mp4'},yt)).ok,false);
  assert.equal((await message({...mp3,height:720,container:'mkv'},yt)).ok,true);
  assert.deepEqual(received.map(r=>[r.container,r.height,r.audioBitrate]),[['mp3',0,320],['mp3',0,256],['mp3',0,128],['mkv',720,0]]);
  navigation=null;
 });
 await check('YouTube Music çalan parçayı doğrular, seçenekleri önceden alır ve eski parçayı reddeder',async()=>{
  const first='BiyomSong01', second='BiyomSong02';
  const music=id=>'https://music.youtube.com/watch?v='+id;
  const from={...sender(0,'music-document'),url:music(first)};
  navigation={url:'https://music.youtube.com/',documentId:'music-document'};
  const pending=[];
  let id=first;
  const oldScripting=chrome.scripting;
  chrome.scripting={executeScript:async ({target,world})=>{
   assert.equal(target.documentIds[0],from.documentId);
   assert.equal(world,'MAIN');
   return [{frameId:0,result:{id,title:'Çalan parça',artist:'Sanatçı',artwork:'https://lh3.googleusercontent.com/cover'}}];
  }};
  chrome.runtime.sendNativeMessage=async (_host,request)=>{
   pending.push(request);
   return {ok:true,audioBitrates:[320,256,128],durationSeconds:201,mp3SourceBytes:42000,
     music:{title:'Parça',artist:'Sanatçı',album:'Albüm',year:2024,artwork:''},
     sourceAudio:[{container:'m4a',audioId:'140',codec:'AAC',bitrate:129,bytes:40000}]};
  };
  try {
   assert.equal(media.youtubePage(music(first)+'&list=abc'),music(first));
   assert.equal(media.youtubePage('https://music.youtube.com.evil.test/watch?v='+first),null);
   assert.equal(media.musicArtwork('https://example.test/cover'),'');
   assert.equal((await message({type:'AKIS_YOUTUBE_MUSIC_CURRENT'},from)).music.title,'Çalan parça');
   assert.equal((await message({type:'AKIS_YOUTUBE_FORMATS',url:music(first)},from)).ok,true);
   assert.equal(pending.filter(request=>request.action==='inspect-youtube').length,1);
   const request={type:'AKIS_YOUTUBE_DOWNLOAD',url:music(first),height:0,container:'m4a',audioId:'140'};
   assert.equal((await message(request,from)).ok,true);
   assert.equal(pending.at(-1).audioId,'140');
   assert.equal(pending.at(-1).sourceEstimate.sourceBytes,40000);
   assert.equal(pending.filter(request=>request.action==='inspect-youtube').length,1);
   const tags={title:'Parça',artist:'Sanatçı',album:'Albüm',year:2024,artwork:'https://lh3.googleusercontent.com/cover=w96-h96'};
   const tagged={...request,container:'mp3',audioId:'',audioBitrate:320,music:tags};
   assert.equal((await message(tagged,from)).ok,true);
   assert.deepEqual({...pending.at(-1).music},tags);
   assert.equal(pending.at(-1).sourceEstimate.sourceBytes,42000);
   assert.equal(pending.at(-1).sourceEstimate.durationSeconds,201);
   assert.equal(pending.at(-1).sourceEstimate.music.title,'Parça');
   assert.equal((await message({...request,music:tags},from)).ok,true);
   assert.equal(pending.at(-1).music,undefined);
   assert.equal((await message({...tagged,music:{...tags,artwork:'https://i.ytimg.com.evil.test/cover'}},from)).ok,true);
   assert.equal(pending.at(-1).music.artwork,'');
   assert.equal((await message({...request,videoId:'136'},from)).ok,false);
   assert.equal((await message({...request,audioId:'bad/format'},from)).ok,false);
   assert.equal((await message({...request,audioBitrate:128},from)).ok,false);
   id=second;
   assert.equal((await message({...request,url:music(second)},sender(0,'previous-document'))).ok,false);
   assert.equal((await message(request,from)).ok,false);
   assert.equal((await message({...request,url:music(second),sourceEstimate:{sourceBytes:10}},from)).ok,true);
   assert.equal(pending.at(-1).sourceEstimate,undefined);
  } finally { navigation=null;chrome.scripting=oldScripting; }
 });
 await check('Panelde ses ve altyazı işaretlenebilir ve otomatik altyazı etiketlenir',async()=>{
  class Element {
   constructor(tag){this.tag=tag;this.children=[];this.dataset={};this.events={};this.classList={add(){}};}
   append(...children){this.children.push(...children);}
   replaceChildren(...children){this.children=children;}
   get options(){return this.children;}
   setAttribute(){}
   addEventListener(type,handler){this.events[type]=handler;}
   querySelectorAll(){return [];}
  }
  const root=new Element('root');root.ownerDocument={createElement:tag=>new Element(tag)};
  const tr={id:'audio-tr',label:'Türkçe'}, en={id:'audio-en',label:'English'};
  const sub={id:'manual:tr',label:'Türkçe'}, auto={id:'auto:tr',label:'Türkçe',automatic:true};
  const group={id:'choices',audio:[tr,en],subtitles:[sub,auto,{id:'cea:s1',label:'CEA-708 SERVICE1',standaloneOnly:true}]};
  const option={height:1080,label:'1080p',videoId:'137',audioId:'audio-tr',trackGroup:group.id,defaultAudio:tr.id};
  let result;
  cards.createList(root,{send:async()=>({ok:true,options:['mp4','mkv'].map(container=>({...option,container})),trackGroups:[group]}),
   onDownload:request=>{result=request;}}).setSources([{youtube:true,url:'https://www.youtube.com/watch?v=BiyomSubs01'}]);
  await wait();
  const walk=node=>[node,...(node.children || []).flatMap(walk)];
  const bitratePanel=new Element('root');bitratePanel.ownerDocument=root.ownerDocument;
  cards.createList(bitratePanel,{send:async()=>({ok:true,audioBitrates:[320,256,128,192]}),
   onDownload:request=>{result=request;}}).setSources([{youtube:true,url:'https://www.youtube.com/watch?v=BiyomSubs01'}]);
  await wait();
  const audioChoices=walk(bitratePanel).filter(el=>el.className==='choice');
  assert.deepEqual(audioChoices.map(choice=>walk(choice).find(el=>el.className==='choice-quality').textContent),
   ['320 kbps','256 kbps','128 kbps']);
  audioChoices[2].events.click({});
  assert.equal(result.container,'mp3');
  assert.equal(result.audioBitrate,128);

  const elements=walk(root);
  assert.equal(elements.filter(el=>el.textContent==='Otomatik').length,1);
  const inputs=elements.filter(el=>el.tag==='input');
  assert.equal(inputs.length,4);
  assert.equal(inputs[0].checked,true);
  for (const input of inputs.slice(1)) {input.checked=true;input.events.change();}
  elements.find(el=>el.textContent==='Seçilenlerle MP4 indir').events.click({});
  assert.equal(result.container,'mp4');
  assert.deepEqual(visible(result.mediaTracks),{audio:['audio-tr','audio-en'],subtitles:['manual:tr','auto:tr']});

  // A slow secondary lookup must not hide the native card. Both cards retain their own download selection.
  const providerPanel=new Element('root');providerPanel.ownerDocument=root.ownerDocument;
  let finishSecondary;
  const secondary=new Promise(resolve=>{finishSecondary=resolve;});
  const native={height:720,label:'720p',container:'mp4',streamKey:'c'.repeat(64),trackGroup:'standalone'};
  const alternative={height:720,label:'720p',container:'mp4',videoId:'hls-v',audioId:'hls-a'};
  cards.createList(providerPanel,{send:({provider})=>provider==='biyom'?Promise.resolve({ok:true,options:[native],
   trackGroups:[{id:'standalone',audio:[tr],subtitles:[sub,{id:'cea:s1',label:'CEA-708 SERVICE1',standaloneOnly:true}]}]}):secondary,
   onDownload:request=>{result=request;}}).setSources([{stream:'HLS',url:'https://cdn.test/dual.m3u8'}]);
  await wait();
  assert.equal(walk(providerPanel).filter(el=>el.className==='choice-provider').length,4);
  finishSecondary({ok:true,options:[alternative]});
  await wait();
  const choices=walk(providerPanel).filter(el=>el.className==='choice');
  assert.deepEqual(choices.map(el=>walk(el).find(node=>node.className==='choice-provider').textContent),['Biyom','yt-dlp','Biyom','Biyom','Biyom']);
  choices[0].events.click({});assert.equal(result.streamKey,native.streamKey);
  choices[1].events.click({});assert.equal(result.videoId,alternative.videoId);
  choices[2].events.click({});assert.equal(result.container,'mka');assert.deepEqual(visible(result.mediaTracks.audio),[tr.id]);
  choices[3].events.click({});assert.equal(result.container,'srt');assert.deepEqual(visible(result.mediaTracks.subtitles),[sub.id]);
  choices[4].events.click({});assert.equal(result.container,'srt');assert.deepEqual(visible(result.mediaTracks.subtitles),['cea:s1']);

  const diagnostics=new Element('root');diagnostics.ownerDocument=root.ownerDocument;
  let nativeReply={ok:false,providerDiagnostic:'Yayın listesi alınamadı (HTTP 403).'};
  const diagnosticCards=cards.createList(diagnostics,{showProviderDiagnostic:true,onDownload:request=>{result=request;},
   send:async({provider})=>provider==='biyom'?nativeReply:{ok:true,options:[alternative]}});
  const hint=()=>walk(diagnostics).find(el=>el.className==='media-provider-diagnostic').textContent;
  diagnosticCards.setSources([{youtube:true,url:'https://www.youtube.com/watch?v=BiyomSubs01'}],'pending');
  await wait();assert.equal(hint(),'');
  diagnosticCards.setSources([{youtube:true,url:'https://www.youtube.com/watch?v=BiyomSubs01'}]);
  await wait();assert.match(hint(),/kayna|yayın listesi/i);
  const stream=[{stream:'HLS',url:'https://cdn.test/dual.m3u8'}];
  diagnosticCards.setSources(stream);
  await wait();assert.match(hint(),/HTTP 403/);
  nativeReply={ok:true,options:[{...native,container:'mkv'}]};
  diagnosticCards.reset();diagnosticCards.setSources(stream);
  await wait();assert.match(hint(),/MKV/);
  diagnosticCards.setSources([...stream,{subtitleId:'a'.repeat(64),videoUrl:'blob:https://site.test/test',label:'Türkçe'}]);
  const popupNodes=walk(diagnostics);
  assert.equal(popupNodes.filter(element=>element.tag==='h3').at(-1).textContent,'Altyazılar');
  popupNodes.find(element=>element.className==='choice' && walk(element).some(child=>child.textContent==='Türkçe')).events.click({});
  assert.equal(result.type,'AKIS_SUBTITLE_DOWNLOAD');
 });
 await check('YouTube çoklu ses ve otomatik altyazı seçimini MKV olarak iletir',async()=>{
  const url='https://www.youtube.com/watch?v=BiyomSubs01';
  const handled=[];
  chrome.runtime.sendNativeMessage=async(_host,request)=>{handled.push(request);return {ok:true,message:'eklendi'};};
  const frame={...sender(0,'captions'),url};
  navigation={url,documentId:'captions'};tabUrl=url;
  const request={type:'AKIS_YOUTUBE_DOWNLOAD',url,height:1080,container:'mkv',videoId:'137',audioId:'140-tr',
    mediaTracks:{audio:['140-tr','140-en'],subtitles:['manual:tr','auto:tr']}};
  try {
   assert.equal((await message(request,frame)).ok,true);
   assert.deepEqual(visible(handled[0].mediaTracks),request.mediaTracks);
   assert.equal((await message({...request,container:'mp4'},frame)).ok,true);
   assert.equal((await message({...request,mediaTracks:{audio:['a','a'],subtitles:[]}},frame)).ok,false);
   assert.equal(handled.length,2);
  } finally {navigation=null;tabUrl='https://site.test/page';}
 });
 await check('HLS/DASH yalnızca gözlendiği video çerçevesinden aktarılır',async()=>{
  const url='https://cdn.test/playlist.mpd';
  const received=[];
  chrome.runtime.sendNativeMessage=async(host,request)=>{received.push(request);return {ok:true};};
  handlers.headers({tabId:7,frameId:0,documentId:'doc1',type:'xmlhttprequest',method:'GET',statusCode:200,url,
    responseHeaders:[{name:'Content-Type',value:'application/dash+xml'}]});
  await new Promise(r=>setImmediate(r));
  const list=await message({type:'AKIS_RESOLVE',url:'blob:x'});
  assert.equal(list.streams[0].stream,'DASH');
  assert.equal((await message({type:'AKIS_STREAM_FORMATS',url},sender(1))).ok,false);
  assert.equal((await message({type:'AKIS_STREAM_FORMATS',url})).ok,true);
  const request={type:'AKIS_STREAM_DOWNLOAD',url,height:720,container:'mp4',videoId:'v-1',audioId:'a-1'};
  assert.equal((await message({...request,videoId:'best[height>0]'})).ok,false);
  assert.equal((await message(request)).ok,true);
  assert.deepEqual(received.map(r=>r.action),['inspect-stream','download-stream']);
  assert.equal(received[0].sourcePage,'https://site.test/');
  assert.equal(received[1].mime,'application/dash+xml');
  const streamKey='f'.repeat(64);
  assert.equal((await message({...request,streamKey})).ok,false);
  assert.equal((await message({...request,videoId:'',audioId:'',streamKey:'invalid'})).ok,false);
  assert.equal((await message({...request,videoId:'',audioId:'',streamKey})).ok,true);
  assert.equal(received.at(-1).streamKey,streamKey);
 });
 await check('Araç çubuğunda HLS ve DASH ayrı belge ve çerçevelerden güvenli aktarılır',async()=>{
  const hls='https://cdn.test/hls?id=3',dash='https://cdn.test/fixture.mpd',stale='https://cdn.test/old.m3u8';
  frames=[{frameId:0,documentId:'fixture-top',url:'https://site.test/'},
    {frameId:2,documentId:'fixture-inner',url:'https://embed.test/player',documentLifecycle:'active'}];
  const observe=(url,frameId,documentId,mime)=>handlers.headers({tabId:7,frameId,documentId,type:'xmlhttprequest',
    method:'GET',statusCode:200,url,responseHeaders:[{name:'Content-Type',value:mime}]});
  const received=[];
  chrome.runtime.sendNativeMessage=async(host,request)=>{received.push(request);return {ok:true,options:[{height:720}]};};
  try {
    observe(hls,2,'fixture-inner','application/vnd.apple.mpegurl');
    observe(dash,0,'fixture-top','application/dash+xml');
    observe(stale,2,'old-document','application/vnd.apple.mpegurl');
    await wait();
    const result=await message({type:'AKIS_TAB_SOURCES',tabId:7},popup);
    assert.deepEqual(Array.from(result.candidates,m=>m.url).sort(),[dash,hls].sort());
    const inspect={type:'AKIS_STREAM_FORMATS',tabId:7,frameId:2,documentId:'fixture-inner',url:hls};
    assert.equal((await message({...inspect,url:stale},popup)).ok,false);
    assert.equal((await message({...inspect,documentId:'old-document'},popup)).ok,false);
    assert.equal((await message({...inspect,provider:'biyom'},popup)).ok,true);
    assert.equal((await message({...inspect,provider:'yt-dlp'},popup)).ok,true);
    assert.equal((await message({...inspect,provider:'unknown'},popup)).ok,false);
    assert.equal((await message({...inspect,type:'AKIS_STREAM_DOWNLOAD',height:720,container:'mp4',videoId:'v-1'},popup)).ok,true);
    const iframe=received.filter(request=>request.url===hls);
    assert.deepEqual(iframe.map(r=>r.action),['inspect-stream','inspect-stream','download-stream']);
    assert.deepEqual(iframe.slice(0,2).map(request=>request.provider).sort(),['biyom','yt-dlp']);
    for (const request of iframe) assert.equal(request.sourcePage,'https://embed.test/player');
    assert.deepEqual(received.filter(request=>request.url===dash).map(request=>request.provider).sort(),['biyom','yt-dlp']);
    assert.ok(received.every(request=>request.url!==stale));
  } finally {frames=[];}
 });
 await check('HLS ana listesi tıklamadan okunur ve yalnızca doğrulanan alt listeler gruplanır',async()=>{
  const master='https://cdn.test/hls/master.m3u8', video='https://cdn.test/hls/index-720.m3u8?token=real';
  const audio='https://cdn.test/hls/audio/tr.m3u8', other='https://cdn.test/hls/index-720.m3u8?token=other';
  hlsBodies.set(master,[
    '#EXTM3U','#EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID="sound",NAME="Türkçe, stereo",LANGUAGE="tr",DEFAULT=YES,URI="audio/tr.m3u8"',
    '#EXT-X-STREAM-INF:BANDWIDTH=1000000,RESOLUTION=640x360,CODECS="avc1.42e01e,mp4a.40.2"','low.m3u8',
    '#EXT-X-STREAM-INF:BANDWIDTH=3200000,RESOLUTION=1280x720,FRAME-RATE=25,CODECS="avc1.64001f,mp4a.40.2",AUDIO="sound"',
    'index-720.m3u8?token=real',''
  ].join('\n'));
  const frame={frameId:4,documentId:'hls-fast',url:'https://site.test/player',documentLifecycle:'active'};
  const from=sender(frame.frameId,frame.documentId);
  const observe=url=>handlers.headers({tabId:7,frameId:from.frameId,documentId:from.documentId,url,type:'xmlhttprequest',
    method:'GET',statusCode:200,responseHeaders:[{name:'Content-Type',value:'application/vnd.apple.mpegurl'}]});
  const received=[];
  chrome.runtime.sendNativeMessage=async(host,request)=>{received.push(request);return {ok:true,message:'eklendi'};};
  frames=[frame];
  try {
    observe(master);await wait();await wait();
    assert.ok(hlsReads.some(({url,options})=>url===master && options.credentials==='omit' && options.redirect==='error'));
    for (const child of [video,audio,other]) observe(child);
    await wait();await wait();
    const sources=(await message({type:'AKIS_TAB_SOURCES',tabId:7},popup)).candidates;
    assert.deepEqual(Array.from(sources,source=>source.url),[master,other]);
    assert.equal(sources[0].hlsMaster,true);
    assert.equal(sources[0].children.length,2);
    const formats=await message({type:'AKIS_STREAM_FORMATS',url:master,provider:'biyom'},from);
    const best=formats.options.find(option=>option.container==='mp4');
    assert.equal(best.height,720);assert.equal(best.label,'720p · 25 FPS · H.264 · Türkçe ses');
    assert.ok(received.every(request=>request.url!==video && request.url!==audio));
    assert.deepEqual(received.filter(request=>request.url===master).map(request=>request.provider),['yt-dlp']);
    assert.deepEqual(received.filter(request=>request.url===other && request.action==='inspect-stream')
      .map(request=>request.provider).sort(),['biyom','yt-dlp']);
    const selection={type:'AKIS_STREAM_DOWNLOAD',url:master,height:720,container:'mp4',videoPlaylist:video,audioPlaylist:audio};
    assert.equal((await message({...selection,videoPlaylist:other},from)).ok,false);
    assert.equal((await message(selection,from)).ok,true);
    const handoffs=received.filter(request=>request.url===master && request.action==='download-stream');
    assert.equal(handoffs.length,1);
    assert.equal(handoffs[0].hlsVideoPlaylist,video);assert.equal(handoffs[0].hlsAudioPlaylist,audio);
  } finally {frames=[];hlsBodies.clear();}
 });
 await check('HLS MP4 kartına aynı oynatıcının altyazısını ekler ve değişen adresi reddeder',async()=>{
  const url='https://cdn.test/page-captions.m3u8', caption='https://cdn.test/caption.vtt';
  const from=sender(11,'page-captions');
  frames=[{frameId:11,documentId:'page-captions',url:from.url}];
  const player={url,subtitles:[{url:caption,label:'Türkçe',language:'tr'}]};
  playerSources.set(11,{items:[player]});
  const streamKey='a'.repeat(64), received=[];
  chrome.runtime.sendNativeMessage=async(host,request)=>{
    received.push(request);
    return {ok:true,options:[{height:720,container:'mp4',streamKey}]};
  };
  try {
    handlers.headers({tabId:7,frameId:11,documentId:'page-captions',type:'xmlhttprequest',method:'GET',
      statusCode:200,url,responseHeaders:[{name:'Content-Type',value:'application/vnd.apple.mpegurl'}]});
    await wait();
    const result=await message({type:'AKIS_STREAM_FORMATS',url,provider:'biyom'},from);
    const track=result.trackGroups[0].subtitles[0];
    assert.equal(track.label,'Türkçe');assert.equal(track.url,undefined);
    const request={type:'AKIS_STREAM_DOWNLOAD',url,height:720,container:'mp4',streamKey,
      mediaTracks:{audio:[],subtitles:[track.id]}};
    assert.equal((await message(request,from)).ok,true);
    assert.equal(received.at(-1).mediaTracks.external[0].url,caption);
    player.subtitles=[{url:'https://cdn.test/changed.vtt'}];
    assert.equal((await message(request,from)).ok,false);
  } finally {frames=[];playerSources.clear();}
 });
 await check('Yalnız oynatılan videonun etkin ve tamamlanmış altyazısı SRT olarak aktarılır',async()=>{
  const videoUrl='blob:https://site.test/current-video', from=sender(12,'observed-sub');
  const player={url:videoUrl,activeSubtitles:[{label:'Türkçe',language:'tr',started:Date.now()}]};
  frames=[{frameId:12,documentId:from.documentId,url:from.url}];playerSources.set(12,{items:[player]});
  const observe=(url,statusCode=200,documentId=from.documentId)=>handlers.subtitleCompleted({tabId:7,frameId:12,documentId,url,statusCode,method:'GET',
   responseHeaders:[{name:'Content-Type',value:'text/vtt'},{name:'Content-Length',value:'240'}]});
  const captured=[];chrome.runtime.sendNativeMessage=async(_host,request)=>{captured.push(request);return {ok:true};};
  try {
   observe('https://cdn.test/other.tr.vtt',200,'another-document');
   observe('https://cdn.test/incomplete.tr.vtt',206);
   observe('https://cdn.test/seg-1.vtt');
   await wait();
   assert.equal((await message({type:'AKIS_RESOLVE',url:videoUrl},from)).subtitles.length,0);
   observe('https://cdn.test/caption.tr.vtt');await wait();
   const result=await message({type:'AKIS_RESOLVE',url:videoUrl},from);
   assert.equal(result.subtitles.length,1);assert.equal(result.subtitles[0].label,'Türkçe');
   assert.equal(result.subtitles[0].entry,undefined);
   assert.equal((await message({type:'AKIS_TAB_SOURCES',tabId:7},popup)).subtitles.length,1);
   const request={type:'AKIS_SUBTITLE_DOWNLOAD',videoUrl,subtitleId:result.subtitles[0].subtitleId};
   assert.equal((await message(request,from)).ok,true);
   assert.equal(captured[0].action,'download-subtitle');assert.equal(captured[0].subtitleBytes,240);
   assert.equal(captured[0].url,'https://cdn.test/caption.tr.vtt');
   player.activeSubtitles=[];
   assert.equal((await message(request,from)).ok,false);
  }finally{frames=[];playerSources.clear();handlers.removed(7);await wait();}
 });
 await check('Eksik çözünürlüklü HLS ana listesi yerel çözümleyicide tamamlanır',async()=>{
  const url='https://cdn.test/partial-quality/master.m3u8', selected='https://cdn.test/partial-quality/high.m3u8';
  hlsBodies.set(url,[
    '#EXTM3U','#EXT-X-STREAM-INF:BANDWIDTH=500000,RESOLUTION=640x360,CODECS="avc1.42e01e"','low.m3u8',
    '#EXT-X-STREAM-INF:BANDWIDTH=1300000,CODECS="avc1.42e01e"', 'high.m3u8'
  ].join('\n'));
  const from=sender(3,'partial-quality');
  frames=[{frameId:3,documentId:'partial-quality',url:from.url}];
  const requests=[];
  chrome.runtime.sendNativeMessage=async(host,request)=>{
    requests.push(request);
    return {ok:true,options:[{height:720,container:'mp4',streamKey:'d'.repeat(64)}]};
  };
  try {
    handlers.headers({tabId:7,frameId:3,documentId:'partial-quality',type:'xmlhttprequest',method:'GET',
      statusCode:200,url,responseHeaders:[{name:'Content-Type',value:'application/vnd.apple.mpegurl'}]});
    await wait();
    playerSources.set(3,{items:[{url:selected,height:720}]});
    const list=await message({type:'AKIS_TAB_SOURCES',tabId:7},popup);
    assert.equal(list.candidates[0].playerMatch,true);
    assert.equal(list.candidates[0].height,undefined);
    const formats=await message({type:'AKIS_STREAM_FORMATS',url,provider:'biyom'},from);
    assert.equal(formats.options[0].height,720);
    assert.equal(formats.options[0].streamKey,'d'.repeat(64));
    assert.equal(requests.filter(request=>request.action==='inspect-stream' && request.provider==='biyom').length,1);
  } finally {frames=[];hlsBodies.clear();playerSources.clear();}
 });
 await check('Araç çubuğu çözünürlüğü yalnızca kaynak adresi oynatıcıyla aynıysa gösterir',async()=>{
   const from=sender(5,'read-dimensions'), played='https://cdn.test/cur.mp4', other='https://cdn.test/other.mp4';
   frames=[{frameId:5,documentId:'read-dimensions',url:from.url}];
   try {
     for (const url of [played,other])
       handlers.headers({tabId:7,frameId:5,documentId:'read-dimensions',type:'media',method:'GET',statusCode:200,url,
         responseHeaders:[{name:'Content-Type',value:'video/mp4'}]});
     playerSources.set(5,{items:[{url:played,height:480},{url:'https://cdn.test/unobserved.mp4',height:720}]});
     await wait();
     const {candidates}=await message({type:'AKIS_TAB_SOURCES',tabId:7},popup);
     assert.equal(candidates.length,2);
     assert.equal(candidates.find(source=>source.url===played).height,480);
     assert.equal(candidates.find(source=>source.url===other).height,undefined);
   } finally {frames=[];playerSources.clear();}
 });
 await check('Aynı belgedeki iki video, ilan edilen alternatif kaynaklar ve reklamı ayırma',async()=>{
   const main='https://cdn.test/movie/main.mp4', alternative='https://cdn.test/movie/alternative.webm';
   const ad='https://ads.test/preroll.mp4', dash='https://cdn.test/reel.mpd', blob='blob:https://site.test/player-two';
   const from=sender(11,'two-players');
   frames=[{frameId:11,documentId:'two-players',url:from.url}];
   try {
     for(const [url,type] of [[main,'video/mp4'],[ad,'video/mp4'],[dash,'application/dash+xml']])
       handlers.headers({tabId:7,frameId:11,documentId:from.documentId,type:'media',method:'GET',statusCode:200,url,
         responseHeaders:[{name:'Content-Type',value:type}]});
     playerSources.set(11,{items:[{url:main,height:720,alternatives:[{url:alternative,mime:'video/webm'}]},{url:blob}]});
     await wait();
     const own=await message({type:'AKIS_RESOLVE',url:main,alternatives:[{url:alternative,mime:'video/webm'}],
       otherSources:[{url:ad},{url:blob}],multiple:true},from);
     assert.deepEqual(Array.from(own.candidates,item=>item.url).sort(),[main,alternative].sort());
     assert.equal(own.streams.length,0);
     const unidentified=await message({type:'AKIS_RESOLVE',url:blob,alternatives:[],otherSources:[{url:main}],multiple:true},from);
     assert.equal(unidentified.candidates.length,0);
     assert.equal(unidentified.streams.length,0);
     const toolbar=await message({type:'AKIS_TAB_SOURCES',tabId:7},popup);
     assert.equal(toolbar.candidates.find(item=>item.url===main).playerMatch,true);
     assert.equal(toolbar.candidates.find(item=>item.url===ad).playerMatch,false);
     assert.equal(toolbar.candidates.find(item=>item.url===dash).stream,'DASH');
     assert.equal((await message({type:'AKIS_DOWNLOAD',tabId:7,frameId:11,documentId:'old-player',url:main,mime:'video/mp4'},popup)).ok,false);
   } finally {frames=[];playerSources.clear();}
 });
 await check('Genel MIME manifesti tanınır, tek CMAF parçası elenir ve 206 toplamı korunur',async()=>{
   const main='https://cdn.test/check/complete', fragment='https://cdn.test/check/opaque',
     playlist='https://cdn.test/check/manifest';
   const from=sender(12,'boundary-fixture');
   frames=[{frameId:12,documentId:from.documentId,url:from.url}];
   hlsBodies.set(fragment,Buffer.from([0,0,0,8,115,116,121,112,0,0,0,8,109,111,111,102]));
   hlsBodies.set(playlist,'#EXTM3U\n#EXT-X-TARGETDURATION:6\n#EXTINF:6,\nfile.ts\n#EXT-X-ENDLIST\n');
   const observe=(url,type,statusCode,responseHeaders,requestType='xmlhttprequest')=>handlers.headers({
     tabId:7,frameId:12,documentId:from.documentId,url,statusCode,method:'GET',type:requestType,
     responseHeaders:[{name:'Content-Type',value:type},...responseHeaders]});
   try {
     observe(fragment,'video/mp4',200,[]);
     observe(playlist,'application/octet-stream',200,[]);
     observe(main,'binary/octet-stream',206,[{name:'Content-Disposition',value:'inline; filename="complete.mp4"'},
       {name:'Content-Length',value:'10'},{name:'Content-Range',value:'bytes 0-9/180000'}],'media');
     await wait();
     const toolbar=await message({type:'AKIS_TAB_SOURCES',tabId:7},popup);
     assert.equal(toolbar.candidates.find(item=>item.url===playlist).stream,'HLS');
     assert.equal(toolbar.candidates.find(item=>item.url===main).size,180000);
     assert.ok(toolbar.candidates.every(item=>item.url!==fragment));
     assert.equal((await message({type:'AKIS_RESOLVE',url:fragment,mime:'video/mp4',alternatives:[],multiple:false},from)).direct,null);
     assert.equal((await message({type:'AKIS_DOWNLOAD',url:fragment,mime:'video/mp4'},from)).ok,false);
     const sampled=hlsReads.filter(item=>[fragment,playlist].includes(item.url)&&item.options?.headers?.Range==='bytes=0-4095');
     assert.equal(sampled.length,2);
     assert.ok(sampled.every(item=>item.options.credentials==='omit'&&item.options.redirect==='error'));
   } finally {frames=[];hlsBodies.delete(fragment);hlsBodies.delete(playlist);}
 });
 await check('MP4 Referer yalnızca gözlenen istek ve doğru belge için aktarılır',async()=>{
  const url='https://cdn.test/private.mp4', referer='https://video.test/vod/5';
  const source=sender(3,'ref-doc');
  handlers.sendHeaders({tabId:7,frameId:3,documentId:'ref-doc',url,requestId:'with-ref',method:'GET',
    requestHeaders:[{name:'Referer',value:referer},{name:'Cookie',value:'fixture=private'}]});
  handlers.headers({tabId:7,frameId:3,documentId:'ref-doc',url,requestId:'with-ref',method:'GET',statusCode:206,
    responseHeaders:[{name:'Content-Type',value:'video/mp4'}]});
  await wait();
  const requests=[];
  chrome.runtime.sendNativeMessage=async(host,request)=>{requests.push(request);return {ok:true};};
  const outgoing={type:'AKIS_DOWNLOAD',url,mime:'video/mp4',referer:'https://fake.test/',cookie:'forged'};
  await message(outgoing,source);
  await message(outgoing,sender(3,'other-doc'));
  await message({...outgoing,url:'https://cdn.test/other.mp4'},source);
  const visible=await message({type:'AKIS_RESOLVE',url,mime:'video/mp4'},source);
  assert.equal(visible.direct.referer,undefined);
  assert.deepEqual(requests.map(request=>request.referer),[referer,undefined,undefined]);
  assert.ok(requests.every(request=>request.cookie===undefined));
 });
 await check('YouTube araç çubuğu seçenekleri yalnızca sekmedeki güncel videoyu kabul eder',async()=>{
  const player='https://www.youtube.com/watch?v=BaW_jenozKc';
  const received=[];
  tabUrl=player;
  chrome.runtime.sendNativeMessage=async(host,request)=>{received.push(request);return {ok:true};};
  try {
    const request={type:'AKIS_YOUTUBE_FORMATS',tabId:7,url:player};
    assert.equal((await message({...request,url:'https://www.youtube.com/watch?v=dQw4w9WgXcQ'},popup)).ok,false);
    assert.equal((await message(request,popup)).ok,true);
    assert.equal((await message({...request,type:'AKIS_YOUTUBE_DOWNLOAD',container:'mp3',height:0,audioBitrate:320},popup)).ok,true);
    assert.deepEqual(received.map(item=>item.action),['inspect-youtube','download-youtube']);
  } finally {tabUrl='https://site.test/page';}
 });
 await check('YouTube açılır açılmaz sorgulanır, panel ve uzantı menüsü aynı sonucu kullanır',async()=>{
  const first='https://www.youtube.com/watch?v=aqz-KE-bpKQ';
  const second='https://www.youtube.com/watch?v=aYsgsSo1aow';
  const tabId=42;
  let resolveFirst;
  const running=new Promise(resolve=>{resolveFirst=resolve;});
  const received=[];
  const firstResult={ok:true,options:[{height:1080,label:'1080p',container:'mp4'}],audioBitrates:[320,256]};
  const nextResult={ok:true,options:[{height:360,label:'360p',container:'mp4'}]};
  chrome.runtime.sendNativeMessage=async(host,request)=>{
    received.push(request.url);
    return request.url===first ? running : nextResult;
  };
  try {
    navigation={url:first,documentId:'warm-youtube'};
    tabUrl=first;
    handlers.committed({tabId,url:first,documentLifecycle:'prerender'});
    await wait();
    assert.equal(received.length,0);
    handlers.committed({tabId,url:first,documentLifecycle:'active'});
    await wait();
    assert.deepEqual(received,[first]);
    const yt={...sender(0,'warm-youtube'),tab:{id:tabId},url:first};
    const panel=message({type:'AKIS_YOUTUBE_FORMATS',url:first},yt);
    const toolbar=message({type:'AKIS_YOUTUBE_FORMATS',tabId,url:first},popup);
    await wait();
    assert.deepEqual(received,[first]);
    resolveFirst(firstResult);
    assert.equal((await panel).options[0].height,1080);
    assert.equal((await toolbar).audioBitrates[0],320);
    await wait();
    const restarted=await vm.runInContext("AkisQualityCache.create(() => { throw Error('Native lookup repeated'); },chrome.storage.session).get('42:youtube',{action:'inspect-youtube',url:"+JSON.stringify(first)+"},true)",worker);
    assert.equal(restarted.options[0].height,1080);
    navigation={url:second,documentId:'warm-youtube'};
    tabUrl=second;
    handlers.history({tabId,url:second,documentLifecycle:'active'});
    await wait();
    assert.deepEqual(received,[first,second]);
    assert.equal((await message({type:'AKIS_YOUTUBE_FORMATS',url:first},yt)).ok,false);
    assert.equal((await message({type:'AKIS_YOUTUBE_FORMATS',tabId,url:second},popup)).options[0].height,360);
    assert.deepEqual(received,[first,second]);
    handlers.removed(tabId);
    await wait();
    assert.ok(!memory['akis-quality-cache-v9'].some(([key])=>key.startsWith('42:')));
  } finally {resolveFirst(firstResult);navigation=null;tabUrl='https://site.test/page';}
 });
 await check('Başarısız arka plan sorgusu menüden yeniden denenebilir',async()=>{
  const url='https://www.youtube.com/watch?v=Ye8mB6VsUHw';
  const tabId=43;
  const attempts=[];
  chrome.runtime.sendNativeMessage=async(host,request)=>{
    attempts.push(request);
    return attempts.length===1 ? {ok:false,message:'Geçici hata'} : {ok:true,options:[{height:720}]};
  };
  try {
    tabUrl=url;
    handlers.committed({tabId,url});
    await wait();
    assert.equal(attempts.length,1);
    const retry=await message({type:'AKIS_YOUTUBE_FORMATS',tabId,url},popup);
    assert.equal(retry.options[0].height,720);
    assert.equal(attempts.length,2);
  } finally {tabUrl='https://site.test/page';handlers.removed(tabId);}
 });
 await check('Yavaş arka plan sorgusu panelden gelen isteğin başlamasını engellemez',async()=>{
  const seen=[];
  let release;
  const slow=new Promise(done=>{release=done;});
  const result={ok:true,options:[{height:720}]};
  const cache=worker.AkisQualityCache.create(request=>{
    seen.push(request.url);
    return request.url==='https://cdn.test/slow.mpd' ? slow : result;
  },null);
  const source=url=>({action:'inspect-stream',url:'https://cdn.test/'+url+'.mpd'});
  const first=cache.get('53:0:page',source('slow'));
  const queued=cache.get('53:0:page',source('next'));
  await wait();
  assert.deepEqual(seen,['https://cdn.test/slow.mpd']);
  const manual=await cache.get('53:0:page',source('selected'),true);
  assert.equal(manual.ok,true);
  assert.deepEqual(seen,['https://cdn.test/slow.mpd','https://cdn.test/selected.mpd']);
  release(result);
  assert.equal((await first).ok,true);
  assert.equal((await queued).ok,true);
  assert.deepEqual(seen,['https://cdn.test/slow.mpd','https://cdn.test/selected.mpd','https://cdn.test/next.mpd']);
 });
 await check('Sayfa toplu aktarımında geçerli benzersiz HTTP adresleri gider',async()=>{
  pageFiles={links:['https://site.test/a.pdf','https://site.test/a.pdf#dup','file:///C:/tmp','https://site.test/b.zip']};
  const received=[];
  chrome.runtime.sendNativeMessage=async(host,request)=>{received.push(request);return {ok:true};};
  const result=await message({type:'AKIS_OFFER_PAGE_FILES',tabId:7},popup);
  assert.equal(result.ok,true);
  assert.equal(received.length,1);
  assert.equal(received[0].action,'offer-batch');
  assert.deepEqual(Array.from(received[0].links),['https://site.test/a.pdf','https://site.test/b.zip']);
 });
 await check('Content-Disposition başlığı olmadan dosya GET isteğini tanıma ve varsayılan otomatik öneri',async()=>{
  const url='https://site.test/kilavuz.pdf';
  takeover=undefined;
  downloads.set(15,{...example(),url,filename:'kilavuz.pdf'});
  handlers.headers({tabId:7,type:'main_frame',method:'GET',statusCode:200,url,
   initiator:'https://site.test',responseHeaders:[{name:'Content-Type',value:'application/pdf'}]});
  await wait();operations.length=0;
  chrome.runtime.sendNativeMessage=async(host,request)=>{
   assert.equal(request.url,url);operations.push('offer');return {ok:true};
  };
  const result=await vm.runInContext('handoffBrowserDownload(15,true)',worker);
  assert.equal(result.ok,true);
  assert.deepEqual(operations,['pause','offer','cancel']);
 });
 await check('Gizli indirme ayrı çalışanda aktarılır ve ortak oturumda iz bırakmaz',async()=>{
  const storedBefore=JSON.stringify(memory);
  const received=[];
  chrome.runtime.sendNativeMessage=async(host,request)=>{received.push(request);return {ok:true,message:'eklendi'};};
  const privateChrome={...chrome,extension:{inIncognitoContext:true}};
  const privateWorker=vm.createContext({chrome:privateChrome,URL,crypto:require('node:crypto').webcrypto,console,Date,Map,Set,TextEncoder,setTimeout});
  privateWorker.importScripts=(...scripts)=>scripts.forEach(script=>vm.runInContext(fs.readFileSync(path.join(folder,script),'utf8'),privateWorker));
  vm.runInContext(fs.readFileSync(path.join(folder,'background.js'),'utf8'),privateWorker);
  const url='https://site.test/private-archive.zip';
  const item={...example(),id:51,url,incognito:false,referrer:'https://site.test/private'};
  downloads.set(item.id,item);
  downloads.set(52,{...example(),id:52,incognito:true});
  assert.equal((await vm.runInContext('listBrowserDownloads()',privateWorker)).length,0);
  await vm.runInContext(`rememberAttachment({url:${JSON.stringify(url)},method:'GET',type:'main_frame',statusCode:200,initiator:'https://site.test'})`,privateWorker);
  handlers.created({...item,incognito:true});
  await wait();
  assert.equal(received.length,1);
  assert.equal(received[0].url,url);
  assert.equal(received[0].sourcePage,'');
  assert.equal(received[0].cookie,'');
  assert.equal(downloads.get(item.id).state,'interrupted');
  assert.equal(JSON.stringify(memory),storedBefore);
 });
 await check('Firefox aynı arka planda gizli dosyaları normal listeden ve önbellekten ayırır',async()=>{
  const storedBefore=JSON.stringify(memory);
  const ff={...chrome,runtime:{...chrome.runtime,getURL:p=>'moz-extension://fixture/'+p}};
  const ffWorker=vm.createContext({chrome:ff,URL,crypto:require('node:crypto').webcrypto,console,Date,Map,Set,TextEncoder,setTimeout});
  ffWorker.importScripts=(...scripts)=>scripts.forEach(script=>vm.runInContext(fs.readFileSync(path.join(folder,script),'utf8'),ffWorker));
  vm.runInContext(fs.readFileSync(path.join(folder,'background.js'),'utf8'),ffWorker);
  const url='https://site.test/firefox-private.zip';
  const item={...example(),id:88,url,incognito:true,referrer:'https://site.test/private'};
  const regular={...example(),id:89,url,incognito:false};
  downloads.set(item.id,item);
  downloads.set(regular.id,regular);
  const received=[];
  ff.runtime.sendNativeMessage=async(host,request)=>{received.push(request);return {ok:true,message:'eklendi'};};
  const visible=await vm.runInContext('listBrowserDownloads(false)',ffWorker);
  assert.ok(!visible.some(entry=>entry.id===88));
  assert.deepEqual(Array.from(await vm.runInContext('listBrowserDownloads(true)',ffWorker),entry=>entry.id).includes(89),false);
  const wrongWindow=await vm.runInContext('handoffBrowserDownload(88,false,"",false)',ffWorker);
  assert.equal(wrongWindow.ok,false);
  await vm.runInContext(`rememberAttachment({url:${JSON.stringify(url)},incognito:true,method:'GET',type:'main_frame',statusCode:200})`,ffWorker);
  assert.equal((await vm.runInContext('handoffBrowserDownload(89,true)',ffWorker)).ok,false);
  assert.equal((await vm.runInContext('automaticHandoff(88)',ffWorker)).ok,true);
  assert.equal(received.length,1);
  assert.equal(received[0].sourcePage,'');
  assert.equal(downloads.get(88).state,'interrupted');
  assert.deepEqual(await vm.runInContext('lastBrowserHandoff(false)',ffWorker),
    memory['biyom-last-file-handoff']?.message ?? '');
  assert.equal(JSON.stringify(memory),storedBefore);
 });
 console.log('SONUÇ: '+passed+' test başarılı.');
})().catch(e=>{console.error(e);process.exitCode=1;});



