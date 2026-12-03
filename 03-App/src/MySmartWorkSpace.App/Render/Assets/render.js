// Bridge between the host app and the bundled libraries. Called through Runtime.evaluate with plain JSON data;
// nothing from the model is ever evaluated as code.
(function () {
  const stage = document.getElementById('stage');

  function fail(e) {
    return { ok: false, error: String((e && e.message) || e) };
  }

  window.renderChart = function (opt) {
    try {
      stage.innerHTML = '';
      stage.style.width = opt.width + 'px';
      const wrap = document.createElement('div');
      wrap.style.position = 'relative';
      wrap.style.width = opt.width + 'px';
      wrap.style.height = opt.height + 'px';
      const canvas = document.createElement('canvas');
      wrap.appendChild(canvas);
      stage.appendChild(wrap);
      Chart.defaults.animation = false;
      Chart.defaults.font.family = '"Segoe UI Variable Text", "Segoe UI", sans-serif';
      Chart.defaults.font.size = 14;
      const config = opt.config;
      config.options = config.options || {};
      config.options.animation = false;
      config.options.responsive = true;
      config.options.maintainAspectRatio = false;
      const chart = new Chart(canvas, config);
      chart.update('none');
      return { ok: true };
    } catch (e) {
      return fail(e);
    }
  };

  window.renderMermaid = async function (opt) {
    try {
      stage.innerHTML = '';
      stage.style.width = '';
      // Plain SVG text (no foreignObject) keeps saved SVGs portable; mind maps only lay out correctly with HTML labels.
      const html = /^\s*mindmap/i.test(opt.text);
      mermaid.initialize({
        startOnLoad: false,
        securityLevel: 'strict',
        suppressErrorRendering: true,
        theme: opt.dark ? 'dark' : 'default',
        fontFamily: '"Segoe UI Variable Text", "Segoe UI", sans-serif',
        htmlLabels: html,
        flowchart: { htmlLabels: html },
        });
      const result = await mermaid.render('m' + Date.now(), opt.text);
      stage.innerHTML = result.svg;
      const svg = stage.querySelector('svg');
      if (!svg) {
        return { ok: false, error: 'no diagram produced' };
      }
      // Fixed pixel size (not 100 %): the stage shrinks to the diagram, and a saved SVG has a size of its own.
      const box = svg.viewBox && svg.viewBox.baseVal && svg.viewBox.baseVal.width ? svg.viewBox.baseVal : svg.getBoundingClientRect();
      const natural = Math.max(1, Math.ceil(box.width));
      const naturalHeight = Math.max(1, Math.ceil(box.height));
      svg.removeAttribute('style');
      svg.setAttribute('width', String(natural));
      svg.setAttribute('height', String(naturalHeight));
      const svgText = svg.outerHTML;
      if (natural > opt.maxWidth) {
        svg.setAttribute('width', String(opt.maxWidth));
        svg.setAttribute('height', String(Math.ceil(naturalHeight * opt.maxWidth / natural)));
      }
      // A saved SVG with foreignObject (HTML labels) would not open in vector editors, so none is offered then.
      return { ok: true, svg: svgText.includes('foreignObject') ? null : svgText };
    } catch (e) {
      return fail(e);
    }
  };
})();
