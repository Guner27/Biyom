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
      background:transparent;color:var(--muted);font-size:12px;cursor:default}
    .media-format select{background:var(--field);color:inherit;border:1px solid var(--control-line);border-radius:7px;padding:4px 7px;cursor:pointer}
    .media-group{border-top:1px solid var(--line);padding-top:8px}
    .media-group+.media-group{margin-top:10px}
    .media-group h3{font-size:11px;font-weight:650;color:var(--muted);margin:0 0 6px}
    .media-choices{display:grid;gap:6px}
    .media-cards .choice{box-sizing:border-box;min-width:0;width:100%;display:grid;gap:4px;margin:0;padding:8px 9px;
      text-align:left;border:1px solid var(--line);border-radius:9px;background:var(--surface);line-height:1.3;color:var(--ink)}
    .media-cards .choice:hover{border-color:var(--control-line);background:var(--hover)}
    .media-cards .choice[data-engine^=biyom]{border-right:3px solid var(--provider)}
    .media-cards :is(.choice,summary,select):focus-visible{outline:2px solid var(--focus);outline-offset:2px}
    .choice-top{display:flex;align-items:center;flex-wrap:wrap;gap:4px 6px;min-width:0}
    .choice .badge{flex:none;font-size:10px;font-weight:700;letter-spacing:.035em;border-radius:5px;
      padding:3px 5px;background:var(--format-default);color:var(--format-default-ink)}
    .choice[data-format=mp3] .badge{background:var(--format-mp3);color:var(--format-mp3-ink)}
    .choice[data-format=mp4] .badge{background:var(--format-mp4);color:var(--format-mp4-ink)}
    .choice[data-format=mkv] .badge{background:var(--format-mkv);color:var(--format-mkv-ink)}
    .choice[data-format=m4a] .badge,.choice[data-format=webm] .badge{background:var(--format-webm);color:var(--format-webm-ink)}
    .choice[data-format=ogg] .badge{background:var(--format-ogg);color:var(--format-ogg-ink)}
    .choice[data-format=mka] .badge{background:var(--format-mp3);color:var(--format-mp3-ink)}
    .choice-quality{font-size:13px;font-weight:700}
    .choice-provider{color:var(--muted);font-size:10px;white-space:nowrap}
    .choice-size,.choice-fps{flex:none;font-size:11px;font-weight:600;white-space:nowrap;border-radius:5px;
      padding:2px 5px;font-variant-numeric:tabular-nums}
    .choice-size{color:var(--size-ink);background:var(--size-bg)}
    .choice-fps{color:var(--fps-ink);background:var(--fps-bg)}
    .choice-detail{display:block;overflow-wrap:anywhere;color:var(--muted);font-size:11px;font-weight:400}
    .media-alternatives{margin:3px 0 1px 7px}
    .media-alternatives summary{width:fit-content;padding:3px 0;color:var(--muted);font-size:11px;cursor:pointer}
    .media-alternatives .choice{margin-top:5px}
    .media-track-picker{margin:3px 0 4px;padding:0 7px;color:var(--muted);font-size:11px}
    .media-track-picker summary{width:fit-content;padding:4px 0;cursor:pointer}
    .media-track-picker fieldset{max-height:116px;overflow:auto;margin:4px 0 6px;border:1px solid var(--line);border-radius:7px;padding:4px 6px}
    .media-track-picker legend{font-weight:650;padding:0 4px}
    .media-track-picker label{display:flex;align-items:center;gap:5px;padding:3px 0;cursor:pointer}
    .media-track-picker input{margin:0;accent-color:var(--accent)}
    .media-track-automatic{border-radius:4px;padding:1px 4px;background:var(--selection);color:var(--accent)}
    .media-track-picker .media-track-apply{width:auto;padding:5px 8px;font-weight:650;border:1px solid transparent;
      border-radius:8px;background:var(--primary);color:var(--on-primary);cursor:pointer}
    .media-track-picker .media-track-apply:hover{background:var(--primary-hover)}
    .media-card-status{margin:7px 0 0;color:var(--muted);font-size:11px}
    .media-card-status:empty{display:none}
    .media-provider-diagnostic{margin:6px 0 0;color:var(--muted);font-size:11px;overflow-wrap:anywhere}
    .media-provider-diagnostic:empty{display:none}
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
    if (source.music && option.sourceAudio) {
      return {kind:'audio',format:option.container,quality:'Orijinal ses',
        size:fileSize(option.bytes),fps:'',detail:[codecName(option.codec),
          option.bitrate>0 ? '≈ '+option.bitrate+' kbps' : ''].filter(Boolean).join(' · '),engine:'yt-dlp'};
    }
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
    return JSON.stringify([source.subtitleId?'subtitle':source.youtube?'youtube':source.stream||'file',source.subtitleId||source.url,source.tabId,source.frameId,source.documentId]);
  }

  function itemFor(source,option,groups) {
    const view = describe(source,source.height && source.stream && !option.height ? {...option,height:source.height} : option);
    if (!view) return null;
    const scope = {tabId:source.tabId,frameId:source.frameId,documentId:source.documentId,url:source.url};
    const request = !source.stream && !source.youtube ? {type:'AKIS_DOWNLOAD',...scope,mime:source.mime} :
      {type:source.youtube?'AKIS_YOUTUBE_DOWNLOAD':'AKIS_STREAM_DOWNLOAD',...scope,height:option.height,
        container:view.format,audioBitrate:option.audioBitrate,videoId:option.videoId,audioId:option.audioId,
        videoPlaylist:option.videoPlaylist,audioPlaylist:option.audioPlaylist,streamKey:option.streamKey};
    const key = JSON.stringify(request);
    const group=groups?.find(group=>group.id===option.trackGroup);
    return {...view,height:option.height,videoCodec:option.videoCodec,hasAudio:option.hasAudio,frameRate:option.frameRate,
      key,request,sourceKey:sourceId(source),group,defaultAudio:option.defaultAudio};
  }

  function createList(root,{send,onDownload,preferredFormat='mp4',onUpdate,onMusicInfo,showProviderDiagnostic=false}) {
    const doc = root.ownerDocument;
    root.classList.add('media-cards');
    const formatLabel=doc.createElement('label');formatLabel.className='format media-format';
    const format=doc.createElement('select');format.setAttribute('aria-label','Video çıktı biçimi');
    formatLabel.append('Video biçimi ',format);
    const list=doc.createElement('div');
    const status=doc.createElement('p');status.className='media-card-status';status.setAttribute('role','status');
    root.append(formatLabel,list,status);
    const diagnostic=showProviderDiagnostic?doc.createElement('p'):null;
    if (diagnostic) {
      diagnostic.className='media-provider-diagnostic';diagnostic.setAttribute('role','status');
      root.append(diagnostic);
    }
    let sourceScan='pending';
    formatLabel.hidden=true;
    let records=new Map();
    let signature='';
    let notice='';
    let selectedFormat=preferredFormat;
    const trackChoices=new Map();
    format.addEventListener('change',() => { selectedFormat=format.value; render(); });

    function card(item) {
      const button=doc.createElement('button');button.type='button';button.className='choice';button.dataset.output=item.kind;button.dataset.format=item.format;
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
      if (item.request.type==='AKIS_STREAM_DOWNLOAD' || item.request.type==='AKIS_YOUTUBE_DOWNLOAD') {
        const provider=doc.createElement('span');provider.className='choice-provider';
        provider.textContent=item.engine==='yt-dlp'?'yt-dlp':'Biyom';top.append(provider);
      }
      button.addEventListener('click',event=>onDownload(item.request,button,event));
      if (!item.group || item.group.audio.length < 2 && !item.group.subtitles.some(track=>!track.standaloneOnly)) return button;
      const row=doc.createElement('div');
      row.append(button,trackPicker(item));
      return row;
    }

    function trackName(track, fallback) {
      if (track.language && (!track.label || track.label===track.language)) {
        try { return new Intl.DisplayNames(['tr'],{type:'language',fallback:'none'}).of(track.language) || track.language; }
        catch { return track.language; }
      }
      return track.label || fallback;
    }

    function trackPicker(item) {
      const picker=doc.createElement('details');picker.className='media-track-picker';
      const id=JSON.stringify({...item.request,container:'mkv'});
      let selection=trackChoices.get(id);
      if (!selection) {
        const defaultAudio=item.group.audio?.some(track=>track.id===item.defaultAudio) ? [item.defaultAudio] : [];
        selection={audio:new Set(defaultAudio),subtitles:new Set(),open:false};
        trackChoices.set(id,selection);
      }
      picker.open=selection.open;
      picker.addEventListener('toggle',()=>{selection.open=picker.open;});
      const summary=doc.createElement('summary');summary.textContent='Ses ve altyazı';picker.append(summary);
      const apply=doc.createElement('button');apply.type='button';apply.className='choice media-track-apply';
      apply.textContent='Seçilenlerle '+item.format.toUpperCase()+' indir';
      const fields=[];
      for (const [kind,title] of [['audio','Ses dilleri'],['subtitles','Altyazılar']]) {
        const tracks=(item.group[kind] || []).filter(track=>!track.standaloneOnly);
        if (!tracks.length) continue;
        const field=doc.createElement('fieldset');
        const legend=doc.createElement('legend');legend.textContent=title;field.append(legend);
        const inputs=[];
        for (const track of tracks) {
          const label=doc.createElement('label');
          const input=doc.createElement('input');input.type='checkbox';input.checked=selection[kind].has(track.id);
          const text=doc.createElement('span');text.textContent=trackName(track,title);
          if (track.language && track.language!==text.textContent) text.title=track.language;
          label.append(input,text);
          if (track.automatic) {
            const badge=doc.createElement('span');badge.className='media-track-automatic';badge.textContent='Otomatik';label.append(badge);
          }
          input.addEventListener('change',()=>{
            if (input.checked) selection[kind].add(track.id);else selection[kind].delete(track.id);
            update();
          });
          inputs.push(input);field.append(label);
        }
        fields.push({kind,inputs});picker.append(field);
      }
      function update() {
        for (const {kind,inputs} of fields)
          for (const input of inputs) input.disabled=!input.checked && selection[kind].size>=8;
        apply.disabled=selection.audio.size+selection.subtitles.size===0;
      }
      apply.addEventListener('click',event=>{
        const mediaTracks={audio:[...selection.audio],subtitles:[...selection.subtitles]};
        onDownload({...item.request,mediaTracks},apply,event);
      });
      update();picker.append(apply);
      return picker;
    }

    function section(title) {
      const group=doc.createElement('section');group.className='media-group';
      const heading=doc.createElement('h3');heading.className='group-title';heading.textContent=title;
      const grid=doc.createElement('div');grid.className='media-choices';
      group.append(heading,grid);list.append(group);
      return grid;
    }

    function separateItems(video) {
      const items=new Map();
      for (const item of video) {
        if (!item.request.streamKey || !item.group) continue;
        for (const [kind,container] of [['audio','mka'],['subtitles','srt']]) {
          for (const track of item.group[kind] || []) {
            const key=JSON.stringify([item.sourceKey,kind,track.id]);
            if (items.has(key)) continue;
            const label=trackName(track,kind==='audio'?'Ses':'Altyazı');
            const mediaTracks={audio:[],subtitles:[]};mediaTracks[kind]=[track.id];
            items.set(key,{...item,key,kind,format:container,quality:label,size:'',fps:'',detail:'',group:null,
              request:{...item.request,container,mediaTracks,trackLabel:label}});
          }
        }
      }
      return [...items.values()];
    }

    function providerDiagnostic(shown, video) {
      if (!shown.length || shown.some(item=>item.engine!=='yt-dlp')) return '';
      const otherFormats=[...new Set(video.filter(item=>item.engine!=='yt-dlp').map(item=>item.format.toUpperCase()))];
      if (otherFormats.length) return 'Biyom bu sekmede '+otherFormats.join(', ')+' biçiminde seçenek buldu.';
      const local=[...records.values()].filter(record=>record.source.provider==='biyom');
      if (sourceScan==='pending' || local.some(record=>record.state!=='done')) return '';
      if (sourceScan==='failed') return 'Biyom, sekmedeki medya kaynaklarını okuyamadı.';
      if (!local.length) return 'Biyom, oynatıcıyla eşleşen indirilebilir bir video veya yayın listesi bulamadı.';
      const reasons=[...new Set(local.map(record=>record.reply?.providerDiagnostic).filter(Boolean))];
      if (reasons.length) return 'Biyom · '+reasons.slice(0,2).join(' ');
      return 'Biyom, yayın kalitelerini doğrulayamadı. Uygulama bağlantısını denetleyebilirsin.';
    }

    function render() {
      const items=[];
      for (const record of records.values()) {
        const source=record.source;
        if (source.subtitleId) {
          const {subtitleId,videoUrl,tabId,frameId,documentId}=source;
          items.push({kind:'subtitles',format:'srt',quality:trackName(source,'Altyazı'),size:'',fps:'',detail:'',engine:'biyom',
            key:sourceId(source),request:{type:'AKIS_SUBTITLE_DOWNLOAD',subtitleId,videoUrl,tabId,frameId,documentId}});
          continue;
        }
        if (!source.stream && !source.youtube) {
          items.push(itemFor(source,source));
          continue;
        }
        const reply=record.reply;
        if (!reply?.ok) continue;
        for (const option of source.music ? [] : reply.options || []) {
          const nativeOption=engineFor(source,option)!=='yt-dlp';
          if (source.provider==='biyom' && !nativeOption || source.provider==='yt-dlp' && nativeOption) continue;
          const containers=option.container?[option.container]:['mp4','mkv'];
          for (const name of containers) items.push(itemFor(source,{...option,container:name},reply.trackGroups));
        }
        if (source.music)
          for (const audio of reply.sourceAudio || [])
            if (['m4a','webm'].includes(audio.container) && audio.audioId)
              items.push(itemFor(source,{...audio,height:0,sourceAudio:true}));
        if (source.youtube)
          for (const rate of (reply.audioBitrates || []).filter(rate=>[320,256,128].includes(rate)))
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
      const replies=[...records.values()].map(record=>record.reply);
      const failure=replies.find(reply=>reply?.providerDiagnostic)?.providerDiagnostic ||
        replies.find(reply=>reply?.message)?.message;
      status.textContent=notice || (pending ? (unique.length?'Diğer seçenekler hazırlanıyor…':'Kaliteler hazırlanıyor…') :
        unique.length ? '' : failure ||
        'Bu oynatıcı için indirilebilir medya bulunamadı. Videoyu oynatın veya Biyom simgesinden sekmedeki kaynaklara bakın.');
      if (diagnostic) diagnostic.textContent=providerDiagnostic(shown,video);
      const separate=separateItems(video);
      const observedSubtitles=unique.filter(item=>item.kind==='subtitles');
      const next=JSON.stringify([activeFormat,videoFormats,shown,audio,separate,observedSubtitles]);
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
          const groupKey=item.height ? JSON.stringify([item.sourceKey,activeFormat,item.height,item.engine==='yt-dlp']) : item.key;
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
      const sounds=[...audio,...separate.filter(item=>item.kind==='audio')];
      const subtitles=[...separate.filter(item=>item.kind==='subtitles'),...observedSubtitles];
      if (sounds.length) section('Ses').append(...sounds.map(card));
      if (subtitles.length) section('Altyazılar').append(...subtitles.map(card));
      if (separate.length) {
        const hint=doc.createElement('p');hint.className='media-card-status';
        hint.textContent='Birleştirme hata verirse ses ve altyazıyı ayrı indirip destekleyen oynatıcıda videoyla birlikte açabilirsin.';
        list.append(hint);
      }
      onUpdate?.();
    }

    function pump() {
      let slots=2-[...records.values()].filter(record=>record.state==='pending').length;
      for (const [id,record] of records) {
        if (slots===0) break;
        if (record.state!=='queued') continue;
        slots--;
        record.state='pending';
        const {youtube,tabId,frameId,documentId,url,provider}=record.source;
        void Promise.resolve().then(()=>send({type:youtube?'AKIS_YOUTUBE_FORMATS':'AKIS_STREAM_FORMATS',tabId,frameId,documentId,url,provider}))
          .then(reply=>{record.reply=reply;},()=>{record.reply={ok:false,message:'Kalite bilgisi alınamadı.'};})
          .finally(()=>{
            if (records.get(id)!==record) return;
            record.state='done';
            if (record.source.music && record.reply?.music) onMusicInfo?.(url,record.reply.music);
            render();pump();
          });
      }
    }

    return {
      reset(text='') {
        records=new Map();trackChoices.clear();notice=text;render();
      },
      setSources(sources, scan='complete') {
        sourceScan=scan;
        const next=new Map();
        for (const source of sources) {
          const providers=source.stream?(source.nativeOnly?['biyom']:['biyom','yt-dlp']):[undefined];
          for (const provider of providers) {
            const id=JSON.stringify([sourceId(source),provider]);
            const record=records.get(id) || {state:source.stream || source.youtube?'queued':'done'};
            record.source={...source,provider};next.set(id,record);
          }
        }
        records=next;notice='';render();pump();
      }
    };
  }

  globalThis.AkisMediaCards=Object.freeze({describe,createList,styles});
})();
