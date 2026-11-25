namespace Znatch;

// Page scripts for Search-style features. Run in the top frame only.
public static class Scripts
{
    // Ctrl+Shift+H: hover to outline, click to hide for good on this site, Esc to cancel.
    public const string Picker = """
    (() => {
      if (window.__znPick) return; window.__znPick = 1;
      const box = document.createElement('div');
      box.style.cssText = 'position:fixed;pointer-events:none;z-index:2147483647;border-radius:4px;outline:2px solid #e0457b;background:rgba(224,69,123,.15);transition:all .08s ease-out';
      document.documentElement.appendChild(box);
      let cur = null;
      const move = e => { cur = e.target; const r = cur.getBoundingClientRect();
        Object.assign(box.style, {left: r.left+'px', top: r.top+'px', width: r.width+'px', height: r.height+'px'}); };
      const sel = el => { const parts = []; let anchored = false;
        while (el && el.nodeType === 1 && el !== document.body && el !== document.documentElement) {
          if (el.id && /^[A-Za-z][\w-]*$/.test(el.id)) { parts.unshift('#' + el.id); anchored = true; break; }
          let s = el.tagName.toLowerCase(); const p = el.parentElement;
          if (p) { const same = [...p.children].filter(c => c.tagName === el.tagName);
            if (same.length > 1) s += ':nth-of-type(' + (same.indexOf(el) + 1) + ')'; }
          parts.unshift(s); el = p; }
        if (!anchored) parts.unshift('body');
        return parts.join(' > '); };
      const done = () => { removeEventListener('mousemove', move, true); removeEventListener('click', click, true);
        removeEventListener('keydown', key, true); box.remove(); delete window.__znPick; };
      const cancel = () => { done(); chrome.webview.postMessage({hide: null}); };
      const click = e => { e.preventDefault(); e.stopPropagation(); if (!cur) return cancel();
        const s = sel(cur); cur.dataset.znHid = '1'; cur.style.setProperty('display', 'none', 'important'); done();
        chrome.webview.postMessage({hide: s}); };
      const key = e => { if (e.key === 'Escape') { e.preventDefault(); cancel(); } };
      addEventListener('mousemove', move, true); addEventListener('click', click, true); addEventListener('keydown', key, true);
    })();
    """;

    // Shift+click on a link: preview it in a floating card instead of navigating (Search's page preview)
    public const string Peek = """
    if (window.top === window) addEventListener('click', e => {
      if (!e.shiftKey || e.button !== 0 || e.ctrlKey || e.altKey || e.metaKey) return;
      const a = e.target.closest && e.target.closest('a[href]');
      if (!a || !/^https?:/i.test(a.href)) return;
      e.preventDefault(); e.stopImmediatePropagation();
      chrome.webview.postMessage({ peek: a.href });
    }, true);
    """;

    // Selected text: tell Znatch where the selection is, so it can show its own "Zapytaj …" button above it.
    // The button is Znatch's (not the page's), so only a real click asks an AI.
    public const string Selection = """
    (() => {
      if (window.top !== window || window.__znSel) return; window.__znSel = 1;
      let t = 0, shown = false;
      const send = m => { try { chrome.webview.postMessage(m); } catch (_) {} };
      const hide = () => { if (shown) { shown = false; send({ sel: null }); } };
      const report = () => {
        const s = getSelection(); const text = s ? s.toString().trim() : '';
        const field = document.activeElement && /^(INPUT|TEXTAREA)$/.test(document.activeElement.tagName);
        if (text.length < 2 || !s.rangeCount || field) return hide();
        const r = s.getRangeAt(0).getBoundingClientRect();
        if (!r.width && !r.height) return hide();
        shown = true;
        send({ sel: { x: r.left, y: r.top, w: r.width, h: r.height, t: text.slice(0, 4000) } });
      };
      const later = () => { clearTimeout(t); t = setTimeout(report, 30); };
      addEventListener('mouseup', later, true);
      addEventListener('keyup', e => { if (e.shiftKey || e.key === 'Shift') later(); }, true);
      addEventListener('mousedown', hide, true);
      addEventListener('scroll', hide, { capture: true, passive: true });
      addEventListener('resize', hide);
      if (window.visualViewport) { visualViewport.addEventListener('scroll', hide); visualViewport.addEventListener('resize', hide); }
    })();
    """;

    // Ctrl+Shift+D: Znatch's own dark mode for one site (for sites without one). HOSTS is filled in by Znatch.
    public const string DarkTemplate = """
    (() => {
      const hosts = HOSTS; const h = location.hostname.replace(/^www\./, '');
      if (!hosts.includes(h) || document.getElementById('__zn_dark')) return;
      const add = () => { if (!document.documentElement) return false;
        const s = document.createElement('style'); s.id = '__zn_dark'; s.textContent = DARK_CSS;
        document.documentElement.appendChild(s); return true; };
      if (!add()) new MutationObserver((_, o) => { if (add()) o.disconnect(); }).observe(document, { childList: true });
    })();
    """;

    // invert the page, then invert pictures and video back so they keep their real colours
    public const string DarkCss =
        "html{filter:invert(.9) hue-rotate(180deg)!important;background:#fff!important}" +
        "img,video,canvas,iframe,embed,object,svg image,[style*='background-image']{filter:invert(1) hue-rotate(180deg)!important}" +
        "[style*='background-image'] :is(img,video,canvas,svg image){filter:none!important}" +
        ":fullscreen,:fullscreen *{filter:none!important}";

    public static string Dark(IEnumerable<string> hosts) => DarkTemplate
        .Replace("DARK_CSS", System.Text.Json.JsonSerializer.Serialize(DarkCss))
        .Replace("HOSTS", System.Text.Json.JsonSerializer.Serialize(hosts));

    public static string DarkNow(bool on) => on
        ? "(()=>{if(document.getElementById('__zn_dark'))return;const s=document.createElement('style');s.id='__zn_dark';s.textContent="
          + System.Text.Json.JsonSerializer.Serialize(DarkCss) + ";document.documentElement.appendChild(s)})()"
        : "document.getElementById('__zn_dark')?.remove()";

    // Ctrl+Shift+X: capture an area (drag), the visible part or the whole page. Reports the choice to Znatch.
    public const string Capture = """
    (() => {
      if (window.__znCap) return; window.__znCap = 1;
      const css = (el, c) => { el.style.cssText = c; return el; };
      const o = css(document.createElement('div'), 'position:fixed;inset:0;z-index:2147483646;cursor:crosshair;background:rgba(0,0,0,.28)');
      const box = css(document.createElement('div'), 'position:fixed;display:none;pointer-events:none;z-index:2147483647;border:2px solid #fff;border-radius:6px;box-shadow:0 0 0 9999px rgba(0,0,0,.28)');
      const bar = css(document.createElement('div'), 'position:fixed;top:14px;left:50%;transform:translateX(-50%);z-index:2147483647;display:flex;gap:6px;align-items:center;padding:6px 6px 6px 14px;border-radius:12px;background:#18181b;color:#f4f4f5;font:13px/1 "Segoe UI",system-ui,sans-serif;box-shadow:0 8px 28px rgba(0,0,0,.35)');
      const btn = (label, fn) => { const b = css(document.createElement('button'), 'all:unset;cursor:pointer;padding:8px 12px;border-radius:8px;background:#2a2a2e'); b.textContent = label;
        b.onmouseenter = () => b.style.background = '#3a3a40'; b.onmouseleave = () => b.style.background = '#2a2a2e';
        b.addEventListener('mousedown', e => e.stopPropagation(), true); b.onclick = e => { e.stopPropagation(); fn(); }; return b; };
      const hint = document.createElement('span'); hint.textContent = 'Zaznacz obszar myszką'; hint.style.marginRight = '6px';
      bar.append(hint, btn('Widoczna część', () => finish('view')), btn('Cała strona', () => finish('full')), btn('Anuluj', () => finish(null)));
      document.documentElement.append(o, box, bar);
      let sx = 0, sy = 0, drag = false;
      const done = () => { o.remove(); box.remove(); bar.remove(); removeEventListener('keydown', key, true); delete window.__znCap; };
      const finish = what => { done(); requestAnimationFrame(() => requestAnimationFrame(() => chrome.webview.postMessage({ capture: what }))); };
      const key = e => { if (e.key === 'Escape') { e.preventDefault(); finish(null); } };
      o.addEventListener('mousedown', e => { drag = true; sx = e.clientX; sy = e.clientY; box.style.display = 'block'; o.style.background = 'transparent'; move(e); });
      const move = e => { if (!drag) return; const x = Math.min(sx, e.clientX), y = Math.min(sy, e.clientY);
        Object.assign(box.style, { left: x + 'px', top: y + 'px', width: Math.abs(e.clientX - sx) + 'px', height: Math.abs(e.clientY - sy) + 'px' }); };
      o.addEventListener('mousemove', move);
      o.addEventListener('mouseup', e => { if (!drag) return; drag = false;
        const x = Math.min(sx, e.clientX), y = Math.min(sy, e.clientY), w = Math.abs(e.clientX - sx), h = Math.abs(e.clientY - sy);
        if (w < 6 || h < 6) { box.style.display = 'none'; o.style.background = 'rgba(0,0,0,.28)'; return; }
        finish({ x: x + scrollX, y: y + scrollY, w, h }); });
      addEventListener('keydown', key, true);
    })();
    """;

    // Ctrl+Shift+R: strip the page to its article. Run again to restore (reload).
    public const string Reader = """
    (() => {
      if (window.__znReader) { location.reload(); return; }
      const textOf = el => [...el.querySelectorAll('p')].reduce((n, p) => n + p.innerText.length, 0);
      let best = null, score = 0;
      for (const el of document.querySelectorAll('article, main, [role=main]')) { const n = textOf(el); if (n > score) { score = n; best = el; } }
      if (score < 500) { const per = new Map();
        document.querySelectorAll('p').forEach(p => { const par = p.parentElement; per.set(par, (per.get(par) || 0) + p.innerText.length); });
        for (const [el, n] of per) if (n > score) { score = n; best = el; } }
      if (!best) return;
      const title = document.querySelector('h1')?.innerText || document.title;
      const clone = best.cloneNode(true);
      clone.querySelectorAll('script,style,iframe,nav,aside,form,button,header,footer,noscript,[aria-hidden=true]').forEach(e => e.remove());
      clone.querySelectorAll('[style],[class]').forEach(e => { e.removeAttribute('style'); e.removeAttribute('class'); });
      document.querySelectorAll('style,link[rel=stylesheet]').forEach(e => e.remove());
      const st = document.createElement('style');
      st.textContent = 'body{max-width:40rem;margin:3rem auto;padding:0 1.25rem;font:19px/1.7 Georgia,serif;color:#222;background:#fbfaf7;animation:zn .25s ease-out}'
        + '@keyframes zn{from{opacity:0;transform:translateY(6px)}}img,video,figure,svg{max-width:100%;height:auto}a{color:inherit}'
        + 'h1{font:700 2.1rem/1.2 system-ui,sans-serif;margin-bottom:1.5rem}pre{overflow:auto}'
        + '@media(prefers-color-scheme:dark){body{color:#ddd;background:#1b1b1d}}';
      const body = document.createElement('body'); const h = document.createElement('h1'); h.textContent = title;
      body.append(h, clone); document.body.replaceWith(body); document.head.append(st);
      window.__znReader = 1; scrollTo(0, 0);
    })();
    """;

    // Ctrl+Shift+P: float the biggest video in an always-on-top window (needs a user gesture → sent via CDP).
    public const string Pip = """
    (async () => {
      if (document.pictureInPictureElement) { await document.exitPictureInPicture(); return 'off'; }
      const v = [...document.querySelectorAll('video')].filter(v => v.readyState > 0)
        .sort((a, b) => b.clientWidth * b.clientHeight - a.clientWidth * a.clientHeight)[0];
      if (!v) return 'none';
      v.disablePictureInPicture = false; await v.requestPictureInPicture(); return 'on';
    })()
    """;
}
