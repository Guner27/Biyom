/* Share one yt-dlp lookup between navigation, the player panel and the toolbar. */
(() => {
  const storageKey = 'akis-quality-cache-v9';
  const ttl = 5 * 60 * 1000;

  function create(inspect, storage) {
    const results = new Map();
    const jobs = new Map();
    const warmStreams = new Map();
    const queue = [];
    let running = 0, backgroundRunning = 0;
    let writes = Promise.resolve();
    const loaded = storage ? storage.get(storageKey).then(data => {
      for (const [key,entry] of data[storageKey] || [])
        if (entry.expires > Date.now()) results.set(key,entry);
    }).catch(() => {}) : Promise.resolve();

    function save() {
      if (!storage) return;
      writes = writes.then(() => storage.set({[storageKey]:[...results]})).catch(() => {});
    }

    function finish(job, result) {
      if (jobs.get(job.key) === job) jobs.delete(job.key);
      job.resolve(result);
    }

    function run() {
      while (running < 2 && queue.length) {
        let index = queue.findIndex(job => job.foreground);
        if (index < 0 && backgroundRunning === 0) {
          index = queue.findIndex(job => job.request.action === 'inspect-youtube');
          if (index < 0) index = 0;
        }
        if (index < 0) return;
        const [job] = queue.splice(index,1);
        if (jobs.get(job.key) !== job) continue;
        const background = !job.foreground;
        running++;
        if (background) backgroundRunning++;
        void Promise.resolve().then(() => inspect(job.request)).then(result => {
          if (jobs.get(job.key) !== job) return;
          if (result?.ok && (result.options?.length || result.audioBitrates?.length)) {
            results.delete(job.key);
            results.set(job.key,{expires:Date.now()+ttl,result});
            while (results.size > 24) results.delete(results.keys().next().value);
            save();
          }
          finish(job,result);
        },() => finish(job,null)).finally(() => {
          running--;
          if (background) backgroundRunning--;
          run();
        });
      }
    }

    const keyFor = (scope,request) => scope + '\n' + JSON.stringify([request.action,request.url,request.sourcePage || '',request.provider || '']);
    async function peek(scope,request) {
      await loaded;
      const entry = results.get(keyFor(scope,request));
      return entry?.expires > Date.now() ? {result:entry.result,observedAt:entry.expires-ttl} : null;
    }

    function get(scope,request,foreground=false) {
      const key = keyFor(scope,request);
      const existing = jobs.get(key);
      if (existing) {
        if (foreground) { existing.foreground = true; run(); }
        return existing.promise;
      }
      if (!foreground && jobs.size >= 12) return Promise.resolve(null);
      if (!foreground && request.action === 'inspect-stream') {
        const used = warmStreams.get(scope) || {manifests:new Set(),requests:new Set()};
        // Both providers may warm the same manifest without using its slot twice.
        const manifest=JSON.stringify([request.url,request.sourcePage || '']);
        if (used.requests.has(key) || !used.manifests.has(manifest) && used.manifests.size >= 3) return Promise.resolve(null);
        used.requests.add(key);
        used.manifests.add(manifest);
        warmStreams.delete(scope);
        warmStreams.set(scope,used);
        while (warmStreams.size > 64) warmStreams.delete(warmStreams.keys().next().value);
      }
      let resolve;
      const promise = new Promise(done => { resolve = done; });
      const job = {key,request,foreground,promise,resolve};
      jobs.set(key,job);
      void loaded.then(() => {
        if (jobs.get(key) !== job) return;
        const cached = results.get(key);
        if (cached?.expires > Date.now()) { finish(job,cached.result); return; }
        results.delete(key);
        queue.push(job);
        run();
      });
      return promise;
    }

    function clear(prefix) {
      for (const [key,job] of jobs) if (key.startsWith(prefix)) finish(job,null);
      for (let index = queue.length-1; index >= 0; index--)
        if (queue[index].key.startsWith(prefix)) queue.splice(index,1);
      for (const scope of warmStreams.keys()) if (scope.startsWith(prefix)) warmStreams.delete(scope);
      void loaded.then(() => {
        let changed = false;
        for (const key of results.keys()) if (key.startsWith(prefix)) { results.delete(key); changed = true; }
        if (changed) save();
      });
    }

    return {get,peek,clear};
  }

  globalThis.AkisQualityCache = Object.freeze({create});
})();
