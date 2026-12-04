/* /Notifications (my inbox) and /Notifications/Manage (admin: send + track) */
(function () {
    'use strict';
    var API = '/api/notifications';
    var $ = function (id) { return document.getElementById(id); };
    var CAT = window.HfnCategory || { manual: 'Announcement', mcq_assigned: 'Teacher MCQ', mcq_submitted: 'MCQ submitted', affiliate_bill: 'Monthly bill', affiliate_expense: 'Expense', bulk_upload: 'Bulk upload' };
    var ICON = { manual: 'bi-megaphone', mcq_assigned: 'bi-ui-checks', mcq_submitted: 'bi-check2-square', affiliate_bill: 'bi-receipt', affiliate_expense: 'bi-wallet2', bulk_upload: 'bi-cloud-arrow-up' };

    function esc(v) { return String(v == null ? '' : v).replace(/[&<>"']/g, function (c) { return { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]; }); }
    function call(method, path, body) {
        var o = { method: method, credentials: 'same-origin', headers: { 'X-Requested-With': 'XMLHttpRequest' } };
        if (body !== undefined) { o.headers['Content-Type'] = 'application/json'; o.body = JSON.stringify(body); }
        return fetch(API + path, o).then(function (r) {
            if (r.status === 401) { window.location.href = '/'; throw new Error('Session expired'); }
            return r.json().catch(function () { return {}; }).then(function (j) { if (!r.ok || j.success === false) throw new Error(j.message || 'Something went wrong. Please try again.'); return j; });
        });
    }
    function toast(icon, text) {
        if (window.Swal) Swal.fire({ toast: true, position: 'top-end', icon: icon, title: text, showConfirmButton: false, timer: 3500 });
        else alert(text);
    }
    function dt(d) { var t = d ? new Date(d) : null; return t && !isNaN(t) ? t.toLocaleString('en-IN', { day: 'numeric', month: 'short', year: 'numeric', hour: 'numeric', minute: '2-digit' }) : ''; }
    function ago(d) { return window.HfnAgo ? window.HfnAgo(d) : dt(d); }
    function pct(a, b) { return b > 0 ? Math.round(a * 100 / b) : 0; }
    function pager(el, page, size, total, go) {
        var pages = Math.max(1, Math.ceil(total / size));
        el.innerHTML = total ? '<span>' + ((page - 1) * size + 1) + '–' + Math.min(page * size, total) + ' of ' + total + '</span><div>' +
            '<button type="button" class="nf-btn sm is-light" data-p="' + (page - 1) + '"' + (page <= 1 ? ' disabled' : '') + ' style="border:1px solid var(--hfn-line)"><i class="bi bi-chevron-left"></i> Prev</button>' +
            '<button type="button" class="nf-btn sm is-light" data-p="' + (page + 1) + '"' + (page >= pages ? ' disabled' : '') + ' style="border:1px solid var(--hfn-line)">Next <i class="bi bi-chevron-right"></i></button></div>' : '';
        el.onclick = function (e) { var b = e.target.closest('[data-p]'); if (b && !b.disabled) go(+b.dataset.p); };
    }

    // =================================================================== inbox
    if ($('nfInbox') && $('nfList')) {
        var ib = { f: 'all', page: 1, size: 20, items: [] };
        var loadInbox = function () {
            return call('GET', '?unread=' + (ib.f === 'unread') + '&page=' + ib.page + '&size=' + ib.size).then(function (j) {
                ib.items = j.items || [];
                $('nfUnread').textContent = j.unreadCount ? '(' + j.unreadCount + ')' : '';
                if (ib.f === 'all') $('nfTotal').textContent = j.total ? '(' + j.total + ')' : '';
                $('nfReadAll').disabled = !j.unreadCount;
                $('nfList').innerHTML = ib.items.length ? ib.items.map(function (n) {
                    return '<button type="button" class="hfn-item' + (n.isRead ? '' : ' is-unread') + '" data-id="' + n.id + '">' +
                        '<span class="hfn-ic c-' + esc(n.category) + '"><i class="bi ' + (ICON[n.category] || 'bi-bell') + '"></i></span>' +
                        '<span class="hfn-txt"><b>' + esc(n.title) + '</b><span>' + esc(n.message) + '</span>' +
                        '<small>' + esc(dt(n.createdDate)) + ' · ' + esc(CAT[n.category] || 'Notification') + (n.isRead && n.readDate ? ' · read ' + esc(ago(n.readDate)) : '') + '</small></span></button>';
                }).join('') : '<div class="hfn-empty"><i class="bi bi-bell-slash"></i>' + (ib.f === 'unread' ? 'No unread notifications.' : 'No notifications yet.') + '</div>';
                pager($('nfPager'), ib.page, ib.size, j.total, function (p) { ib.page = p; loadInbox(); });
            }).catch(function (e) { $('nfList').innerHTML = '<div class="hfn-empty">' + esc(e.message) + '</div>'; });
        };
        document.querySelectorAll('#nfInbox [data-f]').forEach(function (b) {
            b.addEventListener('click', function () {
                ib.f = b.dataset.f; ib.page = 1;
                document.querySelectorAll('#nfInbox [data-f]').forEach(function (x) { x.classList.toggle('active', x === b); });
                loadInbox();
            });
        });
        $('nfList').addEventListener('click', function (e) {
            var b = e.target.closest('[data-id]'); if (!b) return;
            var n = ib.items.filter(function (x) { return x.id === +b.dataset.id; })[0];
            if (n && window.HfnOpen) window.HfnOpen(n);
        });
        $('nfReadAll').addEventListener('click', function () {
            call('POST', '/read-all').then(function (j) { toast('success', j.message); loadInbox(); document.dispatchEvent(new CustomEvent('hfn:refresh')); })
                .catch(function (e) { toast('error', e.message); });
        });
        document.addEventListener('hfn:changed', loadInbox);
        loadInbox();
    }

    // =================================================================== manage
    if (!$('nfManage') || !$('nfSend')) return;
    var m = { type: 'role', picked: [], options: [], active: -1, reachTimer: null };
    var LABEL = { role: 'Pick roles', institute: 'Pick schools', student: 'Search and pick students', user: 'Search and pick users', admin: 'Pick admin users' };
    var HOLDER = { role: 'Search roles', institute: 'Search school name or ID', student: 'Type a name, username, mobile or ID', user: 'Type a name, mobile, email or ID', admin: 'Search admin name or email' };

    document.querySelectorAll('#nfManage [data-tab]').forEach(function (b) {
        b.addEventListener('click', function () {
            document.querySelectorAll('#nfManage [data-tab]').forEach(function (x) { x.classList.toggle('active', x === b); });
            $('nfSend').hidden = b.dataset.tab !== 'send'; $('nfHistory').hidden = b.dataset.tab !== 'history';
            if (b.dataset.tab === 'history') loadHistory();
        });
    });

    function setType(t) {
        m.type = t; m.picked = []; renderChips();
        $('nfPickLabel').textContent = LABEL[t]; $('nfSearch').placeholder = HOLDER[t]; $('nfSearch').value = '';
        $('nfAudWrap').hidden = t !== 'institute';
        $('nfOptions').hidden = true;
        if (t === 'role' || t === 'admin' || t === 'institute') search('');
    }
    document.querySelectorAll('input[name=nfType]').forEach(function (r) { r.addEventListener('change', function () { setType(r.value); }); });
    $('nfAud').addEventListener('change', estimate);

    var searchTimer;
    function search(q) {
        clearTimeout(searchTimer);
        searchTimer = setTimeout(function () {
            if ((m.type === 'student' || m.type === 'user') && q.trim().length < 2) { m.options = []; drawOptions(true); return; }
            call('GET', '/admin/options?type=' + m.type + '&q=' + encodeURIComponent(q)).then(function (j) { m.options = j.items || []; m.active = -1; drawOptions(); })
                .catch(function (e) { $('nfOptions').innerHTML = '<div class="hfn-empty">' + esc(e.message) + '</div>'; });
        }, 250);
    }
    function isPicked(v) { return m.picked.some(function (p) { return p.value === v; }); }
    function drawOptions(hint) {
        var box = $('nfOptions');
        if (document.activeElement !== $('nfSearch')) { box.hidden = true; return; }
        box.hidden = false;
        box.innerHTML = hint ? '<div class="hfn-empty" style="padding:14px">Type at least 2 letters to search.</div>'
            : m.options.length ? m.options.map(function (o, i) {
                return '<button type="button" class="nf-opt' + (isPicked(o.value) ? ' is-picked' : '') + (i === m.active ? ' is-active' : '') + '" data-v="' + esc(o.value) + '">' +
                    '<span style="min-width:0"><b>' + esc(o.label || o.value) + '</b>' + (o.sub ? '<small>' + esc(o.sub) + '</small>' : '') + '</span>' +
                    (isPicked(o.value) ? '<i class="bi bi-check-lg tick"></i>' : '') + '</button>';
            }).join('') : '<div class="hfn-empty" style="padding:14px">Nothing found.</div>';
    }
    $('nfSearch').addEventListener('input', function () { search(this.value); });
    $('nfSearch').addEventListener('focus', function () { if (m.options.length || m.type === 'role' || m.type === 'admin' || m.type === 'institute') { if (!m.options.length) search(this.value); else drawOptions(); } });
    $('nfSearch').addEventListener('keydown', function (e) {
        if (e.key === 'ArrowDown' || e.key === 'ArrowUp') { e.preventDefault(); m.active = Math.max(0, Math.min(m.options.length - 1, m.active + (e.key === 'ArrowDown' ? 1 : -1))); drawOptions(); }
        else if (e.key === 'Enter') { e.preventDefault(); if (m.options[m.active]) toggle(m.options[m.active]); }
        else if (e.key === 'Escape') $('nfOptions').hidden = true;
    });
    document.addEventListener('click', function (e) { if (!e.target.closest('.nf-picker')) $('nfOptions').hidden = true; });
    $('nfOptions').addEventListener('mousedown', function (e) { e.preventDefault(); });   // keep focus in the box
    $('nfOptions').addEventListener('click', function (e) {
        var b = e.target.closest('[data-v]'); if (!b) return;
        var o = m.options.filter(function (x) { return x.value === b.dataset.v; })[0];
        if (o) toggle(o);
    });
    function toggle(o) {
        if (isPicked(o.value)) m.picked = m.picked.filter(function (p) { return p.value !== o.value; });
        else m.picked.push({ value: o.value, label: o.label || o.value });
        renderChips(); drawOptions();
    }
    function renderChips() {
        $('nfChips').innerHTML = m.picked.map(function (p) {
            return '<span class="nf-chip"><span>' + esc(p.label) + '</span><button type="button" data-rm="' + esc(p.value) + '" aria-label="Remove ' + esc(p.label) + '"><i class="bi bi-x"></i></button></span>';
        }).join('');
        estimate();
    }
    $('nfChips').addEventListener('click', function (e) {
        var b = e.target.closest('[data-rm]'); if (!b) return;
        m.picked = m.picked.filter(function (p) { return p.value !== b.dataset.rm; }); renderChips();
    });
    function body(extra) {
        var b = { targetType: m.type, audience: $('nfAud').value, targets: m.picked.map(function (p) { return { value: p.value, label: p.label }; }) };
        for (var k in extra || {}) b[k] = extra[k];
        return b;
    }
    function estimate() {
        clearTimeout(m.reachTimer);
        if (!m.picked.length) { $('nfReach').textContent = 'Nothing picked yet.'; return; }
        $('nfReach').textContent = 'Counting…';
        m.reachTimer = setTimeout(function () {
            call('POST', '/admin/estimate', body()).then(function (j) {
                $('nfReach').innerHTML = '<i class="bi bi-people"></i> Will reach <b>' + j.count + '</b> ' + (j.count === 1 ? 'person' : 'people') + ' right now.';
            }).catch(function (e) { $('nfReach').textContent = e.message; });
        }, 300);
    }

    function preview() {
        $('pvTitle').textContent = $('nfTitle').value.trim() || 'Title';
        $('pvMsg').textContent = $('nfMsg').value.trim() || 'Message';
        $('nfMsgN').textContent = $('nfMsg').value.length;
    }
    $('nfTitle').addEventListener('input', preview); $('nfMsg').addEventListener('input', preview);

    $('nfSendBtn').addEventListener('click', function () {
        var link = $('nfLink').value.trim();
        var err = !m.picked.length ? 'Please pick who gets this notification.'
            : !$('nfTitle').value.trim() ? 'Please enter a title.'
            : !$('nfMsg').value.trim() ? 'Please enter a message.'
            : link && !((link[0] === '/' && link[1] !== '/') || /^https:\/\//i.test(link)) ? 'The link must start with / or https://' : '';
        $('nfErr').textContent = err;
        if (err) return;
        var go = function () {
            var btn = $('nfSendBtn'); btn.disabled = true;
            call('POST', '/admin/send', body({ title: $('nfTitle').value.trim(), message: $('nfMsg').value.trim(), link: link || null }))
                .then(function (j) {
                    toast('success', j.message);
                    $('nfTitle').value = ''; $('nfMsg').value = ''; $('nfLink').value = ''; m.picked = []; renderChips(); preview();
                    document.dispatchEvent(new CustomEvent('hfn:refresh'));
                }).catch(function (e) { $('nfErr').textContent = e.message; })
                .finally(function () { btn.disabled = false; });
        };
        if (window.Swal) Swal.fire({ title: 'Send this notification?', text: $('nfReach').textContent, icon: 'question', showCancelButton: true, confirmButtonText: 'Send', confirmButtonColor: '#4B2E83' })
            .then(function (r) { if (r.isConfirmed) go(); });
        else if (confirm('Send this notification?')) go();
    });

    // ------------------------------------------------------------ history
    var h = { page: 1, size: 20, items: [] };
    function statusPill(n) {
        return n.status === 'sent' ? '<span class="nf-pill ok">Sent</span>' : n.status === 'failed' ? '<span class="nf-pill bad" title="' + esc(n.error || '') + '">Failed</span>' : '<span class="nf-pill warn">Sending…</span>';
    }
    function loadHistory() {
        call('GET', '/admin/history?page=' + h.page + '&size=' + h.size + '&q=' + encodeURIComponent($('hSearch').value.trim()) + '&category=' + $('hCat').value).then(function (j) {
            h.items = j.items || [];
            $('hRows').innerHTML = h.items.length ? h.items.map(function (n) {
                var p = pct(n.readCount, n.recipientCount);
                return '<tr class="is-click" data-id="' + n.id + '"><td><b>' + esc(n.title) + '</b><span class="nf-clip">' + esc(n.message) + '</span><span class="nf-pill cat mt-1">' + esc(CAT[n.category] || n.category) + '</span></td>' +
                    '<td>' + esc(n.targetSummary || '') + (n.createdByName ? '<small>by ' + esc(n.createdByName) + '</small>' : '') + '</td>' +
                    '<td style="white-space:nowrap">' + esc(dt(n.createdDate)) + '</td>' +
                    '<td class="num">' + n.recipientCount + '</td>' +
                    '<td style="min-width:120px"><small>' + n.readCount + ' read · ' + p + '%</small><div class="nf-bar"><i style="width:' + p + '%"></i></div></td>' +
                    '<td>' + statusPill(n) + '</td></tr>';
            }).join('') : '<tr><td colspan="6" class="text-center py-4 text-muted">No notifications yet.</td></tr>';
            pager($('hPager'), h.page, h.size, j.total, function (pg) { h.page = pg; loadHistory(); });
            if (h.items.some(function (n) { return n.status === 'queued'; })) setTimeout(function () { if (!$('nfHistory').hidden) loadHistory(); }, 3000);
        }).catch(function (e) { $('hRows').innerHTML = '<tr><td colspan="6" class="text-danger">' + esc(e.message) + '</td></tr>'; });
    }
    var hTimer;
    $('hSearch').addEventListener('input', function () { clearTimeout(hTimer); hTimer = setTimeout(function () { h.page = 1; loadHistory(); }, 300); });
    $('hCat').addEventListener('change', function () { h.page = 1; loadHistory(); });
    $('hRows').addEventListener('click', function (e) { var r = e.target.closest('[data-id]'); if (r) openTrack(+r.dataset.id); });

    // ------------------------------------------------------------ tracking dialog
    var t = { id: 0, filter: '', page: 1, size: 50 }, dlg = $('tDialog');
    function openTrack(id) {
        t.id = id; t.filter = ''; t.page = 1; $('tSearch').value = '';
        dlg.querySelectorAll('[data-rf]').forEach(function (x) { x.classList.toggle('active', x.dataset.rf === ''); });
        $('tTitle').textContent = 'Loading…'; $('tRows').innerHTML = '';
        if (!dlg.open) dlg.showModal();
        loadTrack();
    }
    function loadTrack() {
        call('GET', '/admin/history/' + t.id + '?filter=' + t.filter + '&page=' + t.page + '&size=' + t.size + '&q=' + encodeURIComponent($('tSearch').value.trim())).then(function (j) {
            var n = j.item;
            $('tCat').textContent = CAT[n.category] || n.category;
            $('tTitle').textContent = n.title;
            $('tMeta').textContent = dt(n.createdDate) + (n.createdByName ? ' · by ' + n.createdByName : '') + ' · ' + (n.targetSummary || '');
            $('tMsg').innerHTML = esc(n.message) + (n.link ? '<div class="mt-2"><small class="text-muted">Link:</small> <code>' + esc(n.link) + '</code></div>' : '') +
                (j.targets && j.targets.length ? '<div class="mt-2"><small class="text-muted">Sent to:</small> ' + j.targets.map(function (x) {
                    return '<span class="nf-pill cat me-1">' + esc(x.type) + ': ' + esc(x.label || x.value) + (x.audience && x.audience !== 'all' ? ' (' + esc(x.audience) + ')' : '') + '</span>';
                }).join('') + '</div>' : '');
            $('tStats').innerHTML = '<div><b>' + n.recipientCount + '</b><small>Delivered</small></div><div><b>' + n.readCount + '</b><small>Read</small></div><div><b>' + (n.recipientCount - n.readCount) + '</b><small>Unread</small></div>';
            $('tRows').innerHTML = j.recipients.length ? j.recipients.map(function (r) {
                return '<tr><td><b>' + esc(r.name || ('#' + r.recipientId)) + '</b><small>' + esc(r.detail || '') + '</small></td>' +
                    '<td>' + (r.kind === 'admin' ? 'Admin panel' : 'Portal user') + ' <small>ID ' + r.recipientId + '</small></td>' +
                    '<td style="white-space:nowrap">' + esc(dt(r.deliveredDate)) + '</td>' +
                    '<td>' + (r.isRead ? '<span class="nf-pill ok">Read</span><small>' + esc(dt(r.readDate)) + '</small>' : '<span class="nf-pill warn">Unread</span>') + '</td></tr>';
            }).join('') : '<tr><td colspan="4" class="text-center py-4 text-muted">' + (n.status === 'queued' ? 'Still sending…' : 'No recipients.') + '</td></tr>';
            pager($('tPager'), t.page, t.size, j.total, function (p) { t.page = p; loadTrack(); });
        }).catch(function (e) { $('tTitle').textContent = e.message; });
    }
    dlg.querySelectorAll('[data-rf]').forEach(function (b) {
        b.addEventListener('click', function () {
            t.filter = b.dataset.rf; t.page = 1;
            dlg.querySelectorAll('[data-rf]').forEach(function (x) { x.classList.toggle('active', x === b); });
            loadTrack();
        });
    });
    var tTimer;
    $('tSearch').addEventListener('input', function () { clearTimeout(tTimer); tTimer = setTimeout(function () { t.page = 1; loadTrack(); }, 300); });
    $('tClose').addEventListener('click', function () { dlg.close(); });
    dlg.addEventListener('click', function (e) { if (e.target === dlg) dlg.close(); });

    setType('role'); preview();
})();
