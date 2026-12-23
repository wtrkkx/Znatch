namespace Znatch;

// Page scripts the assistant's tools run (through CDP Runtime.evaluate). They return JSON strings.
// Password and card fields are listed without their values; their values are never read.
public static class AgentScripts
{
    // true when a password, card number or one-time code is visible as text: then no screenshot
    public const string SecretShown = """
[...document.querySelectorAll('input,textarea')].some(e => {
  const ac = (e.getAttribute('autocomplete') || '').toLowerCase();
  const secret = e.dataset.znSecret === '1' || (/^(|text|tel|number)$/.test((e.getAttribute('type') || '').toLowerCase()) && /^(INPUT|TEXTAREA)$/.test(e.tagName) && /passw|pwd|hasl|hasł|cvv|cvc/i.test(e.name + ' ' + e.id)) || ac.includes('password') || ac.startsWith('cc-') || ac === 'one-time-code';
  return secret && e.type !== 'password' && !!e.value;
})
""";

    public const string Snapshot = """
(() => {
  const vis = e => { const r = e.getBoundingClientRect(), s = getComputedStyle(e); return r.width > 0 && r.height > 0 && s.visibility !== 'hidden' && s.display !== 'none'; };
  document.querySelectorAll('[data-zn-ref]').forEach(e => e.removeAttribute('data-zn-ref'));
  const items = []; let n = 0;
  const sel = 'a[href],button,input:not([type=hidden]),select,textarea,summary,[role=button],[role=link],[role=tab],[role=menuitem],[role=checkbox],[onclick],[contenteditable=true]';
  for (const e of document.querySelectorAll(sel)) {
    if (n >= 150 || !vis(e)) continue;
    const ref = ++n; e.setAttribute('data-zn-ref', ref);
    const tag = e.tagName.toLowerCase(), type = (e.getAttribute('type') || '').toLowerCase();
    const ac = (e.getAttribute('autocomplete') || '').toLowerCase();
    // once a password field, always one (a "show password" eye turns it into text)
    if (type === 'password' || (/^(|text|tel|number)$/.test((e.getAttribute('type') || '').toLowerCase()) && /^(INPUT|TEXTAREA)$/.test(e.tagName) && /passw|pwd|hasl|hasł|cvv|cvc/i.test(e.name + ' ' + e.id)) || ac.includes('password') || ac.startsWith('cc-') || ac === 'one-time-code' || (getComputedStyle(e).webkitTextSecurity || 'none') !== 'none') e.dataset.znSecret = '1';
    const secret = e.dataset.znSecret === '1';
    const clean = s => String(s || '').trim().replace(/\s+/g, ' ').slice(0, 80);
    let label;
    if (tag === 'input' || tag === 'textarea' || tag === 'select') {
      const name = clean(e.getAttribute('aria-label') || e.labels?.[0]?.innerText || e.getAttribute('placeholder') || e.getAttribute('name'));
      // values never leave the page (a filled field only says so); checkboxes say whether they're ticked
      const value = secret ? ' (pole hasła/karty/kodu: agent tu nie pisze)' : (type === 'checkbox' || type === 'radio') ? (e.checked ? ' [x]' : ' [ ]') : e.value ? ' [wypełnione]' : '';
      label = name + value;
    } else label = clean(e.getAttribute('aria-label') || e.innerText || e.getAttribute('title'));
    const href = tag === 'a' ? ' -> ' + e.href.slice(0, 120) : '';
    items.push('[' + ref + '] ' + tag + (type ? ':' + type : '') + ' ' + label + href);
  }
  const text = (document.body ? document.body.innerText : '').replace(/[ \t]+/g, ' ').replace(/\n{3,}/g, '\n\n').slice(0, 6000);
  return JSON.stringify({ title: document.title, url: location.href, text, items });
})()
""";

    // where element [n] is (scrolled into view), what it does, and whether it's a secret field
    public static string Element(int r, bool focus) => $$"""
(() => {
  const e = document.querySelector('[data-zn-ref="{{r}}"]');
  if (!e) return null;
  e.scrollIntoView({ block: 'center', inline: 'center', behavior: 'instant' });
  {{(focus ? "e.focus(); if (e.select) e.select();" : "")}}
  const b = e.getBoundingClientRect(), f = e.form || e.closest('form');
  const type = (e.getAttribute('type') || '').toLowerCase(), ac = (e.getAttribute('autocomplete') || '').toLowerCase();
  const submit = type === 'submit' || type === 'image' || (e.tagName === 'BUTTON' && !!f && (type === '' || type === 'submit'));
  if (type === 'password' || (/^(|text|tel|number)$/.test((e.getAttribute('type') || '').toLowerCase()) && /^(INPUT|TEXTAREA)$/.test(e.tagName) && /passw|pwd|hasl|hasł|cvv|cvc/i.test(e.name + ' ' + e.id)) || ac.includes('password') || ac.startsWith('cc-') || ac === 'one-time-code' || (getComputedStyle(e).webkitTextSecurity || 'none') !== 'none') e.dataset.znSecret = '1';
  const secret = e.dataset.znSecret === '1';
  const btn = e.tagName === 'INPUT' && /^(submit|image|button|reset)$/.test(type);
  const field = (e.tagName === 'INPUT' && !btn) || e.tagName === 'TEXTAREA';
  // everything a person would read as the button's meaning (the danger check sees all of it)
  const imgs = [...e.querySelectorAll('img[alt]')].map(i => i.alt).join(' ');
  const meaning = [field ? '' : (e.innerText || (btn ? e.value : '')), e.getAttribute('aria-label'), e.getAttribute('title'), e.getAttribute('alt'), imgs]
    .filter(Boolean).join(' ').replace(/\s+/g, ' ').trim();
  // the point clicked must be this element, not an overlay or whatever scrolled into its place
  const x = b.left + b.width / 2, y = b.top + b.height / 2, hit = document.elementFromPoint(x, y);
  return JSON.stringify({
    x, y, blocked: !hit || !(hit === e || e.contains(hit) || hit.contains(e)),
    text: meaning, href: (e.closest('a') || {}).href || '', form: !!f && !field, submit, secret,
  });
})()
""";
}
