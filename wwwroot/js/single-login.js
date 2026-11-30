/* One login at a time.
   - HemSingleLogin.ask(info): popup "Another session is active" with "Close previous session & log in".
   - A browser whose login was replaced on another device is signed out and sent to the home page. */
(function () {
    'use strict';
    if (window.HemSingleLogin) return;

    var AUTH_KEYS = ['jwt_token', 'jwtToken', 'user_session', 'user_menus', 'user_rights', 'token_expiry', 'user_role'];
    function clearStored() {
        AUTH_KEYS.forEach(function (k) {
            try { localStorage.removeItem(k); } catch (e) { }
            try { sessionStorage.removeItem(k); } catch (e) { }
        });
    }
    function esc(v) { return String(v == null ? '' : v).replace(/[&<>"']/g, function (c) { return { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]; }); }
    function when(iso) {
        var t = new Date(iso); if (isNaN(t)) return '';
        return t.toLocaleString('en-IN', { day: 'numeric', month: 'short', hour: 'numeric', minute: '2-digit' });
    }
    function ago(iso) {
        var t = new Date(iso); if (isNaN(t)) return '';
        var m = Math.max(0, Math.round((Date.now() - t.getTime()) / 60000));
        if (m < 1) return 'just now';
        if (m < 60) return m + ' min ago';
        var h = Math.round(m / 60); return h + (h === 1 ? ' hour ago' : ' hours ago');
    }

    var CSS = '#hslBackdrop{position:fixed;inset:0;background:rgba(20,16,40,.55);z-index:2000;display:grid;place-items:center;padding:16px;font-family:Poppins,system-ui,sans-serif}' +
        '#hslBox{background:#fff;border-radius:20px;max-width:420px;width:100%;box-shadow:0 24px 60px rgba(0,0,0,.3);overflow:hidden;animation:hslIn .18s ease}' +
        '@keyframes hslIn{from{transform:translateY(8px);opacity:0}to{transform:none;opacity:1}}' +
        '#hslBox .hsl-top{padding:22px 22px 10px;text-align:center}' +
        '#hslBox .hsl-ic{width:58px;height:58px;border-radius:50%;margin:0 auto 10px;display:grid;place-items:center;background:#FEF3DB;color:#B45309;font-size:28px}' +
        '#hslBox h3{margin:0;font-size:1.2rem;font-weight:700;color:#1f1b3a}' +
        '#hslBox p{margin:8px 0 0;color:#5b5876;font-size:.9rem;line-height:1.5}' +
        '#hslBox .hsl-dev{margin:14px 22px 0;padding:12px 14px;border:1px solid #ece8f6;border-radius:14px;background:#faf9fe;font-size:.86rem;color:#1f1b3a;text-align:left}' +
        '#hslBox .hsl-dev b{display:block;font-size:.95rem}' +
        '#hslBox .hsl-dev span{color:#6b6884}' +
        '#hslBox .hsl-btns{display:flex;flex-direction:column;gap:8px;padding:18px 22px 22px}' +
        '#hslBox button{border:0;border-radius:12px;height:46px;font-weight:600;font-size:.95rem;cursor:pointer}' +
        '#hslBox .hsl-go{background:#c0392b;color:#fff}#hslBox .hsl-go:hover{background:#a5301f}' +
        '#hslBox .hsl-cancel{background:#f1eff7;color:#1f1b3a}#hslBox .hsl-cancel:hover{background:#e6e2f3}' +
        '#hslNotice{position:fixed;left:50%;top:16px;transform:translateX(-50%);z-index:2001;background:#1f1b3a;color:#fff;padding:12px 18px;border-radius:14px;' +
        'box-shadow:0 10px 30px rgba(0,0,0,.25);font:600 .9rem Poppins,system-ui,sans-serif;max-width:calc(100% - 32px);display:flex;gap:10px;align-items:center}' +
        '#hslNotice button{background:none;border:0;color:#fff;opacity:.8;font-size:1.1rem;cursor:pointer}';
    function addCss() {
        if (document.getElementById('hslCss')) return;
        var st = document.createElement('style'); st.id = 'hslCss'; st.textContent = CSS; document.head.appendChild(st);
    }

    /** Shows the popup. Resolves true when the person chooses to close the previous session. */
    function ask(info) {
        info = info || {};
        addCss();
        return new Promise(function (resolve) {
            var old = document.getElementById('hslBackdrop'); if (old) old.remove();
            var wrap = document.createElement('div');
            wrap.id = 'hslBackdrop';
            wrap.setAttribute('role', 'dialog'); wrap.setAttribute('aria-modal', 'true'); wrap.setAttribute('aria-labelledby', 'hslTitle');
            wrap.innerHTML = '<div id="hslBox"><div class="hsl-top"><div class="hsl-ic" aria-hidden="true">&#9888;</div>' +
                '<h3 id="hslTitle">Another session is active</h3>' +
                '<p>This account is already logged in on another device. You can be logged in at only one place at a time.</p></div>' +
                '<div class="hsl-dev"><b>' + esc(info.device || 'Another device') + '</b>' +
                (info.since ? '<span>Logged in ' + esc(when(info.since)) + (info.lastActive ? ' · last active ' + esc(ago(info.lastActive)) : '') + '</span>' : '') + '</div>' +
                '<div class="hsl-btns"><button type="button" class="hsl-go">Close previous session &amp; log in here</button>' +
                '<button type="button" class="hsl-cancel">Cancel</button></div></div>';
            document.body.appendChild(wrap);
            var go = wrap.querySelector('.hsl-go'), cancel = wrap.querySelector('.hsl-cancel');
            function done(v) { document.removeEventListener('keydown', onKey); wrap.remove(); resolve(v); }
            function onKey(e) { if (e.key === 'Escape') done(false); }
            go.addEventListener('click', function () { done(true); });
            cancel.addEventListener('click', function () { done(false); });
            wrap.addEventListener('click', function (e) { if (e.target === wrap) done(false); });
            document.addEventListener('keydown', onKey);
            go.focus();
        });
    }

    /** True for the server's "account open on another device" answer. */
    function isBusy(status, body) { return status === 409 && body && body.code === 'ACTIVE_SESSION'; }

    function signedOutHere() {
        clearStored();
        if (location.pathname !== '/' || location.search.indexOf('signedOut=elsewhere') < 0)
            location.replace('/?signedOut=elsewhere');
    }

    // API calls from this browser after its login was replaced elsewhere.
    if (window.fetch) {
        var original = window.fetch;
        window.fetch = function () {
            return original.apply(this, arguments).then(function (res) {
                if (res.status === 401 && res.headers.get('X-Session-Replaced') === '1') signedOutHere();
                return res;
            });
        };
    }
    function hookJquery() {
        if (!window.jQuery || window.jQuery.__hslHooked) return;
        window.jQuery.__hslHooked = true;
        window.jQuery(document).ajaxError(function (e, xhr) {
            if (xhr && xhr.status === 401 && xhr.getResponseHeader && xhr.getResponseHeader('X-Session-Replaced') === '1') signedOutHere();
        });
    }
    hookJquery();
    document.addEventListener('DOMContentLoaded', hookJquery);

    // Home page after being signed out: forget the stored login and say why.
    function notice() {
        if (location.search.indexOf('signedOut=elsewhere') < 0) return;
        clearStored();
        addCss();
        var n = document.createElement('div');
        n.id = 'hslNotice'; n.setAttribute('role', 'status');
        n.innerHTML = '<span>You were logged out because this account was logged in on another device.</span><button type="button" aria-label="Close">&times;</button>';
        n.querySelector('button').addEventListener('click', function () { n.remove(); });
        document.body.appendChild(n);
        setTimeout(function () { if (n.parentNode) n.remove(); }, 9000);
        try { history.replaceState(null, '', location.pathname + location.hash); } catch (e) { }
    }
    if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', notice); else notice();

    window.HemSingleLogin = { ask: ask, isBusy: isBusy };
})();
