using System.Text.Json;

namespace MySmartWorkSpace.App.Browser;

/// <summary>JavaScript injected into the page. Elements get a stable data-grom-ref attribute so the model can address them.</summary>
internal static class BrowserScripts
{
    public const string Snapshot = """
        (() => {
          const visible = el => {
            const r = el.getBoundingClientRect();
            if (r.width <= 0 || r.height <= 0) return false;
            const s = getComputedStyle(el);
            return s.visibility !== 'hidden' && s.display !== 'none' && s.opacity !== '0';
          };
          const clean = t => (t || '').replace(/\s+/g, ' ').trim().slice(0, 150);
          const selector = 'a[href],button,input:not([type=hidden]),textarea,select,summary,[role=button],[role=link],[role=checkbox],[role=radio],[role=tab],[role=menuitem],[role=option],[role=switch],[role=textbox],[role=combobox],[role=searchbox],[contenteditable=""],[contenteditable=true],[onclick]';
          let counter = window.__gromRefCounter || 0;
          const elements = [];
          for (const el of document.querySelectorAll(selector)) {
            if (el.disabled || !visible(el)) continue;
            let ref = el.getAttribute('data-grom-ref');
            if (!ref) { ref = 'e' + (++counter); el.setAttribute('data-grom-ref', ref); }
            const tag = el.tagName.toLowerCase();
            const type = (el.getAttribute('type') || '').toLowerCase();
            let role = el.getAttribute('role');
            if (!role) {
              if (tag === 'a') role = 'link';
              else if (tag === 'input') role = ['checkbox', 'radio'].includes(type) ? type : (['submit', 'button', 'reset', 'image'].includes(type) ? 'button' : 'textbox');
              else if (tag === 'textarea' || el.isContentEditable) role = 'textbox';
              else if (tag === 'select') role = 'combobox';
              else role = tag;
            }
            let label = '';
            if (el.id) { const l = document.querySelector('label[for="' + CSS.escape(el.id) + '"]'); if (l) label = l.innerText; }
            if (!label && el.closest('label') && tag !== 'label') label = el.closest('label').innerText;
            const buttonValue = tag === 'input' && ['submit', 'button', 'reset'].includes(type) ? el.value : '';
            const name = clean(el.getAttribute('aria-label') || label || el.getAttribute('placeholder') || el.innerText || buttonValue || el.getAttribute('title') || el.getAttribute('alt') || el.getAttribute('name'));
            let value = null;
            if (type === 'checkbox' || type === 'radio') value = el.checked ? 'checked' : 'unchecked';
            else if (tag === 'select') value = el.options[el.selectedIndex] ? el.options[el.selectedIndex].text : '';
            else if (role === 'textbox') value = type === 'password' ? (el.value ? '********' : '') : (el.isContentEditable ? el.innerText : el.value);
            elements.push({ ref, role, name, value: value ? String(value).slice(0, 200) : null });
          }
          window.__gromRefCounter = counter;
          const text = (document.body ? document.body.innerText : '').replace(/\n{3,}/g, '\n\n');
          return { url: location.href, title: document.title, elements, text: text.slice(0, 4000) };
        })()
        """;

    public const string ReadText = "(document.body ? document.body.innerText : '')";

    /// <summary>Outlines the element with the given ref (and removes any previous outline); null only removes.</summary>
    public static string Highlight(string? elementRef) => $$"""
        ((ref) => {
          document.querySelectorAll('[data-msws-highlight]').forEach(e => { e.style.outline = e.getAttribute('data-msws-highlight'); e.removeAttribute('data-msws-highlight'); });
          if (!ref) return true;
          const el = document.querySelector('[data-grom-ref="' + ref + '"]');
          if (!el) return false;
          el.setAttribute('data-msws-highlight', el.style.outline || '');
          el.style.outline = '3px solid #E8A317';
          el.scrollIntoView({ block: 'center', behavior: 'smooth' });
          return true;
        })({{JsonSerializer.Serialize(elementRef)}})
        """;

    /// <summary>Scrolls the element into view and returns its viewport center, or an error string.</summary>
    public static string Locate(string elementRef) => $$"""
        ((ref) => {
          const el = document.querySelector('[data-grom-ref="' + ref + '"]');
          if (!el) return { error: 'Element ' + ref + ' not found. Take a new browser_snapshot.' };
          el.scrollIntoView({ block: 'center', inline: 'center' });
          const r = el.getBoundingClientRect();
          const tag = el.tagName.toLowerCase();
          return { x: r.left + r.width / 2, y: r.top + r.height / 2, width: r.width, height: r.height, tag,
                   label: (el.innerText || el.value || el.getAttribute('aria-label') || tag).replace(/\s+/g, ' ').trim().slice(0, 60) };
        })({{JsonSerializer.Serialize(elementRef)}})
        """;

    public static string ClickFallback(string elementRef) => $$"""
        ((ref) => { const el = document.querySelector('[data-grom-ref="' + ref + '"]'); if (!el) return false; el.click(); return true; })({{JsonSerializer.Serialize(elementRef)}})
        """;

    /// <summary>Focuses the element and clears it; for &lt;select&gt; sets the option directly. Returns 'select', 'ok' or an error.</summary>
    public static string PrepareType(string elementRef, string text) => $$"""
        ((ref, text) => {
          const el = document.querySelector('[data-grom-ref="' + ref + '"]');
          if (!el) return 'Error: element ' + ref + ' not found. Take a new browser_snapshot.';
          el.scrollIntoView({ block: 'center' });
          el.focus();
          if (el.tagName === 'SELECT') {
            const opt = Array.from(el.options).find(o => o.text.trim() === text || o.value === text);
            if (!opt) return 'Error: option "' + text + '" not found.';
            el.value = opt.value;
            el.dispatchEvent(new Event('input', { bubbles: true }));
            el.dispatchEvent(new Event('change', { bubbles: true }));
            return 'select';
          }
          if (el.isContentEditable) {
            const range = document.createRange(); range.selectNodeContents(el);
            const sel = window.getSelection(); sel.removeAllRanges(); sel.addRange(range);
          } else if (typeof el.select === 'function') {
            el.select();
          }
          return 'ok';
        })({{JsonSerializer.Serialize(elementRef)}}, {{JsonSerializer.Serialize(text)}})
        """;
}
