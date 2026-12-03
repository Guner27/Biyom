/* Read HLS metadata only. Media downloads still use the desktop downloader. */
(() => {
  const maxBytes = 256 * 1024;
  const ttl = 5 * 60 * 1000;

  function playlistUrl(value, base) {
    try {
      if (!value || value.includes('{$')) return '';
      const url = new URL(value, base);
      url.hash = '';
      return ['http:', 'https:'].includes(url.protocol) && !url.username && !url.password &&
        url.href.length <= 8192 && !(new URL(base).protocol === 'https:' && url.protocol === 'http:') ? url.href : '';
    } catch { return ''; }
  }

  function attributes(line) {
    return Object.fromEntries([...line.slice(line.indexOf(':') + 1)
      .matchAll(/(?:^|,)([A-Z0-9-]+)=("[^"]*"|[^,]*)/g)]
      .map(([,key,value]) => [key,value.startsWith('"') ? value.slice(1,-1) : value]));
  }

  function parse(text, base) {
    const lines = text.replace(/^\uFEFF/,'').split(/\r?\n/).map(line => line.trim());
    if (lines[0] !== '#EXTM3U' || !lines.some(line => line.startsWith('#EXT-X-STREAM-INF:'))) return null;
    const media = new Map();
    const children = new Set();
    const options = [];
    let variant, missingVideoQuality=false, hasExtraTracks=false;
    for (const line of lines) {
      if (line.startsWith('#EXT-X-SESSION-KEY:')) {
        const key = attributes(line);
        if (key.METHOD !== 'NONE' || key.KEYFORMAT && key.KEYFORMAT !== 'identity' || /^skd:/i.test(key.URI || '')) return null;
      }
      if (!line.startsWith('#EXT-X-MEDIA:')) continue;
      const item = attributes(line);
      const uri = playlistUrl(item.URI,base);
      if (uri) children.add(uri);
      if (item.TYPE === 'SUBTITLES' && uri || item.TYPE === 'CLOSED-CAPTIONS' && item['INSTREAM-ID']) hasExtraTracks=true;
      if (item.TYPE !== 'AUDIO' || !item['GROUP-ID']) continue;
      const group = media.get(item['GROUP-ID']) || [];
      if (!item.URI || uri) group.push({uri,language:item.LANGUAGE || item.NAME || '',preferred:item.DEFAULT === 'YES'});
      media.set(item['GROUP-ID'],group);
      if (group.length > 1) hasExtraTracks=true;
    }
    for (const line of lines) {
      if (line.startsWith('#EXT-X-STREAM-INF:')) { variant = attributes(line); continue; }
      if (!variant || !line || line.startsWith('#')) continue;
      const videoPlaylist = playlistUrl(line,base);
      const height = Number(/^\d+x(\d+)$/i.exec(variant.RESOLUTION || '')?.[1]);
      const frameRate = Number(variant['FRAME-RATE']) || 0;
      const videoCodec = variant.CODECS?.split(',').find(codec => /^(?:avc[13]|hvc1|hev1|av01|vp0[89]|dvhe|dvh1)(?:\.|$)/i.test(codec)) || '';
      const codecs = variant.CODECS || '';
      const audio = variant.AUDIO ? media.get(variant.AUDIO) : [{uri:'',language:''}];
      variant = null;
      if (!videoPlaylist) continue;
      children.add(videoPlaylist);
      if ((codecs && !videoCodec) || !audio?.length) continue;
      if (!(height > 0 && height <= 8640)) { missingVideoQuality=true; continue; }
      const kinds = !videoCodec || /^(?:avc[13]|hvc1|hev1|av01|vp09)(?:\.|$)/i.test(videoCodec) ? ['mp4','mkv'] : ['mkv'];
      const friendly = /^(?:avc[13])/.test(videoCodec) ? 'H.264' : /^av01/.test(videoCodec) ? 'AV1' :
        /^vp09/.test(videoCodec) ? 'VP9' : /^(?:hvc1|hev1)/.test(videoCodec) ? 'HEVC' : videoCodec;
      for (const sound of [...audio].sort((a,b) => Number(!!b.preferred)-Number(!!a.preferred)).slice(0,6)) {
        if (sound.uri === videoPlaylist) continue;
        const language = sound.language.slice(0,48);
        const label = [height+'p',frameRate > 0 && frameRate < 1000 ? frameRate+' FPS' : '',friendly,
          /^tr(?:-|$)/i.test(language) ? 'Türkçe ses' : language ? 'Ses '+language : ''].filter(Boolean).join(' · ');
        for (const container of kinds)
          options.push({height,label,container,videoCodec,frameRate,hasAudio:true,videoPlaylist,audioPlaylist:sound.uri});
      }
    }
    const distinct = new Map(options.map(option => [JSON.stringify([option.container,option.videoPlaylist,option.audioPlaylist]),option]));
    return {children,missingVideoQuality,hasExtraTracks,options:[...distinct.values()].sort((a,b) => b.height-a.height).slice(0,64)};
  }

  function masterName(name) {
    return /(?:^|[._-])(?:master|multivariant)(?:[._-]|$)/i.test(name);
  }

  function sources(observed, getManifest) {
    const masters = new Map(observed.map(source => [source.url,getManifest(source.url)]).filter(([,info]) => info));
    const children = new Set([...masters.values()].flatMap(info => [...info.children]));
    return observed.filter(source => masters.has(source.url) || !children.has(source.url)).map(source => {
      const manifest = masters.get(source.url);
      if (!manifest) return source;
      return {...source, hlsMaster:true,members:[...manifest.children].slice(0,128),children:observed
        .filter(child => child.url !== source.url && manifest.children.has(child.url) && !masters.has(child.url))
        .map(child => child.name)};
    }).sort((a,b) => Number(!!b.hlsMaster)-Number(!!a.hlsMaster) ||
      Number(masterName(b.name))-Number(masterName(a.name)));
  }

  async function read(url, signal) {
    const response = await fetch(url,{credentials:'omit',redirect:'error',referrerPolicy:'no-referrer',signal});
    if (!response.ok || !response.body) return null;
    const reader = response.body.getReader();
    const decoder = new TextDecoder();
    let size = 0, text = '';
    try {
      if (Number(response.headers.get('content-length')) > maxBytes) return null;
      while (true) {
        const {done,value} = await reader.read();
        if (done) return parse(text + decoder.decode(),url);
        size += value.byteLength;
        if (size > maxBytes) return null;
        text += decoder.decode(value,{stream:true});
      }
    } finally {
      void reader.cancel().catch(() => {});
    }
  }

  function catalog(onReady) {
    const cached = new Map(), queue = [];
    let active = 0;
    const id = (scope,url) => scope + '\n' + url;

    function run() {
      while (active < 2 && queue.length) {
        const entry = queue.shift();
        if (cached.get(entry.id) !== entry) { entry.finish(); continue; }
        if ([...cached.values()].some(candidate => candidate.scope === entry.scope &&
            candidate.info?.children.has(entry.url))) { entry.finish(); continue; }
        active++;
        entry.controller = new AbortController();
        const timeout = setTimeout(() => entry.controller.abort(),2500);
        void read(entry.url,entry.controller.signal).then(info => {
          if (cached.get(entry.id) === entry && info) {
            entry.info = info;
            onReady(entry.scope);
          }
        }).catch(() => {}).finally(() => {
          clearTimeout(timeout);
          active--;
          entry.finish();
          run();
        });
      }
    }

    function prepare(scope,source,urgent=false) {
      const key = id(scope,source.url);
      const existing = cached.get(key);
      if (existing && Date.now()-existing.time < ttl) {
        const index = urgent ? queue.indexOf(existing) : -1;
        if (index >= 0) { queue.splice(index,1); queue.unshift(existing); run(); }
        return existing.ready;
      }
      if (source.stream !== 'HLS' || queue.length >= 16) return Promise.resolve();
      if (!urgent && [...cached.values()].filter(entry => entry.scope === scope &&
          Date.now()-entry.time < ttl).length >= 4 && !masterName(source.name)) return Promise.resolve();
      if (cached.size >= 96) remove(cached.keys().next().value);
      let finish;
      const ready = new Promise(resolve => { finish = resolve; });
      const entry = {id:key,scope,url:source.url,time:Date.now(),ready,finish};
      cached.set(key,entry);
      if (urgent || masterName(source.name)) queue.unshift(entry);
      else queue.push(entry);
      run();
      return ready;
    }

    function remove(key) {
      const entry = cached.get(key);
      if (!entry) return;
      entry.controller?.abort();
      const index = queue.indexOf(entry);
      if (index >= 0) { queue.splice(index,1); entry.finish(); }
      cached.delete(key);
    }

    return {
      prepare,
      info(scope,url) {
        const entry = cached.get(id(scope,url));
        return entry && Date.now()-entry.time < ttl ? entry.info : null;
      },
      clear(prefix) { for (const key of cached.keys()) if (key.startsWith(prefix)) remove(key); }
    };
  }

  globalThis.AkisHls = Object.freeze({parse,sources,masterName,catalog});
})();
