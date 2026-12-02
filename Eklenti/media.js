/* Shared by the content script and service worker. No page scripts are injected. */
(() => {
  const supported = new Set(['video/mp4','video/webm','video/ogg','video/x-matroska']);
  function describe(value, mime = '') {
    let url;
    try { url = new URL(value); } catch { return null; }
    if (!['https:','http:'].includes(url.protocol) || url.username || url.password || url.href.length > 8192) return null;
    const pathname = url.pathname.toLowerCase();
    if (/\.(m3u8|mpd|m4s|m4f|cmfv|cmfa|ts)$/.test(pathname) ||
        /\/(?:init(?:[-_.][^/]*)?|(?:chunk|frag(?:ment)?|seg(?:ment)?)[-_.]?\d+[^/]*)\.mp4$/.test(pathname)) return null;
    mime = (mime || '').split(';')[0].trim().toLowerCase();
    if (mime && !supported.has(mime) && mime !== 'application/octet-stream') return null;
    if (!supported.has(mime)) {
      if (/\.(mp4|m4v|mov)$/.test(pathname)) mime = 'video/mp4';
      else if (/\.webm$/.test(pathname)) mime = 'video/webm';
      else if (/\.mkv$/.test(pathname)) mime = 'video/x-matroska';
      else if (/\.(ogv|ogg)$/.test(pathname)) mime = 'video/ogg';
      else return null;
    }
    let name;
    try { name = decodeURIComponent(url.pathname.split('/').pop()) || 'video'; } catch { name = 'video'; }
    return {url:url.href,mime,name:name.slice(0,160)};
  }
  function manifest(value, mime = '') {
    let url;
    try { url = new URL(value); } catch { return null; }
    if (!['https:','http:'].includes(url.protocol) || url.username || url.password || url.href.length > 8192) return null;
    const kind = (mime || '').split(';')[0].trim().toLowerCase();
    if (kind === 'text/html' || kind === 'application/xhtml+xml') return null;
    const hls = /\.m3u8$/i.test(url.pathname) || ['application/vnd.apple.mpegurl','application/x-mpegurl','application/mpegurl','audio/mpegurl','audio/x-mpegurl'].includes(kind);
    const dash = /\.mpd$/i.test(url.pathname) || kind === 'application/dash+xml';
    return hls || dash ? {url:url.href, mime:hls?'application/vnd.apple.mpegurl':'application/dash+xml',
      name:url.pathname.split('/').pop().slice(0,100), stream:hls?'HLS':'DASH'} : null;
  }
  function resolve(current, mime, observed) {
    const seen = observed.filter(v => describe(v.url,v.mime));
    const match = seen.find(v => v.url === current);
    const direct = match || describe(current,mime);
    // A blob URL can represent several tracks. Never silently pick an unrelated request.
    const candidates = [...new Map([...(direct ? [direct] : []),...seen].map(v=>[v.url,v])).values()];
    return {direct:direct || null, candidates, streams:observed.filter(v=>v.stream)};
  }
  function matchesPlayer(source, url) {
    return !!url && (source.url === url || source.members?.includes(url) === true);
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
  function youtubePage(value) {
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
  globalThis.AkisMedia = Object.freeze({describe,manifest,resolve,qualityGroups,youtubePage,isFilePath,matchesPlayer});
})();


