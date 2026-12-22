/* Notification bell (Views/Shared/Partials/_NotificationBell.cshtml). Polls /api/notifications/summary. */
(function () {
    'use strict';
    var root = document.getElementById('hfnBell');
    if (!root || root.dataset.init) return;
    root.dataset.init = '1';

    var API = '/api/notifications';
    var POLL_MS = 45000;
    var $ = function (id) { return document.getElementById(id); };
    var btn = $('hfnToggle'), panel = $('hfnPanel'), list = $('hfnList'), dlg = $('hfnDialog');
    var state = { items: [], unread: 0, latestId: null, timer: null, stopped: false, current: null };

    var ICON = { manual: 'bi-megaphone', mcq_assigned: 'bi-ui-checks', mcq_submitted: 'bi-check2-square', affiliate_bill: 'bi-receipt', affiliate_expense: 'bi-wallet2', bulk_upload: 'bi-cloud-arrow-up', hemsampark: 'bi-sunrise' };
    var CAT = { manual: 'Announcement', mcq_assigned: 'Teacher MCQ', mcq_submitted: 'MCQ submitted', affiliate_bill: 'Monthly bill', affiliate_expense: 'Expense', bulk_upload: 'Bulk upload', hemsampark: 'HEM Sampark' };
    window.HfnCategory = CAT;

    function esc(v) { return String(v == null ? '' : v).replace(/[&<>"']/g, function (c) { return { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]; }); }
    function safeLink(l) { return l && ((l[0] === '/' && l[1] !== '/') || /^https:\/\//i.test(l)) ? l : ''; }
    function ago(d) {
        var t = new Date(d); if (isNaN(t)) return '';
        var s = Math.max(0, (Date.now() - t.getTime()) / 1000);
        if (s < 60) return 'Just now';
        if (s < 3600) return Math.floor(s / 60) + ' min ago';
        if (s < 86400) return Math.floor(s / 3600) + ' h ago';
        if (s < 172800) return 'Yesterday';
        return t.toLocaleDateString('en-IN', { day: 'numeric', month: 'short', year: t.getFullYear() === new Date().getFullYear() ? undefined : 'numeric' });
    }
    window.HfnAgo = ago;
    function call(method, path, body) {
        var o = { method: method, credentials: 'same-origin', headers: { 'X-Requested-With': 'XMLHttpRequest' } };
        if (body !== undefined) { o.headers['Content-Type'] = 'application/json'; o.body = JSON.stringify(body); }
        return fetch(API + path, o).then(function (r) {
            if (r.status === 401) { stop(); throw new Error('signed out'); }
            return r.json().catch(function () { return {}; }).then(function (j) { if (!r.ok || j.success === false) throw new Error(j.message || 'Error'); return j; });
        });
    }

    function setCount(n) {
        state.unread = n;
        var c = $('hfnCount');
        c.hidden = n <= 0;
        c.textContent = n > 99 ? '99+' : n;
        $('hfnSr').textContent = n > 0 ? n + ' unread notifications' : 'Notifications';
        btn.title = n > 0 ? n + ' unread' : 'Notifications';
        $('hfnSub').textContent = n > 0 ? n + ' unread' : 'All caught up';
        $('hfnAll').disabled = n <= 0;
        document.dispatchEvent(new CustomEvent('hfn:count', { detail: n }));
    }

    function render() {
        if (!state.items.length) { list.innerHTML = '<div class="hfn-empty"><i class="bi bi-bell-slash"></i>No notifications yet.</div>'; return; }
        list.innerHTML = state.items.map(function (n) {
            return '<button type="button" class="hfn-item' + (n.isRead ? '' : ' is-unread') + '" data-id="' + n.id + '">' +
                '<span class="hfn-ic c-' + esc(n.category) + '"><i class="bi ' + (ICON[n.category] || 'bi-bell') + '"></i></span>' +
                '<span class="hfn-txt"><b>' + esc(n.title) + '</b><span>' + esc(n.message) + '</span><small>' + esc(ago(n.createdDate)) + ' · ' + esc(CAT[n.category] || 'Notification') + '</small></span></button>';
        }).join('');
    }

    function load(first) {
        if (state.stopped) return Promise.resolve();
        return call('GET', '/summary?take=10').then(function (j) {
            if (!j.ready) { root.hidden = true; stop(); return; }
            root.hidden = false;
            var isNew = state.latestId !== null && j.latestId > state.latestId && j.unread > 0;
            state.latestId = j.latestId; state.items = j.items || [];
            setCount(j.unread); render();
            if (isNew && !first) { btn.classList.remove('is-ring'); void btn.offsetWidth; btn.classList.add('is-ring'); }
        }).catch(function () { });
    }

    function schedule() {
        clearTimeout(state.timer);
        if (!state.stopped) state.timer = setTimeout(function () { (document.hidden ? Promise.resolve() : load()).then(schedule); }, POLL_MS);
    }
    function stop() { state.stopped = true; clearTimeout(state.timer); }

    // ------------------------------------------------------------ panel
    function open(on) {
        panel.hidden = !on; btn.setAttribute('aria-expanded', on ? 'true' : 'false');
        if (on) load();
    }
    btn.addEventListener('click', function (e) { e.stopPropagation(); open(panel.hidden); });
    document.addEventListener('click', function (e) { if (!panel.hidden && !root.contains(e.target)) open(false); });
    document.addEventListener('keydown', function (e) { if (e.key === 'Escape' && !panel.hidden) { open(false); btn.focus(); } });

    $('hfnAll').addEventListener('click', function () {
        call('POST', '/read-all').then(function () {
            state.items.forEach(function (n) { n.isRead = true; }); setCount(0); render();
            document.dispatchEvent(new CustomEvent('hfn:changed'));
        }).catch(function () { });
    });

    list.addEventListener('click', function (e) {
        var b = e.target.closest('[data-id]'); if (!b) return;
        var n = state.items.filter(function (x) { return x.id === +b.dataset.id; })[0];
        if (n) openItem(n);
    });

    /** Marks read, then goes to the link or shows the full message. Used by the bell and the "All notifications" page. */
    function openItem(n) {
        var done = n.isRead ? Promise.resolve() : call('POST', '/' + n.id + '/read', { read: true }).then(function (j) {
            n.isRead = true; setCount(j.unread); render(); document.dispatchEvent(new CustomEvent('hfn:changed'));
        }).catch(function () { });
        var link = safeLink(n.link);
        if (link && n.message.length <= 160) { done.then(function () { window.location.href = link; }); return; }
        done.then(function () { showDetail(n); });
    }
    window.HfnOpen = openItem;

    function showDetail(n) {
        state.current = n;
        $('hfnDCat').textContent = CAT[n.category] || 'Notification';
        $('hfnDTitle').textContent = n.title;
        $('hfnDMeta').textContent = new Date(n.createdDate).toLocaleString('en-IN', { day: 'numeric', month: 'short', year: 'numeric', hour: 'numeric', minute: '2-digit' }) + (n.createdByName ? ' · ' + n.createdByName : '');
        $('hfnDBody').textContent = n.message;
        var link = safeLink(n.link), go = $('hfnDGo');
        go.hidden = !link; go.href = link || '#';
        open(false);
        if (dlg.showModal) dlg.showModal(); else dlg.setAttribute('open', '');
    }
    $('hfnDClose').addEventListener('click', function () { dlg.close(); });
    dlg.addEventListener('click', function (e) { if (e.target === dlg) dlg.close(); });
    $('hfnDUnread').addEventListener('click', function () {
        var n = state.current; if (!n) return;
        call('POST', '/' + n.id + '/read', { read: false }).then(function (j) {
            n.isRead = false; setCount(j.unread); load(); dlg.close(); document.dispatchEvent(new CustomEvent('hfn:changed'));
        }).catch(function () { });
    });

    document.addEventListener('visibilitychange', function () { if (!document.hidden && !state.stopped) load(); });
    document.addEventListener('hfn:refresh', function () { load(); });

    load(true).then(schedule);
})();
