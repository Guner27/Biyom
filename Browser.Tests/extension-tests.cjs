const fs = require('node:fs'), vm = require('node:vm'), assert = require('node:assert/strict'), path = require('node:path');
const folder = path.resolve(__dirname,'../Eklenti');
let passed=0;
function test(name,fn) { fn(); passed++; console.log('PASS '+name); }
const context = vm.createContext({URL});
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
const manifest=JSON.parse(fs.readFileSync(path.join(folder,'manifest.json'),'utf8'));
test('Manifest V3 ve gerekli en az izinler',()=> {
 assert.equal(manifest.manifest_version,3); assert.equal(manifest.content_scripts[0].all_frames,true);
 assert.equal(manifest.permissions.includes('cookies'),false); assert.equal(manifest.permissions.includes('webRequestBlocking'),false);
});
const handlers={}, memory={}, calls=[], downloads=new Map(), operations=[];
let takeover=false, allowCookies=false, navigation=null, pageFiles=null;
const chrome={
  extension:{inIncognitoContext:false},
 runtime:{id:'test-id',getURL:p=>'chrome-extension://test-id/'+p,
 onMessage:{addListener:fn=>handlers.message=fn},sendNativeMessage:async(host,request)=>{calls.push({host,request});return {ok:true,message:'eklendi'};}},
  tabs:{onRemoved:{addListener:fn=>handlers.removed=fn},sendMessage:async(tabId,message)=> message?.type==='AKIS_SCAN_PAGE_FILES' ? pageFiles : undefined,get:async()=>({url:'https://site.test/page'})},
 contextMenus:{onClicked:{addListener:fn=>handlers.context=fn}},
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
 webNavigation:{getFrame:async()=>navigation},
 webRequest:{onHeadersReceived:{addListener:fn=>{const previous=handlers.headers;handlers.headers=details=>{previous?.(details);fn(details);};}},onBeforeRequest:{addListener:fn=>handlers.before=fn}}
};
const worker=vm.createContext({chrome,URL,crypto:require('node:crypto').webcrypto,console,Date,Map,Set,TextEncoder,setTimeout});
worker.importScripts=(...scripts)=>scripts.forEach(script=>vm.runInContext(fs.readFileSync(path.join(folder,script),'utf8'),worker));
vm.runInContext(fs.readFileSync(path.join(folder,'background.js'),'utf8'),worker);
const sender=(frame=0,doc='doc1')=>({id:'test-id',tab:{id:7},frameId:frame,documentId:doc,url:'https://site.test/'});
function message(request,from=sender()) { return new Promise(resolve=>{const async=handlers.message(request,from,resolve);if(!async)resolve(null);}); }
(async()=> {
 async function check(name,fn){await fn();passed++;console.log('PASS '+name);}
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
 await check('YouTube MP3 iki bit hızını iletir ve geçersiz karışık seçimi engeller',async()=>{
  const url='https://www.youtube.com/watch?v=BaW_jenozKc';
  const yt={...sender(),url};
  navigation={url,documentId:'doc1'};
  const received=[];
  chrome.runtime.sendNativeMessage=async(host,request)=>{received.push(request);return {ok:true};};
  const mp3={type:'AKIS_YOUTUBE_DOWNLOAD',url,height:0,container:'mp3'};
  for(const audioBitrate of [320,256]) assert.equal((await message({...mp3,audioBitrate},yt)).ok,true);
  assert.equal((await message({...mp3,audioBitrate:128},yt)).ok,false);
  assert.equal((await message({...mp3,audioBitrate:320,height:720},yt)).ok,false);
  assert.equal((await message({...mp3,audioBitrate:320,height:720,container:'mp4'},yt)).ok,false);
  assert.equal((await message({...mp3,height:720,container:'mkv'},yt)).ok,true);
  assert.deepEqual(received.map(r=>[r.container,r.height,r.audioBitrate]),[['mp3',0,320],['mp3',0,256],['mkv',720,0]]);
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
  assert.equal(received[1].mime,'application/dash+xml');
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
 console.log('SONUÇ: '+passed+' test başarılı.');
})().catch(e=>{console.error(e);process.exitCode=1;});



