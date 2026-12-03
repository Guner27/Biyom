(() => {
  const sheet = new CSSStyleSheet();
  sheet.replaceSync(BiyomAppearance.styles + BiyomAppearance.buttonStyles);
  document.adoptedStyleSheets = [...document.adoptedStyleSheets,sheet];

  const designList = document.getElementById('video-button-designs');
  if (designList) {
    const template = document.getElementById('video-button-design-template');
    for (const [design,name] of Object.entries(BiyomAppearance.designs)) {
      const option = template.content.cloneNode(true);
      option.querySelector('input').value = design;
      option.querySelector('.design-name').textContent = name;
      option.querySelector('.biyom-video-button').dataset.biyomDesign = design;
      designList.append(option);
    }
  }

  const previewLabels = designList?.querySelectorAll('.trigger-label') ?? [];
  function updatePreviews(style) {
    for (const label of previewLabels) BiyomAppearance.applyButtonLabel(label,style);
  }

  const preferences = document.querySelectorAll('input[data-appearance]');
  const error = document.getElementById('appearance-error');
  let current;
  BiyomAppearance.observe(settings => {
    current = settings;
    BiyomAppearance.applyTheme(document.documentElement,settings.extensionTheme);
    for (const input of preferences) input.checked = settings[input.name] === input.value;
    updatePreviews(settings.videoButtonStyle);
  });

  for (const input of preferences) input.addEventListener('change', async () => {
    if (!input.checked) return;
    error.hidden = true;
    if (input.name === 'videoButtonStyle') updatePreviews(input.value);
    try { await chrome.storage.local.set({[input.name]:input.value}); }
    catch {
      for (const option of preferences) option.checked = current[option.name] === option.value;
      updatePreviews(current.videoButtonStyle);
      error.textContent = 'Görünüm ayarı kaydedilemedi.';
      error.hidden = false;
    }
  });

  document.getElementById('open-options')?.addEventListener('click', () => chrome.runtime.openOptionsPage());
})();
