(() => {
  const takeover = document.getElementById('takeover');
  const error = document.getElementById('takeover-error');

  chrome.storage.local.get('takeoverFiles').then(value => {
    takeover.checked = value.takeoverFiles !== false;
    takeover.disabled = false;
  }).catch(() => {
    error.textContent = 'Dosya aktarımı ayarı okunamadı.';
    error.hidden = false;
  });

  chrome.storage.onChanged.addListener((changes, area) => {
    if (area === 'local' && changes.takeoverFiles)
      takeover.checked = changes.takeoverFiles.newValue !== false;
  });

  takeover.addEventListener('change', async () => {
    const desired = takeover.checked;
    takeover.disabled = true;
    error.hidden = true;
    try { await chrome.storage.local.set({takeoverFiles:desired}); }
    catch {
      if (takeover.checked === desired) takeover.checked = !desired;
      error.textContent = 'Dosya aktarımı ayarı kaydedilemedi.';
      error.hidden = false;
    }
    finally { takeover.disabled = false; }
  });
})();
