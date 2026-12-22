/*
 * HEM Sampark share sheet.
 * HemSamparkShare.open({ title, text, url, imageUrl, fileName, heading, note })
 *  - url: the public share link (relative or absolute)
 *  - text: message sent with the link
 *  - imageUrl: same-site image; on phones it can be shared as a picture
 */
(function () {
    'use strict';

    function abs(url) {
        if (!url) return '';
        try { return new URL(url, window.location.origin).href; } catch (e) { return url; }
    }

    function esc(v) {
        return String(v == null ? '' : v).replace(/[&<>"']/g, function (c) {
            return { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c];
        });
    }

    function copyText(text) {
        if (navigator.clipboard && window.isSecureContext) return navigator.clipboard.writeText(text);
        return new Promise(function (resolve, reject) {
            var t = document.createElement('textarea');
            t.value = text; t.setAttribute('readonly', ''); t.style.position = 'fixed'; t.style.opacity = '0';
            document.body.appendChild(t); t.select();
            try { document.execCommand('copy') ? resolve() : reject(); } catch (e) { reject(e); }
            t.remove();
        });
    }

    var lastFocus = null;

    function close() {
        var el = document.getElementById('hssBackdrop');
        if (el) el.remove();
        document.removeEventListener('keydown', onKey);
        if (lastFocus && lastFocus.focus) lastFocus.focus();
    }

    function onKey(e) { if (e.key === 'Escape') close(); }

    function open(opts) {
        opts = opts || {};
        close();
        lastFocus = document.activeElement;

        var url = abs(opts.url);
        var title = opts.title || 'HEM Sampark';
        var text = opts.text || title;
        var message = text + '\n' + url;
        var enc = encodeURIComponent;

        var apps = [
            { cls: 'hss-wa', icon: 'bi-whatsapp', label: 'WhatsApp', href: 'https://wa.me/?text=' + enc(message) },
            { cls: 'hss-fb', icon: 'bi-facebook', label: 'Facebook', href: 'https://www.facebook.com/sharer/sharer.php?u=' + enc(url) },
            { cls: 'hss-x', icon: 'bi-twitter-x', label: 'X', href: 'https://twitter.com/intent/tweet?text=' + enc(text) + '&url=' + enc(url) },
            { cls: 'hss-tg', icon: 'bi-telegram', label: 'Telegram', href: 'https://t.me/share/url?url=' + enc(url) + '&text=' + enc(text) },
            { cls: 'hss-mail', icon: 'bi-envelope-fill', label: 'Email', href: 'mailto:?subject=' + enc(title) + '&body=' + enc(message) }
        ];

        var canNative = !!navigator.share;
        var canFiles = canNative && !!navigator.canShare && !!opts.imageUrl;

        var html = '<div class="hss-sheet" role="dialog" aria-modal="true" aria-labelledby="hssTitle">' +
            '<div class="hss-head"><div style="flex:1"><h3 id="hssTitle">' + esc(opts.heading || 'Share') + '</h3>' +
            '<p>' + esc(title) + '</p></div>' +
            '<button type="button" class="hss-close" id="hssClose" aria-label="Close"><i class="bi bi-x-lg"></i></button></div>' +
            '<div class="hss-grid">' +
            apps.map(function (a) {
                return '<a class="hss-app" href="' + esc(a.href) + '" target="_blank" rel="noopener"><span class="hss-ic ' + a.cls + '"><i class="bi ' + a.icon + '"></i></span>' + a.label + '</a>';
            }).join('') +
            (canFiles ? '<button type="button" class="hss-app" id="hssImage"><span class="hss-ic hss-img"><i class="bi bi-image"></i></span>As picture</button>' : '') +
            (canNative ? '<button type="button" class="hss-app" id="hssMore"><span class="hss-ic hss-more"><i class="bi bi-three-dots"></i></span>More</button>' : '') +
            '</div>' +
            '<div class="hss-link"><input type="text" id="hssUrl" readonly aria-label="Share link" value="' + esc(url) + '">' +
            '<button type="button" id="hssCopy"><i class="bi bi-link-45deg"></i> Copy</button></div>' +
            (opts.note ? '<p class="hss-note">' + esc(opts.note) + '</p>' : '') +
            '</div>';

        var backdrop = document.createElement('div');
        backdrop.className = 'hss-backdrop';
        backdrop.id = 'hssBackdrop';
        backdrop.innerHTML = html;
        document.body.appendChild(backdrop);

        backdrop.addEventListener('click', function (e) { if (e.target === backdrop) close(); });
        document.addEventListener('keydown', onKey);
        document.getElementById('hssClose').addEventListener('click', close);
        document.getElementById('hssUrl').addEventListener('focus', function () { this.select(); });

        var copyBtn = document.getElementById('hssCopy');
        copyBtn.addEventListener('click', function () {
            copyText(url).then(function () {
                copyBtn.classList.add('is-done');
                copyBtn.innerHTML = '<i class="bi bi-check2"></i> Copied';
                setTimeout(function () { copyBtn.classList.remove('is-done'); copyBtn.innerHTML = '<i class="bi bi-link-45deg"></i> Copy'; }, 2000);
            }, function () {
                var input = document.getElementById('hssUrl'); input.focus(); input.select();
            });
        });

        var more = document.getElementById('hssMore');
        if (more) more.addEventListener('click', function () {
            navigator.share({ title: title, text: text, url: url }).then(close, function () { });
        });

        var img = document.getElementById('hssImage');
        if (img) img.addEventListener('click', function () {
            img.disabled = true;
            fetch(opts.imageUrl, { credentials: 'same-origin' })
                .then(function (r) { if (!r.ok) throw new Error('image'); return r.blob(); })
                .then(function (blob) {
                    var file = new File([blob], (opts.fileName || 'HEM-Sampark') + '.png', { type: blob.type || 'image/png' });
                    var data = { files: [file], title: title, text: message };
                    if (!navigator.canShare(data)) throw new Error('files');
                    return navigator.share(data);
                })
                .then(close, function () {
                    // Picture sharing is not supported here: share the link instead.
                    navigator.share({ title: title, text: text, url: url }).then(close, function () { });
                })
                .then(function () { img.disabled = false; });
        });

        document.getElementById('hssClose').focus();
    }

    window.HemSamparkShare = { open: open, close: close };
})();
