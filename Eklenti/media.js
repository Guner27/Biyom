/* Shared by the content script and service worker. No page scripts are injected. */
(() => {
  const supported = new Set(['video/mp4','video/webm','video/ogg','video/x-matroska']);
  function isSegmentName(path) {
    return /\.(m3u8|mpd|m4s|m4f|cmfv|cmfa|ts)$/i.test(path) ||
      /(?:^|\/)(?:init(?:[-_.][^/]*)?|(?:chunk|frag(?:ment)?|seg(?:ment)?)[-_.]?\d+[^/]*)\.mp4$/i.test(path);
  }
  function describe(value, mime = '', nameHint = '') {
    let url;
    try { url = new URL(value); } catch { return null; }
    if (!['https:','http:'].includes(url.protocol) || url.username || url.password || url.href.length > 8192) return null;
    const pathname = url.pathname.toLowerCase();
    if (isSegmentName(pathname) || isSegmentName(nameHint)) return null;
    const extensionHint = nameHint.toLowerCase();
    mime = (mime || '').split(';')[0].trim().toLowerCase();
    if (mime && !supported.has(mime) && !['application/octet-stream','binary/octet-stream'].includes(mime)) return null;
    if (!supported.has(mime)) {
      const filePaths = [pathname,extensionHint];
      if (filePaths.some(path=>/\.(mp4|m4v|mov)$/.test(path))) mime = 'video/mp4';
      else if (filePaths.some(path=>/\.webm$/.test(path))) mime = 'video/webm';
      else if (filePaths.some(path=>/\.mkv$/.test(path))) mime = 'video/x-matroska';
      else if (filePaths.some(path=>/\.(ogv|ogg)$/.test(path))) mime = 'video/ogg';
      else return null;
    }
    let name;
    try { name = decodeURIComponent(url.pathname.split('/').pop()) || 'video'; } catch { name = 'video'; }
    url.hash = '';
    return {url:url.href,mime,name:(nameHint || name).slice(0,160)};
  }
  function manifest(value, mime = '', nameHint = '') {
    let url;
    try { url = new URL(value); } catch { return null; }
    if (!['https:','http:'].includes(url.protocol) || url.username || url.password || url.href.length > 8192) return null;
    const kind = (mime || '').split(';')[0].trim().toLowerCase();
    if (kind === 'text/html' || kind === 'application/xhtml+xml') return null;
    const generic = ['', 'application/octet-stream', 'binary/octet-stream', 'text/plain', 'text/xml', 'application/xml'].includes(kind);
    const hls = /\.m3u8$/i.test(url.pathname) || generic && /\.m3u8$/i.test(nameHint) || ['application/vnd.apple.mpegurl','application/x-mpegurl','application/mpegurl','audio/mpegurl','audio/x-mpegurl'].includes(kind);
    const dash = /\.mpd$/i.test(url.pathname) || generic && /\.mpd$/i.test(nameHint) || kind === 'application/dash+xml';
    url.hash = '';
    return hls || dash ? {url:url.href, mime:hls?'application/vnd.apple.mpegurl':'application/dash+xml',
      name:(nameHint || url.pathname.split('/').pop()).slice(0,100), stream:hls?'HLS':'DASH'} : null;
  }
  function dispositionName(value) {
    const encoded = /(?:^|;)\s*filename\*\s*=\s*UTF-8'[^']*'([^;\s]+)/i.exec(value || '');
    if (encoded) {
      try { return decodeURIComponent(encoded[1]).split(/[\\/]/).at(-1).slice(0,160); } catch { /* Use the plain name. */ }
    }
    const filename = /(?:^|;)\s*filename\s*=\s*(?:"((?:\\.|[^"\\])*)"|([^;]*))/i.exec(value || '');
    return (filename?.[1]?.replace(/\\(["\\])/g,'$1') ?? filename?.[2] ?? '')
      .trim().split(/[\\/]/).at(-1).slice(0,160);
  }
  function responseSize(status, length, range) {
    const size = Number(length);
    if (status !== 206) return Number.isSafeInteger(size) && size > 0 ? size : 0;
    const fields = /^bytes (\d+)-(\d+)\/(\d+)$/i.exec(range || '');
    if (!fields) return 0;
    const [start,end,total] = fields.slice(1).map(Number);
    return [start,end,total].every(Number.isSafeInteger) && start <= end && end < total &&
      (!length || size === end-start+1) ? total : 0;
  }
  function inspectPrefix(bytes, complete) {
    const prefix = new TextDecoder().decode(bytes).trimStart();
    if (/^#EXTM3U[\r\n]/.test(prefix) && /^#EXT-X-/m.test(prefix)) return 'hls';
    if (/^(?:<\?xml[^>]*>\s*)?<MPD(?:\s|>)/.test(prefix)) return 'dash';
    const data = new DataView(bytes.buffer,bytes.byteOffset,bytes.byteLength);
    let initialized = false;
    for (let offset=0;offset+8<=bytes.byteLength;) {
      const size = data.getUint32(offset);
      if (size < 8) return '';
      const box = String.fromCharCode(...bytes.subarray(offset+4,offset+8));
      if (!initialized && (box === 'styp' || box === 'moof')) return 'fragment';
      if (box === 'moov') initialized = true;
      if (box === 'mdat' || box === 'moof') return '';
      if (offset+size > bytes.byteLength) return '';
      offset += size;
      if (complete && initialized && offset === bytes.byteLength) return 'fragment';
    }
    return '';
  }
  function playerUrls(player) {
    const alternatives = Array.isArray(player?.alternatives) ? player.alternatives.slice(0,12) : [];
    return [...new Set([player?.url,...alternatives.map(item=>item?.url)]
      .filter(value=>typeof value === 'string' && value.length <= 8192 && /^(?:https?:\/\/|blob:)/i.test(value))
      .map(value=>value.split('#')[0]))];
  }
  function resolve(current, mime, observed, player = null) {
    const usable = observed.filter(item=>!item.fragment);
    const blocked = new Set(observed.filter(item=>item.fragment).map(item=>item.url));
    const seen = usable.filter(item=>!item.stream && describe(item.url,item.mime));
    const direct = seen.find(item=>matchesPlayer(item,current)) || describe(current,mime);
    const selected = direct && !blocked.has(direct.url) ? direct : null;
    if (!player) {
      const candidates = [...new Map([...(selected ? [selected] : []),...seen].map(item=>[item.url,item])).values()];
      return {direct:selected,candidates,streams:usable.filter(item=>item.stream)};
    }

    const own = playerUrls({url:current,alternatives:player.alternatives});
    const others = new Set(playerUrls({alternatives:player.otherSources}));
    const linked = item => own.some(url=>matchesPlayer(item,url));
    const excluded = item => [...others].some(url=>matchesPlayer(item,url));
    const declared = player.alternatives.slice(0,12).map(item=>describe(item?.url,item?.mime))
      .filter(item=>item && !blocked.has(item.url));
    const ownFiles = [...(selected ? [selected] : []),...declared,...seen.filter(linked)];
    const streams = usable.filter(item=>item.stream);
    // With several players, an unlinked MSE request belongs in the toolbar, not on an arbitrary video.
    const allowUnlinked = player.multiple !== true && ownFiles.length === 0 && !streams.some(linked);
    const visibleStreams = streams.filter(item=>linked(item) || (allowUnlinked && !excluded(item)));
    const fallbackFiles = allowUnlinked && !visibleStreams.length ? seen.filter(item=>!excluded(item)) : [];
    const candidates = [...new Map([...ownFiles,...fallbackFiles].map(item=>[item.url,item])).values()];
    return {direct:selected,candidates,streams:visibleStreams};
  }
  function matchesPlayer(source, url) {
    if (typeof url !== 'string' || !url) return false;
    const address = url.split('#')[0];
    return source.url?.split('#')[0] === address || source.members?.some(member=>member.split('#')[0]===address) === true;
  }
  function qualityGroups(options) {
    const groups = new Map();
    for (const option of options) {
      if (!groups.has(option.height)) groups.set(option.height, []);
      groups.get(option.height).push(option);
    }
    const compatible = option => /^(?:avc[13]|h264)(?:\.|$)/i.test(option.videoCodec ?? '');
    return [...groups.values()].map(group => group.sort((a,b) =>
      Number(b.hasAudio !== false) - Number(a.hasAudio !== false) ||
      Number(compatible(b)) - Number(compatible(a)) ||
      (b.frameRate || 0) - (a.frameRate || 0)));
  }
  function musicHost(value) {
    try { return new URL(value).origin === 'https://music.youtube.com'; }
    catch { return false; }
  }
  function musicPage(value) {
    if (!musicHost(value)) return null;
    const url = new URL(value);
    const id = url.searchParams.get('v');
    return !url.username && !url.password && url.pathname === '/watch' && /^[A-Za-z0-9_-]{11}$/.test(id || '')
      ? 'https://music.youtube.com/watch?v='+id : null;
  }
  function musicArtwork(value) {
    if (typeof value !== 'string' || value.length>2048) return '';
    try {
      const url = new URL(value);
      return url.protocol === 'https:' && !url.port && !url.username && !url.password &&
        ['lh3.googleusercontent.com','lh4.googleusercontent.com','lh5.googleusercontent.com',
         'lh6.googleusercontent.com','i.ytimg.com','yt3.ggpht.com','yt3.googleusercontent.com'].includes(url.hostname)
        ? url.href : '';
    } catch { return ''; }
  }
  function musicInfo(track, info) {
    const text = value => typeof value === 'string' ? value.replace(/\u0000/g,'').trim().slice(0,512) : '';
    const year = info?.year;
    return {
      title:text(info?.title) || text(track?.title), artist:text(info?.artist) || text(track?.artist),
      album:text(info?.album) || text(track?.album), year:Number.isInteger(year) && year>=1000 && year<=9999 ? year : 0,
      artwork:musicArtwork(track?.artwork) || musicArtwork(info?.artwork)
    };
  }
  function youtubePage(value) {
    const music = musicPage(value);
    if (music) return music;
    try {
      const u = new URL(value);
      const youtube = ['www.youtube.com','youtube.com','m.youtube.com'];
      const embeds = ['www.youtube-nocookie.com','youtube-nocookie.com'];
      if (u.protocol !== 'https:' || u.port || u.username || u.password) return null;
      let id;
      if (u.hostname === 'youtu.be') id = u.pathname.split('/')[1];
      else if (youtube.includes(u.hostname)) {
        id = /^\/watch\/?$/.test(u.pathname) ? u.searchParams.get('v') :
          /^\/(?:shorts|embed|live)\/([^/]+)\/?$/.exec(u.pathname)?.[1];
      } else if (embeds.includes(u.hostname)) id = /^\/embed\/([^/]+)\/?$/.exec(u.pathname)?.[1];
      return /^[a-zA-Z0-9_-]{11}$/.test(id||'') ? 'https://www.youtube.com/watch?v='+id : null;
    } catch { return null; }
  }
  function isFilePath(pathname) {
    return /\.(?:zip|rar|7z|tar|gz|bz2|xz|pdf|doc[xm]?|xls[xm]?|ppt[xm]?|txt|csv|epub|odt|mp3|wav|m4a|flac|mp4|mkv|webm|mov|avi|msi|exe|msix|appx|iso|dmg|apk|bin)$/i.test(pathname);
  }
  globalThis.AkisMedia = Object.freeze({describe,manifest,resolve,qualityGroups,youtubePage,musicHost,musicPage,musicArtwork,musicInfo,isFilePath,matchesPlayer,playerUrls,isSegmentName,dispositionName,responseSize,inspectPrefix});
})();


