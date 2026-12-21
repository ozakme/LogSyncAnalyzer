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
    window.logsync = {
        registerShortcuts: (dotnetRef) => { shortcutTarget = dotnetRef; },
        setTheme: (t) => { root().dataset.theme = t; },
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
        else if (k === 'escape') name = 'escape';
        else if (!e.ctrlKey && !e.altKey && (k === 'arrowdown' || k === 'arrowup') &&
                 !(e.target instanceof HTMLInputElement) && !(e.target instanceof HTMLTextAreaElement)) name = k;
        if (name) {
            e.preventDefault();
            shortcutTarget.invokeMethodAsync('OnShortcut', name);
        }
    });
})();
