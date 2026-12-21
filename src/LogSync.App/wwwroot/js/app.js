// LogSync köprü betiği: sürükle-bırak ve klavye kısayolları. Ağa çıkmaz, dış kaynak yüklemez.
(function () {
    let dragDepth = 0;
    const root = () => document.documentElement;

    window.addEventListener('dragenter', e => {
        if (!e.dataTransfer || !Array.from(e.dataTransfer.types).includes('Files')) return;
        e.preventDefault();
        dragDepth++;
        root().classList.add('dragging');
    });
    window.addEventListener('dragover', e => {
        e.preventDefault();
        if (e.dataTransfer) e.dataTransfer.dropEffect = 'copy';
    });
    window.addEventListener('dragleave', () => {
        dragDepth = Math.max(0, dragDepth - 1);
        if (dragDepth === 0) root().classList.remove('dragging');
    });
    window.addEventListener('drop', e => {
        e.preventDefault();
        dragDepth = 0;
        root().classList.remove('dragging');
        const files = e.dataTransfer ? e.dataTransfer.files : null;
        if (files && files.length > 0 && window.chrome && chrome.webview && chrome.webview.postMessageWithAdditionalObjects) {
            // WebView2, File nesnelerini .NET tarafına CoreWebView2File (tam yol) olarak iletir.
            chrome.webview.postMessageWithAdditionalObjects('logsync:files-dropped', files);
        }
    });

    let shortcutTarget = null;

    // Boyutlar kökteki CSS değişkenlerinde durur; Blazor yeniden çizse de kaybolmaz.
    const VARS = {
        'w-side': { sign: 1, min: 180, max: () => Math.min(560, innerWidth - 500) },
        'w-detail': { sign: -1, min: 260, max: () => innerWidth - document.querySelector('.sidebar').offsetWidth - 240 },
        'h-detail': { sign: -1, min: 140, max: () => innerHeight - 194 },
        'c-time': { sign: 1, min: 60, max: () => 240 },
        'c-status': { sign: -1, min: 44, max: () => 220 },
        'c-file': { sign: -1, min: 50, max: () => 420 }
    };
    const clamp = (v, a, b) => Math.max(a, Math.min(Math.max(a, b), v));
    const setVar = (n, v) => v === null ? root().style.removeProperty('--' + n) : root().style.setProperty('--' + n, v);

    function saveLayout() {
        const out = {};
        for (const n of [...Object.keys(VARS), 'split-pair']) {
            const v = root().style.getPropertyValue('--' + n);
            if (v) out[n] = v;
        }
        if (shortcutTarget) shortcutTarget.invokeMethodAsync('OnLayoutChanged', out);
    }

    function startSize(name, el) {
        if (name === 'w-side') return document.querySelector('.sidebar').offsetWidth;
        if (name === 'w-detail') return document.querySelector('.detail').offsetWidth;
        if (name === 'h-detail') return document.querySelector('.detail').offsetHeight;
        return el.parentElement.offsetWidth;
    }

    window.addEventListener('pointerdown', e => {
        const el = e.target instanceof Element ? e.target.closest('.splitter') : null;
        if (!el || e.button !== 0) return;
        e.preventDefault();
        const name = el.dataset.split, vertical = el.classList.contains('v');
        const at = ev => vertical ? ev.clientX : ev.clientY;
        const from = at(e);
        let move;
        if (name === 'file') {
            const a = el.parentElement, b = a.nextElementSibling;
            const wa = a.offsetWidth, total = wa + b.offsetWidth, min = 200;
            // Tüm sütunlar o anki genişliğine sabitlenir; yalnız iki komşu değişir.
            const cols = Array.from(a.parentElement.children), widths = cols.map(c => c.offsetWidth);
            cols.forEach((c, i) => { c.style.minWidth = min + 'px'; c.style.flex = widths[i] + ' 0 ' + widths[i] + 'px'; });
            move = d => {
                const w = clamp(wa + d, min, total - min);
                a.style.flex = w + ' 0 ' + w + 'px';
                b.style.flex = (total - w) + ' 0 ' + (total - w) + 'px';
            };
        } else if (name === 'split-pair') {
            const box = el.parentElement.getBoundingClientRect();
            const size = vertical ? box.width : box.height, start = vertical ? box.left : box.top;
            move = d => setVar(name, clamp((from + d - start) / size * 100, 10, 90).toFixed(1) + '%');
        } else {
            const v = VARS[name], size = startSize(name, el);
            move = d => setVar(name, Math.round(clamp(size + v.sign * d, v.min, v.max())) + 'px');
        }
        el.setPointerCapture(e.pointerId);
        el.classList.add('active');
        root().classList.add('resizing', vertical ? 'x' : 'y');
        let moved = false;
        const onMove = ev => { const d = at(ev) - from; if (d !== 0 || moved) { moved = true; move(d); } };
        const done = () => {
            el.removeEventListener('pointermove', onMove);
            el.removeEventListener('lostpointercapture', done);
            el.classList.remove('active');
            root().classList.remove('resizing', 'x', 'y');
            if (moved && name !== 'file') saveLayout();
        };
        el.addEventListener('pointermove', onMove);
        el.addEventListener('lostpointercapture', done);
    });

    // Zaman çizelgesi: tıklama o ana gider, sürükleme aralık seçer (konumlar 0–1 olarak iletilir).
    window.addEventListener('pointerdown', e => {
        const plot = e.target instanceof Element ? e.target.closest('[data-timeline]') : null;
        if (!plot || e.button !== 0 || !shortcutTarget) return;
        e.preventDefault();
        const box = plot.getBoundingClientRect();
        const pos = ev => Math.max(0, Math.min(1, (ev.clientX - box.left) / box.width));
        const start = pos(e);
        let end = start, sel = null, finished = false;
        const onMove = ev => {
            end = pos(ev);
            if (!sel && Math.abs(end - start) * box.width < 5) return;
            if (!sel) { sel = document.createElement('div'); sel.className = 'timeline-sel'; document.body.appendChild(sel); }
            sel.style.cssText = `left:${box.left + Math.min(start, end) * box.width}px;top:${box.top}px;width:${Math.abs(end - start) * box.width}px;height:${box.height}px`;
        };
        const stop = cancelled => {
            if (finished) return;
            finished = true;
            plot.removeEventListener('pointermove', onMove);
            plot.removeEventListener('pointerup', onUp);
            plot.removeEventListener('pointercancel', onCancel);
            if (sel) sel.remove();
            if (cancelled) return;
            if (sel && Math.abs(end - start) * box.width >= 5) shortcutTarget.invokeMethodAsync('OnTimelineRange', start, end);
            else if (!sel) shortcutTarget.invokeMethodAsync('OnTimelineJump', start);
        };
        const onUp = () => stop(false), onCancel = () => stop(true);
        plot.addEventListener('pointermove', onMove);
        plot.addEventListener('pointerup', onUp);
        plot.addEventListener('pointercancel', onCancel);
        plot.setPointerCapture(e.pointerId);
    });

    window.addEventListener('dblclick', e => {
        const el = e.target instanceof Element ? e.target.closest('.splitter') : null;
        if (!el) return;
        if (el.dataset.split === 'file') {
            for (const c of el.parentElement.parentElement.children) { c.style.flex = ''; c.style.minWidth = ''; }
            return;
        }
        setVar(el.dataset.split, null);
        saveLayout();
    });

    window.logsync = {
        registerShortcuts: (dotnetRef) => { shortcutTarget = dotnetRef; },
        setTheme: (t) => { root().dataset.theme = t; },
        setLayout: (layout) => {
            for (const [n, v] of Object.entries(layout || {}))
                if ((n in VARS || n === 'split-pair') && /^[\d.]+(px|%)$/.test(v)) setVar(n, v);
        },
        focus: (id) => { const el = document.getElementById(id); if (el) { el.focus(); el.select && el.select(); } },
        scrollIntoView: (id) => { const el = document.getElementById(id); if (el) el.scrollIntoView({ block: 'nearest' }); },
        // Sanal listede hedef satır henüz çizilmemiş olabilir; konum sıra numarasından hesaplanır.
        scrollToRow: (el, index, rowHeight) => {
            if (!el) return;
            const top = index * rowHeight;
            if (top < el.scrollTop || top + rowHeight > el.scrollTop + el.clientHeight)
                el.scrollTop = Math.max(0, top - el.clientHeight / 2);
        },
        scrollToFirstMark: (containerId) => {
            const c = document.getElementById(containerId);
            const m = c ? c.querySelector('mark') : null;
            if (m) m.scrollIntoView({ block: 'center' });
        }
    };

    window.addEventListener('keydown', e => {
        if (!shortcutTarget) return;
        const k = e.key.toLowerCase();
        let name = null;
        if (e.ctrlKey && k === 'o') name = 'open';
        else if (e.ctrlKey && k === 'f') name = 'find';
        else if (e.ctrlKey && k === 'e') name = 'export';
        else if (e.ctrlKey && k === 'l') name = 'clear-filters';
        else if (k === 'f8') name = e.shiftKey ? 'error-prev' : 'error-next';
        else if (k === 'escape') name = 'escape';
        else if (!e.ctrlKey && !e.altKey && (k === 'arrowdown' || k === 'arrowup') &&
                 !(e.target instanceof HTMLInputElement) && !(e.target instanceof HTMLTextAreaElement)) name = k;
        if (name) {
            e.preventDefault();
            shortcutTarget.invokeMethodAsync('OnShortcut', name);
        }
    });
})();
