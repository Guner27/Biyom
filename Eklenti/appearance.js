(() => {
  'use strict';

  const labels = Object.freeze({
    icon: '',
    short: 'İndir',
    full: 'Biyom ile indir'
  });
  const designs = Object.freeze({
    petrol:'Petrol', copper:'Bakır', mist:'Buzlu Mavi', rose:'Gül', graphite:'Grafit',
    sapphire:'Safir', sage:'Adaçayı', sand:'Kum', coral:'Mercan', midnight:'Mürekkep'
  });
  const defaults = {extensionTheme:'system', videoButtonStyle:'full', videoButtonDesign:'copper'};
  const themes = ['system','light','dark'];
  const light = `
    color-scheme:light;--scheme:light;--video-highlight:.95;--video-pressed:.9;
    --canvas:#f8f5fa;--surface:#fffcff;--field:#fffeff;--section:#f1eaf6;--hover:#f1e9f7;
    --ink:#2b2236;--muted:#665a72;--line:#e3dbea;--control-line:#bbaaca;
    --accent:#6739a5;--primary:#6739a5;--primary-hover:#542e87;--on-primary:#fff;--focus:#9669bc;
    --selection:#ebdcf8;--badge:#f0e6fb;--size-bg:#e6f3eb;--size-ink:#31634e;
    --fps-bg:#f6e4e8;--fps-ink:#8e4052;--provider:#825535;--danger:#9e3d48;
    --video-petrol:linear-gradient(155deg,#e2f4ee,#cae7dc);--video-petrol-ink:#244d45;--video-petrol-line:#abbfd0;
    --video-copper:linear-gradient(155deg,#fff1e0,#f5dfc4);--video-copper-ink:#674326;--video-copper-line:#dfc29e;
    --video-mist:linear-gradient(155deg,#fff,#e8eef8);--video-mist-ink:#2c4a71;--video-mist-line:#becce0;
    --video-rose:linear-gradient(155deg,#fff6f5,#f1e5e7);--video-rose-ink:#623a43;--video-rose-line:#ddc2c8;
    --video-graphite:linear-gradient(155deg,#f0f4f5,#dde6e9);--video-graphite-ink:#273d47;--video-graphite-line:#bbcacf;
    --video-sapphire:linear-gradient(153deg,#355793,#2d467c);--video-sapphire-ink:#f3f7ff;--video-sapphire-line:#37518b;
    --video-sage:linear-gradient(153deg,#ecf2e6,#d8e6d4);--video-sage-ink:#334d37;--video-sage-line:#aebfaa;
    --video-sand:linear-gradient(153deg,#fffaf0,#f3e8d4);--video-sand-ink:#5b492f;--video-sand-line:#d1bd9c;
    --video-coral:linear-gradient(153deg,#ffe6dc,#f9cfbf);--video-coral-ink:#6c3c32;--video-coral-line:#dea891;
    --video-midnight:linear-gradient(153deg,#414655,#323644);--video-midnight-ink:#fff;--video-midnight-line:#323644;
    --video-hide-sand:linear-gradient(145deg,#fff8f4,#fff2ed);--video-hide-sand-line:#dba89e;
    --video-hide-coral:linear-gradient(145deg,#f2b6b3,#eca4a1);--video-hide-coral-ink:#69272e;--video-hide-coral-line:#d6858a;
    --video-hide-midnight:linear-gradient(145deg,#4e3540,#3f2831);--video-hide-midnight-ink:#ffc1cb;--video-hide-midnight-line:#59404b;
    --video-hide:linear-gradient(145deg,#fff2f3,#f8dbe0);--video-hide-ink:#9b344c;--video-hide-line:#edc2cb;
    --video-hide-mist:linear-gradient(145deg,#fff8fb,#fae7ef);
    --video-hide-rose:linear-gradient(145deg,#f1acb8,#e995a4);--video-hide-rose-ink:#641b31;--video-hide-rose-line:#cf8291;
    --video-hide-graphite:linear-gradient(145deg,#fff9fa,#faf0f2);
    --format-mp3:#f1e5f5;--format-mp3-ink:#684072;--format-mp4:#e2edf9;--format-mp4-ink:#365f91;--format-mkv:#f6e8d9;--format-mkv-ink:#855127;--format-webm:#e1f0e7;--format-webm-ink:#386c4d;--format-ogg:#f9edd5;--format-ogg-ink:#81601d;--format-default:#ece7f1;--format-default-ink:#5b4a6d;
    --header:linear-gradient(125deg,#2d223a,#403052 58%,#322941);
    --header-ink:#fff9fe;--header-border:#756683;
    --glass:linear-gradient(145deg,#fefaff,#f2ebf9 64%,#f8f4ff);
    --shadow:#2d223a38;--sun:#8d5419;--moon:#7152a7;--monitor:#526384;
  `;
  const dark = `
    color-scheme:dark;--scheme:dark;--video-highlight:1.15;--video-pressed:1.05;
    --canvas:#18131f;--surface:#231c2c;--field:#2b2235;--section:#2d2338;--hover:#342740;
    --ink:#f5edf9;--muted:#c0b3cc;--line:#493952;--control-line:#796684;
    --accent:#d7affb;--primary:#8756bf;--primary-hover:#7544ae;--on-primary:#fff;--focus:#d1a2f3;
    --selection:#48325e;--badge:#3d2b50;--size-bg:#233b30;--size-ink:#a6ddc4;
    --fps-bg:#4a303b;--fps-ink:#f1b1c1;--provider:#b98257;--danger:#ffacbc;
    --video-petrol:linear-gradient(155deg,#244d49,#1e3b3b);--video-petrol-ink:#e1fbf3;--video-petrol-line:#41645f;
    --video-copper:linear-gradient(155deg,#583e2d,#423023);--video-copper-ink:#ffe3c5;--video-copper-line:#7d5940;
    --video-mist:linear-gradient(155deg,#36455e,#263348);--video-mist-ink:#e5efff;--video-mist-line:#5c6c8a;
    --video-rose:linear-gradient(155deg,#4b3339,#38282f);--video-rose-ink:#ffe8ed;--video-rose-line:#76525d;
    --video-graphite:linear-gradient(155deg,#37434b,#29353c);--video-graphite-ink:#edf6f7;--video-graphite-line:#5a6972;
    --video-sapphire:linear-gradient(153deg,#365388,#2a426f);--video-sapphire-ink:#eef5ff;--video-sapphire-line:#546eaa;
    --video-sage:linear-gradient(153deg,#3b503f,#2d3e33);--video-sage-ink:#e4f4e2;--video-sage-line:#5e765e;
    --video-sand:linear-gradient(153deg,#514637,#3a342b);--video-sand-ink:#f1e4ca;--video-sand-line:#786d57;
    --video-coral:linear-gradient(153deg,#724b42,#533932);--video-coral-ink:#fff0e7;--video-coral-line:#9a675b;
    --video-midnight:linear-gradient(153deg,#f4f4f7,#dadce4);--video-midnight-ink:#292e3c;--video-midnight-line:#d5d7df;
    --video-hide-sand:linear-gradient(145deg,#37272a,#2e2025);--video-hide-sand-line:#925a60;
    --video-hide-coral:linear-gradient(145deg,#773a49,#66313f);--video-hide-coral-ink:#ffe5ea;--video-hide-coral-line:#9f5264;
    --video-hide-midnight:linear-gradient(145deg,#f4dce4,#e8c9d4);--video-hide-midnight-ink:#883348;--video-hide-midnight-line:#d5a9b7;
    --video-hide:linear-gradient(145deg,#4e2a35,#3f212b);--video-hide-ink:#ffb8c6;--video-hide-line:#6c3a49;
    --video-hide-mist:linear-gradient(145deg,#432b3c,#332631);
    --video-hide-rose:linear-gradient(145deg,#a34f66,#87364e);--video-hide-rose-ink:#fff4f7;--video-hide-rose-line:#b7697d;
    --video-hide-graphite:linear-gradient(145deg,#322630,#30232b);
    --format-mp3:#46334d;--format-mp3-ink:#e2b9f0;--format-mp4:#293c53;--format-mp4-ink:#b5d4f4;--format-mkv:#4d3829;--format-mkv-ink:#f0c39a;--format-webm:#294538;--format-webm-ink:#a9dcbb;--format-ogg:#4c4126;--format-ogg-ink:#ead38f;--format-default:#3b3045;--format-default-ink:#dac9e9;
    --header:linear-gradient(125deg,#21182a,#30233f 58%,#221b30);
    --header-ink:#fff6ff;--header-border:#705684;
    --glass:linear-gradient(145deg,#332740,#241c2f 64%,#2c2136);
    --shadow:#100a185e;--sun:#ffcb89;--moon:#cdb3ff;--monitor:#b3c8f4;
  `;
  const styles = `
    :root,:host{${light}}
    :root[data-biyom-theme="dark"],:host([data-biyom-theme="dark"]){${dark}}
    @media(prefers-color-scheme:dark) {
      :root:not([data-biyom-theme="light"]),:host(:not([data-biyom-theme="light"])){ ${dark} }
    }`;

  const buttonStyles = `
    ${Object.keys(designs).map(design => `
      .biyom-video-button[data-biyom-design="${design}"]{
        --launch-fill:var(--video-${design});--launch-ink:var(--video-${design}-ink);--launch-line:var(--video-${design}-line)
      }`).join('')}
    .biyom-video-button{display:inline-flex;align-items:center;gap:var(--join,0px);white-space:nowrap;direction:ltr;
      color-scheme:var(--scheme);font:600 13px/1 "Segoe UI",Arial,sans-serif}
    .biyom-video-trigger,.biyom-video-hide{display:inline-flex;align-items:center;justify-content:center;box-sizing:border-box;
      height:36px;border:1px solid;font:inherit}
    .biyom-video-trigger{gap:6px;padding:0 11px;color:var(--launch-ink);border-color:var(--launch-line);background:var(--launch-fill);
      border-radius:999px var(--inner-radius,0px) var(--inner-radius,0px) 999px;box-shadow:0 1px 2px var(--shadow)}
    .biyom-video-trigger:has(.trigger-label[hidden]){padding-inline:7px}
    .biyom-video-trigger img{display:block;width:21px;height:21px;object-fit:contain}
    .biyom-video-hide{flex:none;width:var(--hide-width,34px);height:var(--hide-height,36px);padding:0;margin-inline-start:var(--seam,-1px);
      color:var(--hide-ink,var(--video-hide-ink));background:var(--hide-fill,var(--video-hide));
      border-color:var(--hide-line,var(--video-hide-line));border-style:var(--hide-border,solid);
      border-radius:var(--inner-radius,0px) 999px 999px var(--inner-radius,0px)}
    .biyom-video-cross{display:block;position:relative;flex:none;width:12px;height:12px}
    .biyom-video-cross::before,.biyom-video-cross::after{content:"";position:absolute;inset:0;margin:auto;width:11px;height:1.5px;
      background:currentColor;border-radius:1px;transform:rotate(45deg)}
    .biyom-video-cross::after{transform:rotate(-45deg)}
    .biyom-video-button[data-biyom-design="copper"]{--join:2px;--inner-radius:7px;--seam:0px}
    .biyom-video-button[data-biyom-design="mist"]{--join:5px;--inner-radius:999px;--seam:0px;--hide-width:36px;
      --hide-fill:var(--video-hide-mist)}
    .biyom-video-button[data-biyom-design="rose"]{--hide-width:39px;--hide-fill:var(--video-hide-rose);
      --hide-ink:var(--video-hide-rose-ink);--hide-line:var(--video-hide-rose-line)}
    .biyom-video-button[data-biyom-design="graphite"]{--join:4px;--inner-radius:999px;--seam:0px;--hide-width:36px;
      --hide-border:dashed;--hide-fill:var(--video-hide-graphite)}
    .biyom-video-button[data-biyom-design="sapphire"]{--join:5px;--inner-radius:999px;--seam:0px;--hide-width:30px;--hide-height:30px}
    .biyom-video-button[data-biyom-design="sage"]{--join:3px;--inner-radius:12px;--seam:0px}
    .biyom-video-button[data-biyom-design="sand"]{--join:4px;--inner-radius:999px;--seam:0px;--hide-width:36px;
      --hide-fill:var(--video-hide-sand);--hide-line:var(--video-hide-sand-line)}
    .biyom-video-button[data-biyom-design="sand"] .biyom-video-trigger{box-shadow:inset 0 0 0 2px var(--canvas)}
    .biyom-video-button[data-biyom-design="coral"]{--hide-width:39px;--hide-fill:var(--video-hide-coral);
      --hide-ink:var(--video-hide-coral-ink);--hide-line:var(--video-hide-coral-line)}
    .biyom-video-button[data-biyom-design="midnight"]{--hide-width:32px;--inner-radius:3px;
      --hide-fill:var(--video-hide-midnight);--hide-ink:var(--video-hide-midnight-ink);--hide-line:var(--video-hide-midnight-line)}
  `;

  function observe(update) {
    const current = {...defaults};
    const changedSinceLoad = new Set();
    function assign(key, value) {
      if (key === 'extensionTheme') current[key] = themes.includes(value) ? value : defaults[key];
      else {
        const options = key === 'videoButtonDesign' ? designs : labels;
        current[key] = Object.hasOwn(options,value) ? value : defaults[key];
      }
    }
    chrome.storage.onChanged.addListener((changes, area) => {
      if (area !== 'local') return;
      let changed = false;
      for (const key of Object.keys(defaults)) {
        if (!Object.hasOwn(changes,key)) continue;
        changedSinceLoad.add(key);
        assign(key, changes[key].newValue);
        changed = true;
      }
      if (changed) update({...current});
    });
    update({...current});
    chrome.storage.local.get(Object.keys(defaults)).then(values => {
      for (const key of Object.keys(defaults)) {
        if (!changedSinceLoad.has(key)) assign(key, values[key]);
      }
      update({...current});
    }).catch(() => { /* Keep usable defaults if storage is unavailable. */ });
  }

  function applyTheme(element, theme) {
    element.setAttribute('data-biyom-theme',theme);
  }

  function applyButtonLabel(label, style) {
    const text = labels[style];
    label.textContent = text;
    label.hidden = !text;
  }

  globalThis.BiyomAppearance = {styles,buttonStyles,labels,designs,observe,applyTheme,applyButtonLabel};
})();
