/* Present the same download cards in the player panel and in the toolbar menu. */
(() => {
  const videoTypes = {'video/mp4':'mp4','video/webm':'webm','video/ogg':'ogg','video/x-matroska':'mkv'};
  const formatOrder = ['mp4','mkv','webm','ogg'];
  const engineDescriptions = {
    'biyom':'İndirme Sağlayıcısı · Biyom',
    'biyom-first':'İndirme Sağlayıcısı · Öncelikle Biyom, gerekirse yt-dlp',
    'yt-dlp':'İndirme Sağlayıcısı · yt-dlp'
  };
  const number = new Intl.NumberFormat('tr-TR',{maximumFractionDigits:2});
  const styles = `
    .media-cards{min-width:0}
    .media-cards [hidden]{display:none!important}
    .media-format{display:flex;align-items:center;gap:8px;padding:0;margin:0 0 8px;border:0;border-radius:0;
      background:transparent;color:#35585e;font-size:12px;cursor:default}
    .media-format select{background:#fff;color:inherit;border:1px solid #c1d9dc;border-radius:7px;padding:4px 7px;cursor:pointer}
    .media-group{border-top:1px solid #c8dee2;padding-top:8px}
    .media-group+.media-group{margin-top:10px}
    .media-group h3{font-size:11px;font-weight:650;color:#35585e;margin:0 0 6px}
    .media-choices{display:grid;gap:6px}
    .media-cards .choice{box-sizing:border-box;min-width:0;width:100%;display:grid;gap:4px;margin:0;padding:8px 9px;
      text-align:left;border:1px solid #c7dde1;border-radius:9px;background:#fbffff;line-height:1.3;color:#17363d}
    .media-cards .choice:hover{border-color:#689ca3;background:#eef7f7}
    .media-cards .choice[data-engine^=biyom]{border-right:3px solid #825535}
    .media-cards :is(.choice,summary,select):focus-visible{outline:2px solid #185f64;outline-offset:2px}
    .choice-top{display:flex;align-items:center;flex-wrap:wrap;gap:4px 6px;min-width:0}
    .choice .badge{flex:none;font-size:10px;font-weight:700;letter-spacing:.035em;border-radius:5px;
      padding:3px 5px;background:#deedf0;color:#214c52}
    .choice[data-output=audio] .badge{background:#ede5f6;color:#563272}
    .choice-quality{font-size:13px;font-weight:700}
    .choice-size,.choice-fps{flex:none;font-size:11px;font-weight:600;white-space:nowrap;border-radius:5px;
      padding:2px 5px;font-variant-numeric:tabular-nums}
    .choice-size{color:#31634e;background:#e6f3eb}
    .choice-fps{color:#56466f;background:#f1ebf8}
    .choice-detail{display:block;overflow-wrap:anywhere;color:#50676c;font-size:11px;font-weight:400}
    .media-alternatives{margin:3px 0 1px 7px}
    .media-alternatives summary{width:fit-content;padding:3px 0;color:#35585e;font-size:11px;cursor:pointer}
    .media-alternatives .choice{margin-top:5px}
    .media-card-status{margin:7px 0 0;color:#395a60;font-size:11px}
    .media-card-status:empty{display:none}
  `;

  function codecName(value) {
    const codec = String(value || '').split('.')[0].toLowerCase();
    return ({avc1:'H.264',avc3:'H.264',h264:'H.264',av01:'AV1',av1:'AV1',vp09:'VP9',vp9:'VP9',
      hvc1:'HEVC',hev1:'HEVC',hevc:'HEVC',mp4a:'AAC',aac:'AAC',opus:'Opus'})[codec] || '';
  }

  function fileSize(bytes) {
    if (!Number.isFinite(bytes) || bytes <= 0) return '';
    if (bytes < 1024) return number.format(bytes)+' B';
    if (bytes < 1024**2) return number.format(bytes/1024)+' KiB';
    if (bytes < 1024**3) return number.format(bytes/1024**2)+' MiB';
    return number.format(bytes/1024**3)+' GiB';
  }

  function engineFor(source, option) {
    if (!source.youtube && (!source.stream || option.streamKey)) return 'biyom';
    if (source.stream === 'HLS' && option.videoPlaylist) return 'biyom-first';
    return 'yt-dlp';
  }

  function describe(source, option) {
    const file = !source.youtube && !source.stream;
    const audio = option.audioBitrate > 0;
    const format = audio ? 'mp3' : file ? videoTypes[(source.mime || '').split(';')[0].toLowerCase()] : option.container;
    if (!format) return null;
    const height = Number.isInteger(option.height) && option.height > 0 ? option.height : 0;
    const parts = String(option.label || '').split(' · ').map(part => part.trim()).filter(Boolean);
    let size = fileSize(option.size), frameRate = Number(option.frameRate) || 0;
    const details = [];
    for (const part of parts) {
      if (/^(?:\d+p|Kaynak kalitesi|MP3|\d+ kbps)$/i.test(part)) continue;
      const fps = /^(\d+(?:[.,]\d+)?)\s*FPS$/i.exec(part);
      if (fps) { if (!frameRate) frameRate = Number(fps[1].replace(',','.')); continue; }
      const amount = /^(≈\s*)?(\d+(?:[.,]\d+)?)\s*([KMGT]i?B|B)$/i.exec(part);
      if (amount) {
        // The native bridge's legacy MB label is calculated in mebibytes.
        const unit=amount[3].toUpperCase()==='MB'?'MiB':amount[3];
        if (!size) size = (amount[1] ? '≈ ' : '')+number.format(Number(amount[2].replace(',','.')))+' '+unit;
        continue;
      }
      const detail = codecName(part) || part;
      if (!details.includes(detail)) details.push(detail);
    }
    const codec = codecName(option.videoCodec);
    if (codec && !details.includes(codec)) details.unshift(codec);
    if (file && source.name) details.push(source.name);
    return {kind:audio?'audio':'video',format,quality:audio ? option.audioBitrate+' kbps' : height ? height+'p' : 'Kaynak kalitesi',
      size,fps:Number.isFinite(frameRate) && frameRate > 0 ? number.format(frameRate)+' FPS' : '',
      detail:details.join(' · '),engine:engineFor(source,option)};
  }

  function sourceId(source) {
    return JSON.stringify([source.youtube?'youtube':source.stream||'file',source.url,source.tabId,source.frameId,source.documentId]);
  }

  function itemFor(source,option) {
    const view = describe(source,option);
    if (!view) return null;
    const scope = {tabId:source.tabId,frameId:source.frameId,documentId:source.documentId,url:source.url};
    const request = !source.stream && !source.youtube ? {type:'AKIS_DOWNLOAD',...scope,mime:source.mime} :
      {type:source.youtube?'AKIS_YOUTUBE_DOWNLOAD':'AKIS_STREAM_DOWNLOAD',...scope,height:option.height,
        container:view.format,audioBitrate:option.audioBitrate,videoId:option.videoId,audioId:option.audioId,
        videoPlaylist:option.videoPlaylist,audioPlaylist:option.audioPlaylist,streamKey:option.streamKey};
    const key = JSON.stringify(request);
    return {...view,height:option.height,videoCodec:option.videoCodec,hasAudio:option.hasAudio,frameRate:option.frameRate,key,request,sourceKey:sourceId(source)};
  }

  function createList(root,{send,onDownload,preferredFormat='mp4',onUpdate}) {
    const doc = root.ownerDocument;
    root.classList.add('media-cards');
    const formatLabel=doc.createElement('label');formatLabel.className='format media-format';
    const format=doc.createElement('select');format.setAttribute('aria-label','Video çıktı biçimi');
    formatLabel.append('Video biçimi ',format);
    const list=doc.createElement('div');
    const status=doc.createElement('p');status.className='media-card-status';status.setAttribute('role','status');
    root.append(formatLabel,list,status);
    formatLabel.hidden=true;
    let records=new Map();
    let signature='';
    let notice='';
    let selectedFormat=preferredFormat;
    format.addEventListener('change',() => { selectedFormat=format.value; render(); });

    function card(item) {
      const button=doc.createElement('button');button.type='button';button.className='choice';button.dataset.output=item.kind;
      button.dataset.engine=item.engine;
      button.title=engineDescriptions[item.engine];
      button.setAttribute('aria-description',button.title);
      const top=doc.createElement('span');top.className='choice-top';
      for (const [style,value] of [['badge',item.format.toUpperCase()],['choice-quality',item.quality],
        ['choice-size',item.size],['choice-fps',item.fps]]) {
        if (!value) continue;
        const span=doc.createElement('span');span.className=style;span.textContent=value;top.append(span);
      }
      button.append(top);
      if (item.detail) {
        const detail=doc.createElement('span');detail.className='choice-detail';detail.textContent=item.detail;
        button.append(detail);
      }
      button.addEventListener('click',event=>onDownload(item.request,button,event));
      return button;
    }

    function section(title) {
      const group=doc.createElement('section');group.className='media-group';
      const heading=doc.createElement('h3');heading.className='group-title';heading.textContent=title;
      const grid=doc.createElement('div');grid.className='media-choices';
      group.append(heading,grid);list.append(group);
      return grid;
    }

    function render() {
      const items=[];
      for (const record of records.values()) {
        const source=record.source;
        if (!source.stream && !source.youtube) {
          items.push(itemFor(source,source));
          continue;
        }
        const reply=record.reply;
        if (!reply?.ok) continue;
        for (const option of reply.options || []) {
          if (source.nativeOnly && engineFor(source,option)==='yt-dlp') continue;
          const containers=option.container?[option.container]:['mp4','mkv'];
          for (const name of containers) items.push(itemFor(source,{...option,container:name}));
        }
        if (source.youtube)
          for (const rate of (reply.audioBitrates || []).filter(rate=>[320,256].includes(rate)))
            items.push(itemFor(source,{height:0,audioBitrate:rate}));
      }
      const unique=[...new Map(items.filter(Boolean).map(item=>[item.key,item])).values()];
      const video=unique.filter(item=>item.kind==='video');
      const audio=unique.filter(item=>item.kind==='audio');
      const videoFormats=formatOrder.filter(name=>video.some(item=>item.format===name));
      const activeFormat=videoFormats.includes(selectedFormat) ? selectedFormat : videoFormats[0];
      const shown=video.filter(item=>item.format===activeFormat).sort((a,b)=>(b.height || 0)-(a.height || 0) ||
        Number(a.engine==='yt-dlp')-Number(b.engine==='yt-dlp'));
      const pending=[...records.values()].some(record=>record.state==='queued' || record.state==='pending');
      status.textContent=notice || (pending ? (unique.length?'Diğer seçenekler hazırlanıyor…':'Kaliteler hazırlanıyor…') :
        unique.length ? '' : [...records.values()].find(record=>record.reply?.message)?.reply.message ||
          'Henüz indirilebilir medya bulunamadı. Videoyu oynatıp yeniden deneyin.');
      const next=JSON.stringify([activeFormat,videoFormats,shown,audio]);
      if (next===signature) return;
      signature=next;
      if (JSON.stringify([...format.options].map(option=>option.value))!==JSON.stringify(videoFormats)) {
        format.replaceChildren(...videoFormats.map(name=>{
          const option=doc.createElement('option');option.value=name;option.textContent=name.toUpperCase();return option;
        }));
      }
      format.value=activeFormat || '';
      formatLabel.hidden=!videoFormats.length;
      const open=new Set([...list.querySelectorAll('details[open]')].map(item=>item.dataset.quality));
      list.replaceChildren();
      if (shown.length) {
        const grid=section('Video');
        const bySourceQuality=new Map();
        for (const item of shown) {
          const groupKey=item.height ? JSON.stringify([item.sourceKey,activeFormat,item.height]) : item.key;
          if (!bySourceQuality.has(groupKey)) bySourceQuality.set(groupKey,[]);
          bySourceQuality.get(groupKey).push(item);
        }
        for (const [groupKey,items] of bySourceQuality) {
          const [[primary,...alternatives]]=AkisMedia.qualityGroups(items);
          const row=doc.createElement('div');row.append(card(primary));
          if (alternatives.length) {
            const details=doc.createElement('details');details.className='media-alternatives';
            details.dataset.quality=groupKey;details.open=open.has(groupKey);
            const summary=doc.createElement('summary');summary.textContent='Diğer sürümler';
            details.append(summary,...alternatives.map(card));row.append(details);
          }
          grid.append(row);
        }
      }
      if (audio.length) section('Ses').append(...audio.map(card));
      onUpdate?.();
    }

    function pump() {
      let slots=2-[...records.values()].filter(record=>record.state==='pending').length;
      for (const [id,record] of records) {
        if (slots===0) break;
        if (record.state!=='queued') continue;
        slots--;
        record.state='pending';
        const {youtube,tabId,frameId,documentId,url}=record.source;
        void Promise.resolve().then(()=>send({type:youtube?'AKIS_YOUTUBE_FORMATS':'AKIS_STREAM_FORMATS',tabId,frameId,documentId,url}))
          .then(reply=>{record.reply=reply;},()=>{record.reply={ok:false,message:'Kalite bilgisi alınamadı.'};})
          .finally(()=>{
            if (records.get(id)!==record) return;
            record.state='done';render();pump();
          });
      }
    }

    return {
      reset(text='') {
        records=new Map();notice=text;render();
      },
      setSources(sources) {
        const next=new Map();
        for (const source of sources) {
          const id=sourceId(source);
          const record=records.get(id) || {state:source.stream || source.youtube?'queued':'done'};
          record.source=source;next.set(id,record);
        }
        records=next;notice='';render();pump();
      }
    };
  }

  globalThis.AkisMediaCards=Object.freeze({describe,createList,styles});
})();
