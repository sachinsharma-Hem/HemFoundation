/* =====================================================================
   Inventory Management (admin) – all pages.
   The page is chosen by data-page on this script tag. Data comes from /api/inventory.
   Buttons are shown only when the admin has that right (Role & Rights).
   ===================================================================== */
(function () {
    'use strict';
    const PAGE = (document.currentScript && document.currentScript.dataset.page) || 'none';
    const API = '/api/inventory';
    const PAGES = [
        ['dashboard', 'Dashboard', 'Dashboard', 'bi-speedometer2'],
        ['items', 'Items', 'Items', 'bi-box'],
        ['purchases', 'Purchases', 'Purchase', 'bi-cart-plus'],
        ['inward', 'Inward', 'Inward', 'bi-box-arrow-in-down'],
        ['issue', 'Issue', 'Issue / Outward', 'bi-box-arrow-up'],
        ['returns', 'Returns', 'Returns', 'bi-arrow-counterclockwise'],
        ['pending', 'Pending', 'Pending', 'bi-hourglass-split'],
        ['damage', 'Damage', 'Damaged / Lost', 'bi-exclamation-octagon'],
        ['assets', 'Assets', 'Assets', 'bi-laptop'],
        ['transfers', 'Transfers', 'Transfer', 'bi-arrow-left-right'],
        ['adjustments', 'Adjustments', 'Adjustment', 'bi-sliders2'],
        ['lowstock', 'LowStock', 'Low Stock', 'bi-bell'],
        ['reports', 'Reports', 'Reports', 'bi-file-earmark-bar-graph'],
        ['masters', 'Masters', 'Vendors & Locations', 'bi-shop'],
    ];
    const UNITS = ['Nos', 'Pcs', 'Box', 'Packet', 'Set', 'Pair', 'Ream', 'Kg', 'Gram', 'Litre', 'Metre', 'Roll', 'Bottle', 'Dozen'];

    let M = null;              // meta: rights, items, locations, vendors, categories, me, today
    const R = k => (M && M.rights && M.rights[k]) || {};
    const params = new URLSearchParams(location.search);
    const $ = (s, el) => (el || document).querySelector(s);
    const $$ = (s, el) => Array.from((el || document).querySelectorAll(s));

    // ------------------------------------------------------------------ helpers
    const esc = v => String(v ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
    const num = v => Number(v || 0);
    const q2 = v => num(v).toLocaleString('en-IN', { maximumFractionDigits: 2 });
    const qty = (v, unit) => q2(v) + (unit ? ' <span class="sub">' + esc(unit) + '</span>' : '');
    const money = v => '₹' + num(v).toLocaleString('en-IN', { minimumFractionDigits: 2, maximumFractionDigits: 2 });
    const MON = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec'];
    const date = v => {
        if (!v) return '-';
        const m = String(v).match(/^(\d{4})-(\d{2})-(\d{2})/);
        if (!m) return esc(v);
        return m[3] + ' ' + MON[+m[2] - 1] + ' ' + m[1];
    };
    const badge = (text, kind) => `<span class="badge-s b-${kind}">${esc(text)}</span>`;
    const statusBadge = s => {
        const map = {
            'In stock': 'ok', 'Low stock': 'warn', 'Out of stock': 'bad', 'Received': 'ok', 'Part received': 'warn', 'Not received': 'muted',
            'With person': 'info', 'Part returned': 'warn', 'Returned': 'ok', 'Consumed': 'muted', 'In Stock': 'ok', 'Assigned': 'info',
            'Damaged': 'bad', 'Lost': 'bad', 'Missing': 'warn', 'Retired': 'muted'
        };
        return badge(s, map[s] || 'muted');
    };
    const fileLink = (path, label) => path ? `<a href="${esc(path)}" target="_blank" rel="noopener" class="btn btn-sm btn-outline-secondary py-0 px-2"><i class="bi ${/\.pdf$/i.test(path) ? 'bi-file-earmark-pdf' : 'bi-image'}"></i> ${label || 'View'}</a>` : '<span class="sub">-</span>';
    const today = () => (M && M.today) || new Date().toISOString().slice(0, 10);

    async function api(method, url, body) {
        const opt = { method, headers: { 'X-Requested-With': 'XMLHttpRequest' } };
        if (body instanceof FormData) opt.body = body;
        else if (body !== undefined) { opt.body = JSON.stringify(body); opt.headers['Content-Type'] = 'application/json'; }
        let r;
        try { r = await fetch(url.startsWith('/') ? url : API + '/' + url, opt); }
        catch { throw new Error('Network error. Please check the connection and try again.'); }
        let j = {};
        try { j = await r.json(); } catch { }
        if (r.status === 401) { setTimeout(() => location.href = '/', 1500); throw new Error('Your login has ended. Please log in again.'); }
        if (!r.ok || j.success === false) throw new Error(j.message || 'Something went wrong (' + r.status + ').');
        return j;
    }
    const get = url => api('GET', url);

    function toast(icon, title, text) {
        if (window.Swal) return Swal.fire({ icon, title, text, timer: icon === 'success' ? 1700 : undefined, showConfirmButton: icon !== 'success' });
        alert(title + (text ? '\n' + text : ''));
    }
    async function confirmBox(title, html, yes) {
        if (!window.Swal) return confirm(title);
        return (await Swal.fire({ icon: 'question', title, html, showCancelButton: true, confirmButtonText: yes || 'Yes', confirmButtonColor: '#4b2c73' })).isConfirmed;
    }

    async function refreshMeta() {
        M = await get(API + '/meta');
        return M;
    }

    // ------------------------------------------------------------------ list component
    /**
     * cfg: el, url, cols [{h, r(row), cls, main, act, num}], search, dates, status [[value,label]], extra (html), pageSize, empty, onRows
     */
    function List(cfg) {
        const st = { page: 1, size: cfg.pageSize || 20, q: params.get('q') || '', from: '', to: '', status: cfg.statusDefault || '', extra: {} };
        const el = cfg.el;
        el.innerHTML = `
            <div class="inv-toolbar">
                ${cfg.search === false ? '' : `<div class="input-group input-group-sm inv-search"><span class="input-group-text"><i class="bi bi-search"></i></span>
                    <input type="search" class="form-control" data-f="q" placeholder="${esc(cfg.searchPh || 'Search…')}" value="${esc(st.q)}"></div>`}
                ${cfg.dates ? `<input type="date" class="form-control form-control-sm inv-date" data-f="from" title="From date" aria-label="From date">
                               <input type="date" class="form-control form-control-sm inv-date" data-f="to" title="To date" aria-label="To date">` : ''}
                ${cfg.status ? `<select class="form-select form-select-sm inv-status" data-f="status" aria-label="Filter">${cfg.status.map(s => `<option value="${esc(s[0])}" ${s[0] === st.status ? 'selected' : ''}>${esc(s[1])}</option>`).join('')}</select>` : ''}
                ${cfg.extra || ''}
                <button type="button" class="btn btn-sm btn-outline-secondary" data-f="refresh" title="Refresh"><i class="bi bi-arrow-clockwise"></i></button>
            </div>
            <div class="table-responsive"><table class="table inv-table inv-cards">
                <thead><tr>${cfg.cols.map(c => `<th class="${c.num ? 'text-end' : ''}">${esc(c.h)}</th>`).join('')}</tr></thead>
                <tbody><tr class="inv-empty-row"><td colspan="${cfg.cols.length}" class="inv-empty"><span class="spinner-border spinner-border-sm"></span> Loading…</td></tr></tbody>
            </table></div>
            <div class="inv-pager"><span data-f="info"></span>
                <div class="btn-group btn-group-sm"><button class="btn btn-outline-secondary" data-f="prev" type="button"><i class="bi bi-chevron-left"></i> Prev</button>
                <button class="btn btn-outline-secondary" data-f="next" type="button">Next <i class="bi bi-chevron-right"></i></button></div></div>`;
        const tbody = $('tbody', el);
        let timer = null, total = 0, seq = 0;

        async function load() {
            const my = ++seq;
            const u = new URLSearchParams({ page: st.page, size: st.size, q: st.q, status: st.status, ...st.extra });
            if (st.from) u.set('from', st.from);
            if (st.to) u.set('to', st.to);
            try {
                const j = await get(cfg.url + (cfg.url.includes('?') ? '&' : '?') + u);
                if (my !== seq) return;
                const d = j.data;
                total = d.total;
                const rows = d.rows || [];
                tbody.innerHTML = rows.length ? rows.map(row => `<tr>${cfg.cols.map(c =>
                    `<td class="${c.num ? 'num ' : ''}${c.main ? 'inv-main ' : ''}${c.act ? 'inv-act text-end ' : ''}${c.cls || ''}" data-label="${esc(c.h)}">${c.r(row)}</td>`).join('')}</tr>`).join('')
                    : `<tr class="inv-empty-row"><td colspan="${cfg.cols.length}" class="inv-empty"><i class="bi ${cfg.emptyIcon || 'bi-inbox'}"></i>${esc(cfg.empty || 'Nothing found.')}</td></tr>`;
                const from = total ? (st.page - 1) * st.size + 1 : 0, to = Math.min(st.page * st.size, total);
                $('[data-f=info]', el).textContent = total ? `${from}–${to} of ${total}` : '';
                $('[data-f=prev]', el).disabled = st.page <= 1;
                $('[data-f=next]', el).disabled = st.page * st.size >= total;
                if (cfg.onRows) cfg.onRows(rows, tbody);
            } catch (e) {
                tbody.innerHTML = `<tr class="inv-empty-row"><td colspan="${cfg.cols.length}" class="inv-empty text-danger">${esc(e.message)}</td></tr>`;
            }
        }
        el.addEventListener('input', e => {
            const f = e.target.dataset.f;
            if (f === 'q') { clearTimeout(timer); timer = setTimeout(() => { st.q = e.target.value.trim(); st.page = 1; load(); }, 350); }
        });
        el.addEventListener('change', e => {
            const f = e.target.dataset.f;
            if (f === 'from' || f === 'to' || f === 'status') { st[f] = e.target.value; st.page = 1; load(); }
            else if (e.target.dataset.x) { st.extra[e.target.dataset.x] = e.target.value; st.page = 1; load(); }
        });
        el.addEventListener('click', e => {
            const b = e.target.closest('[data-f]');
            if (!b) return;
            if (b.dataset.f === 'prev' && st.page > 1) { st.page--; load(); }
            if (b.dataset.f === 'next' && st.page * st.size < total) { st.page++; load(); }
            if (b.dataset.f === 'refresh') load();
        });
        load();
        return { reload: load, st, setQuery(qv) { st.q = qv; const i = $('[data-f=q]', el); if (i) i.value = qv; st.page = 1; load(); } };
    }

    // ------------------------------------------------------------------ form modal
    let modalEl = null;
    function modal() {
        if (!modalEl) {
            modalEl = document.createElement('div');
            modalEl.className = 'modal fade inv-modal';
            modalEl.id = 'invModal';
            modalEl.tabIndex = -1;
            modalEl.innerHTML = `<div class="modal-dialog modal-dialog-scrollable modal-fullscreen-sm-down"><div class="modal-content">
                <div class="modal-header"><h5 class="modal-title fw-bold"></h5><button type="button" class="btn-close" data-bs-dismiss="modal" aria-label="Close"></button></div>
                <form novalidate class="d-flex flex-column" style="min-height:0;flex:1 1 auto"><div class="modal-body"></div>
                <div class="modal-footer"><button type="button" class="btn btn-light" data-bs-dismiss="modal">Cancel</button>
                <button type="submit" class="btn btn-inv px-4"></button></div></form></div></div>`;
            document.body.appendChild(modalEl);
        }
        return modalEl;
    }

    /** opts: title, icon, size ('lg'|'xl'), body (html), submit ('Save'), noSubmit, onOpen(form), onSubmit(form) → message */
    function openForm(opts) {
        const m = modal();
        $('.modal-dialog', m).className = 'modal-dialog modal-dialog-scrollable modal-fullscreen-sm-down' + (opts.size ? ' modal-' + opts.size : '');
        $('.modal-title', m).innerHTML = `<i class="bi ${opts.icon || 'bi-pencil-square'} me-2"></i>${esc(opts.title)}`;
        const form = $('form', m);
        const fresh = form.cloneNode(true);       // drop old listeners
        form.replaceWith(fresh);
        $('.modal-body', fresh).innerHTML = `<div class="row g-3">${opts.body}</div><div class="alert alert-danger mt-3 mb-0 d-none py-2 small" data-err></div>`;
        const btn = $('[type=submit]', fresh);
        btn.innerHTML = `<i class="bi bi-check2-circle me-1"></i>${esc(opts.submit || 'Save')}`;
        btn.classList.toggle('d-none', !!opts.noSubmit);
        fresh._files = {};
        wirePhotos(fresh);
        const hideErr = () => $('[data-err]', fresh).classList.add('d-none');
        fresh.addEventListener('input', hideErr);
        fresh.addEventListener('change', hideErr);
        fresh.addEventListener('submit', async ev => {
            ev.preventDefault();
            const err = $('[data-err]', fresh);
            err.classList.add('d-none');
            const missing = $$('[required]', fresh).find(i => !i.disabled && !String(i.value || '').trim() && i.offsetParent !== null);
            if (missing) {
                err.textContent = 'Please fill: ' + ((fresh.querySelector(`label[for="${missing.id}"]`) || {}).textContent || missing.name).replace('*', '').trim();
                err.classList.remove('d-none'); missing.focus(); return;
            }
            const old = btn.innerHTML;
            btn.disabled = true; btn.innerHTML = '<span class="spinner-border spinner-border-sm me-1"></span>Saving…';
            try {
                const msg = await opts.onSubmit(fresh);
                bootstrap.Modal.getOrCreateInstance(m).hide();
                if (msg !== false) toast('success', 'Saved', msg || '');
            } catch (e) {
                err.textContent = e.message; err.classList.remove('d-none');
                err.scrollIntoView({ block: 'nearest' });
            } finally { btn.disabled = false; btn.innerHTML = old; }
        });
        if (opts.onOpen) opts.onOpen(fresh);
        bootstrap.Modal.getOrCreateInstance(m).show();
        return fresh;
    }

    // field builders (col = bootstrap col class)
    const F = {
        text: (name, label, o = {}) => `<div class="${o.col || 'col-12 col-md-6'}"><label class="form-label ${o.req ? 'req' : ''}" for="f_${name}">${esc(label)}</label>
            <input type="${o.type || 'text'}" class="form-control" id="f_${name}" name="${name}" value="${esc(o.value ?? '')}" ${o.req ? 'required' : ''}
                   ${o.ph ? `placeholder="${esc(o.ph)}"` : ''} ${o.attrs || ''}>${o.help ? `<div class="form-text">${o.help}</div>` : ''}</div>`,
        area: (name, label, o = {}) => `<div class="${o.col || 'col-12'}"><label class="form-label ${o.req ? 'req' : ''}" for="f_${name}">${esc(label)}</label>
            <textarea class="form-control" id="f_${name}" name="${name}" rows="${o.rows || 2}" ${o.req ? 'required' : ''} ${o.ph ? `placeholder="${esc(o.ph)}"` : ''}>${esc(o.value ?? '')}</textarea>${o.help ? `<div class="form-text">${o.help}</div>` : ''}</div>`,
        select: (name, label, options, o = {}) => `<div class="${o.col || 'col-12 col-md-6'}"><label class="form-label ${o.req ? 'req' : ''}" for="f_${name}">${esc(label)}</label>
            <select class="form-select" id="f_${name}" name="${name}" ${o.req ? 'required' : ''} ${o.attrs || ''}>${o.blank === false ? '' : `<option value="">${esc(o.blank || '— Choose —')}</option>`}
            ${options.map(op => `<option value="${esc(op[0])}" ${String(op[0]) === String(o.value ?? '') ? 'selected' : ''}>${esc(op[1])}</option>`).join('')}</select>${o.help ? `<div class="form-text">${o.help}</div>` : ''}</div>`,
        check: (name, label, o = {}) => `<div class="${o.col || 'col-12'}"><div class="form-check form-switch"><input class="form-check-input" type="checkbox" role="switch" id="f_${name}" name="${name}" ${o.checked ? 'checked' : ''}>
            <label class="form-check-label" for="f_${name}">${label}</label></div>${o.help ? `<div class="form-text">${o.help}</div>` : ''}</div>`,
        photo: (name, label, o = {}) => `<div class="${o.col || 'col-12'}"><label class="form-label">${esc(label)}</label>
            <div class="inv-photo" data-photo-box="${name}">
              <label class="btn btn-sm btn-outline-inv mb-0"><i class="bi bi-camera me-1"></i>Take photo<input type="file" accept="image/*" capture="environment" hidden data-photo="${name}"></label>
              <label class="btn btn-sm btn-outline-secondary mb-0"><i class="bi bi-${o.pdf ? 'paperclip' : 'image'} me-1"></i>Choose file<input type="file" accept="${o.pdf ? 'image/*,application/pdf,.pdf' : 'image/*'}" hidden data-photo="${name}"></label>
              <img alt="" hidden><span class="small text-muted" data-photo-name></span>
              <button type="button" class="btn btn-sm btn-link text-danger p-0" data-photo-clear hidden>Remove</button>
            </div><div class="form-text">${o.help || 'Optional. JPG or PNG' + (o.pdf ? ' or PDF' : '') + ', up to 10 MB. On a phone, “Take photo” opens the camera.'}</div></div>`,
        html: h => h,
    };

    /** Photos: keep the chosen file (photos are made smaller before upload) */
    function wirePhotos(form) {
        $$('[data-photo]', form).forEach(inp => inp.addEventListener('change', async () => {
            const f = inp.files && inp.files[0];
            const box = inp.closest('[data-photo-box]');
            if (!f) return;
            let file = f;
            if (/^image\//.test(f.type) && f.size > 900 * 1024) file = await shrink(f).catch(() => f);
            form._files[inp.dataset.photo] = file;
            const img = $('img', box), name = $('[data-photo-name]', box);
            if (/^image\//.test(file.type)) { img.src = URL.createObjectURL(file); img.hidden = false; name.textContent = ''; }
            else { img.hidden = true; name.textContent = f.name; }
            $('[data-photo-clear]', box).hidden = false;
            inp.value = '';
        }));
        $$('[data-photo-clear]', form).forEach(b => b.addEventListener('click', () => {
            const box = b.closest('[data-photo-box]');
            delete form._files[box.dataset.photoBox];
            $('img', box).hidden = true; $('[data-photo-name]', box).textContent = ''; b.hidden = true;
        }));
    }
    function shrink(file) {
        return new Promise((ok, bad) => {
            const img = new Image();
            img.onload = () => {
                const k = Math.min(1, 1600 / Math.max(img.width, img.height));
                const c = document.createElement('canvas');
                c.width = Math.round(img.width * k); c.height = Math.round(img.height * k);
                c.getContext('2d').drawImage(img, 0, 0, c.width, c.height);
                c.toBlob(b => b ? ok(new File([b], (file.name || 'photo').replace(/\.\w+$/, '') + '.jpg', { type: 'image/jpeg' })) : bad(), 'image/jpeg', 0.82);
            };
            img.onerror = bad;
            img.src = URL.createObjectURL(file);
        });
    }

    /** FormData from the form fields (+ chosen files) */
    function formData(form) {
        const fd = new FormData();
        $$('[name]', form).forEach(i => {
            if (i.disabled) return;
            if (i.type === 'checkbox') fd.append(i.name, i.checked ? 'true' : 'false');
            else if (i.type !== 'file') fd.append(i.name, i.value.trim());
        });
        Object.entries(form._files || {}).forEach(([k, f]) => fd.append(k, f, f.name || 'photo.jpg'));
        return fd;
    }
    function json(form) {
        const o = {};
        $$('[name]', form).forEach(i => {
            if (i.disabled) return;
            if (i.type === 'checkbox') o[i.name] = i.checked;
            else if (i.type === 'number') o[i.name] = i.value === '' ? null : Number(i.value);
            else if (/Id$/.test(i.name)) o[i.name] = i.value === '' ? null : Number(i.value);
            else o[i.name] = i.value.trim() === '' ? null : i.value.trim();
        });
        return o;
    }

    const itemOptions = (filter) => (M.items || []).filter(filter || (() => true))
        .map(i => [i.id, `${i.name} (${i.item_code}) – ${q2(i.available)} ${i.unit}`]);
    const locOptions = () => (M.locations || []).map(l => [l.id, l.name + (l.kind && l.kind !== 'Location' ? ' · ' + l.kind : '')]);
    const vendorOptions = () => (M.vendors || []).map(v => [v.id, v.name]);
    const itemById = id => (M.items || []).find(i => String(i.id) === String(id));

    /** Shows "Available: X" for the chosen item + location; keeps qty max in step. */
    function wireAvailability(form, opts) {
        const itemSel = $('[name=itemId]', form), locSel = $(`[name=${opts.loc || 'locationId'}]`, form), qtyIn = $('[name=qty]', form);
        const box = $('[data-avail]', form);
        let data = null;
        async function refresh() {
            const id = itemSel.value;
            data = null;
            if (!id) { box.innerHTML = ''; box.className = ''; if (opts.onItem) opts.onItem(null); return; }
            box.className = 'inv-avail'; box.innerHTML = '<span class="spinner-border spinner-border-sm"></span> Checking stock…';
            try { data = (await get(`${API}/items/${id}/availability`)).data; } catch (e) { box.textContent = e.message; return; }
            if (locSel && !locSel.value) {
                const withStock = data.locations.find(l => num(l.qty) > 0);
                if (withStock) locSel.value = withStock.id; else if (data.locations[0]) locSel.value = data.locations[0].id;
            }
            show();
            if (opts.onItem) opts.onItem(data);
        }
        function show() {
            if (!data) return;
            const here = locSel ? data.locations.find(l => String(l.id) === String(locSel.value)) : null;
            const a = here ? num(here.qty) : num(data.total);
            const others = data.locations.filter(l => here && l.id !== here.id && num(l.qty) > 0).map(l => `${esc(l.name)}: ${q2(l.qty)}`).join(', ');
            box.className = 'inv-avail' + (a <= 0 ? ' none' : (data.minStock > 0 && a <= data.minStock ? ' low' : ''));
            box.innerHTML = `<i class="bi bi-box-seam me-1"></i>Available ${here ? 'at <b>' + esc(here.name) + '</b>' : ''}: <b data-avail-qty>${q2(a)}</b> ${esc(data.unit)}`
                + ` <span class="small">(total ${q2(data.total)})</span>` + (others ? `<div class="small mt-1">Also at ${others}</div>` : '');
            if (qtyIn && opts.max !== false) { qtyIn.max = a; qtyIn.dataset.available = a; }
            if (opts.onShow) opts.onShow(a, data);
        }
        itemSel.addEventListener('change', refresh);
        if (locSel) locSel.addEventListener('change', show);
        if (itemSel.value) refresh();
        return { get: () => data, available: () => num(qtyIn && qtyIn.dataset.available) };
    }
    function checkQty(form, label) {
        const qtyIn = $('[name=qty]', form);
        const v = num(qtyIn.value), a = num(qtyIn.dataset.available);
        if (!(v > 0)) throw new Error('Please enter the ' + (label || 'quantity') + '.');
        if (qtyIn.dataset.available !== undefined && v > a) throw new Error(`Only ${q2(a)} available here. You cannot take out ${q2(v)}.`);
    }

    function actionBtn(html, cls, attrs) { return `<button type="button" class="btn btn-sm ${cls || 'btn-outline-secondary'} py-0 px-2 ms-1 mb-1" ${attrs || ''}>${html}</button>`; }
    function setActions(html) { const a = $('#invActions'); if (a) a.innerHTML = html; }
    const root = () => $('#invPage');

    // ==================================================================
    // Pages
    // ==================================================================
    const pages = {};

    // ---------------------------------------------------------------- Dashboard
    pages.dashboard = async function () {
        root().innerHTML = `<div class="inv-kpis" id="dKpis">${'<div class="inv-kpi placeholder-glow"><span class="placeholder col-12"></span></div>'.repeat(10)}</div>
            <div class="row g-3">
              <div class="col-12 col-xl-7"><div class="inv-card h-100"><div class="inv-card-body"><div class="d-flex justify-content-between align-items-center mb-2"><h5>Stock in vs out – last 6 months</h5></div>
                <div style="position:relative;height:240px"><canvas id="dChart" aria-label="Stock in and out per month"></canvas></div></div></div></div>
              <div class="col-12 col-xl-5"><div class="inv-card h-100"><div class="inv-card-body"><div class="d-flex justify-content-between align-items-center mb-2"><h5><i class="bi bi-bell text-warning me-1"></i>Low / out of stock</h5><a href="/Inventory/LowStock" class="small">See all</a></div><div id="dLow"></div></div></div></div>
              <div class="col-12 col-xl-6"><div class="inv-card h-100"><div class="inv-card-body"><div class="d-flex justify-content-between align-items-center mb-2"><h5><i class="bi bi-hourglass-split text-info me-1"></i>Pending with people</h5><a href="/Inventory/Pending" class="small">See all</a></div><div id="dPending"></div></div></div></div>
              <div class="col-12 col-xl-6"><div class="inv-card h-100"><div class="inv-card-body"><div class="d-flex justify-content-between align-items-center mb-2"><h5><i class="bi bi-clock-history me-1"></i>Recent stock movements</h5><a href="/Inventory/Reports?r=ledger" class="small">Stock ledger</a></div><div id="dRecent"></div></div></div></div>
            </div>`;
        const btns = [];
        if (R('items').add) btns.push('<a href="/Inventory/Items?add=1" class="btn btn-sm btn-inv"><i class="bi bi-plus-lg me-1"></i>Add item</a>');
        if (R('issue').add) btns.push('<a href="/Inventory/Issue?add=1" class="btn btn-sm btn-outline-inv"><i class="bi bi-box-arrow-up me-1"></i>Issue stock</a>');
        if (R('purchases').add) btns.push('<a href="/Inventory/Purchases?add=1" class="btn btn-sm btn-outline-inv"><i class="bi bi-cart-plus me-1"></i>Purchase</a>');
        setActions(btns.join(''));
        let d;
        try { d = (await get(API + '/dashboard')).data; } catch (e) { root().innerHTML = `<div class="alert alert-danger">${esc(e.message)}</div>`; return; }
        const c = d.cards;
        const k = (v, l, icon, color, href, sub) => `<${href ? `a href="${href}"` : 'div'} class="inv-kpi"><div class="ic ${color}"><i class="bi ${icon}"></i></div>
            <div><div class="v">${v}</div><div class="l">${esc(l)}</div>${sub ? `<div class="s">${sub}</div>` : ''}</div></${href ? 'a' : 'div'}>`;
        $('#dKpis').innerHTML = [
            k(q2(c.total_items), 'Total Items', 'bi-box', 'ic-purple', '/Inventory/Items'),
            k(q2(c.total_stock), 'Total Available Stock', 'bi-boxes', 'ic-blue', '/Inventory/Reports?r=current-stock'),
            k(money(c.stock_value).replace('.00', ''), 'Total Stock Value', 'bi-currency-rupee', 'ic-green', '/Inventory/Reports?r=current-stock', 'at average rate'),
            k(q2(c.purchased_qty), 'Total Purchased Items', 'bi-cart-check', 'ic-teal', '/Inventory/Purchases', `${c.purchase_entries} entries · ${money(c.purchased_value).replace('.00', '')}`),
            k(q2(c.issued_qty), 'Total Issued Items', 'bi-box-arrow-up', 'ic-slate', '/Inventory/Issue', `${c.issue_entries} entries`),
            k(q2(c.pending_qty), 'Pending Returns', 'bi-hourglass-split', 'ic-amber', '/Inventory/Pending', `with ${c.pending_people} people`),
            k(q2(c.low_items), 'Low Stock Items', 'bi-graph-down-arrow', 'ic-amber', '/Inventory/LowStock?status=low'),
            k(q2(c.out_items), 'Out of Stock Items', 'bi-x-octagon', 'ic-red', '/Inventory/LowStock?status=out'),
            k(q2(num(c.damaged_qty) + num(c.lost_qty)), 'Damaged / Lost Items', 'bi-exclamation-octagon', 'ic-red', '/Inventory/Damage', `damaged ${q2(c.damaged_qty)} · lost ${q2(c.lost_qty)}`),
            k(q2(c.total_assets), 'Total Assets', 'bi-laptop', 'ic-purple', '/Inventory/Assets', `${c.assigned_assets} with people`),
        ].join('');
        const small = (rows, cols, empty) => rows.length
            ? `<div class="table-responsive"><table class="table inv-table inv-cards"><thead><tr>${cols.map(x => `<th class="${x.num ? 'text-end' : ''}">${x.h}</th>`).join('')}</tr></thead><tbody>${rows.map(r => `<tr>${cols.map(x => `<td class="${x.num ? 'num' : ''} ${x.main ? 'inv-main' : ''}" data-label="${x.h}">${x.r(r)}</td>`).join('')}</tr>`).join('')}</tbody></table></div>`
            : `<div class="inv-empty py-3"><i class="bi bi-check2-circle text-success"></i>${empty}</div>`;
        $('#dLow').innerHTML = small(d.low, [
            { h: 'Item', main: true, r: r => `<b>${esc(r.name)}</b>` },
            { h: 'Available', num: true, r: r => qty(r.available, r.unit) },
            { h: 'Alert at', num: true, r: r => q2(r.min_stock) },
            { h: 'Status', r: r => statusBadge(r.stock_status) }], 'All items are above their alert quantity.');
        $('#dPending').innerHTML = small(d.pending, [
            { h: 'Person', main: true, r: r => `<b>${esc(r.issued_to)}</b>` },
            { h: 'Item', r: r => esc(r.item) },
            { h: 'Pending', num: true, r: r => qty(r.pending_qty, r.unit) },
            { h: 'Since', r: r => `${date(r.issue_date)} <span class="sub">(${r.days_pending} d)</span>${r.overdue ? ' ' + badge('Overdue', 'bad') : ''}` }], 'Nothing is pending with anyone.');
        const type = t => ({ OPENING: ['Opening', 'brand'], INWARD: ['Inward', 'ok'], ISSUE: ['Issue', 'info'], RETURN: ['Return', 'ok'], DAMAGED: ['Damaged', 'bad'], LOST: ['Lost', 'bad'], MISSING: ['Missing', 'warn'], TRANSFER_OUT: ['Transfer out', 'muted'], TRANSFER_IN: ['Transfer in', 'muted'], ADJUST_IN: ['Adjust +', 'warn'], ADJUST_OUT: ['Adjust −', 'warn'] }[t] || [t, 'muted']);
        $('#dRecent').innerHTML = small(d.recent, [
            { h: 'Date', r: r => date(r.txn_date) },
            { h: 'Type', r: r => badge(...type(r.txn_type)) },
            { h: 'Item', main: false, r: r => esc(r.item) + (r.party ? `<div class="sub">${esc(r.party)}</div>` : '') },
            { h: 'Qty', num: true, r: r => `<b class="${num(r.qty) < 0 ? 'text-danger' : 'text-success'}">${num(r.qty) > 0 ? '+' : ''}${q2(r.qty)}</b>` }], 'No stock movement yet.');
        drawChart(d.months);
    };
    function drawChart(months) {
        const go = () => {
            const ctx = $('#dChart'); if (!ctx || !window.Chart) return;
            const dark = document.documentElement.getAttribute('data-theme') === 'dark';
            new Chart(ctx, {
                type: 'bar',
                data: { labels: months.map(m => m.label), datasets: [
                    { label: 'Stock in', data: months.map(m => num(m.stock_in)), backgroundColor: '#4b2c73', borderRadius: 6 },
                    { label: 'Stock out', data: months.map(m => num(m.stock_out)), backgroundColor: '#f59e0b', borderRadius: 6 }] },
                options: { responsive: true, maintainAspectRatio: false, plugins: { legend: { labels: { color: dark ? '#cbd5e1' : '#334155' } } },
                    scales: { x: { ticks: { color: dark ? '#94a3b8' : '#64748b' }, grid: { display: false } }, y: { beginAtZero: true, ticks: { color: dark ? '#94a3b8' : '#64748b' }, grid: { color: dark ? '#334155' : '#eef2f7' } } } }
            });
        };
        if (window.Chart) return go();
        const s = document.createElement('script');
        s.src = 'https://cdnjs.cloudflare.com/ajax/libs/Chart.js/4.4.1/chart.umd.min.js';
        s.onload = go;
        document.head.appendChild(s);
    }

    // ---------------------------------------------------------------- Items
    pages.items = function () {
        const r = R('items');
        setActions((r.edit || r.add ? '<button class="btn btn-sm btn-outline-inv" type="button" data-cats><i class="bi bi-tags me-1"></i>Categories</button>' : '')
            + (r.add ? '<button class="btn btn-sm btn-inv" type="button" data-add><i class="bi bi-plus-lg me-1"></i>Add item</button>' : ''));
        root().innerHTML = '<div class="inv-card"><div class="inv-card-body" id="lst"></div></div>';
        const list = List({
            el: $('#lst'), url: API + '/items', searchPh: 'Search name, code or description', empty: 'No items yet. Click “Add item” to create the first one.',
            status: [['', 'All items'], ['active', 'Active'], ['low', 'Low stock'], ['out', 'Out of stock'], ['asset', 'Assets only'], ['inactive', 'Inactive']],
            extra: `<select class="form-select form-select-sm inv-status" data-x="categoryId" aria-label="Category"><option value="">All categories</option>${(M.categories || []).map(c => `<option value="${c.id}">${esc(c.name)}</option>`).join('')}</select>`,
            cols: [
                { h: 'Item', main: true, r: x => `<div class="d-flex gap-2 align-items-center">${x.image_path ? `<img src="${esc(x.image_path)}" class="inv-thumb" alt="">` : '<div class="inv-thumb-ph"><i class="bi bi-box"></i></div>'}
                    <div><b>${esc(x.name)}</b> ${x.is_asset ? badge('Asset', 'brand') : ''} ${x.is_active ? '' : badge('Inactive', 'muted')}<div class="sub">${esc(x.item_code)}${x.category ? ' · ' + esc(x.category) : ''}</div></div></div>` },
                { h: 'Unit', r: x => esc(x.unit) },
                { h: 'Available', num: true, r: x => `<b>${q2(x.available)}</b>` },
                { h: 'Alert at', num: true, r: x => q2(x.min_stock) },
                { h: 'Status', r: x => statusBadge(x.stock_status) },
                { h: 'Avg rate', num: true, r: x => money(x.avg_cost) },
                { h: 'Value', num: true, r: x => money(x.value) },
                { h: '', act: true, r: x => actionBtn('<i class="bi bi-eye"></i> View', 'btn-outline-secondary', `data-view="${x.id}"`)
                    + (r.edit ? actionBtn('<i class="bi bi-pencil"></i> Edit', 'btn-outline-inv', `data-edit="${x.id}"`) : '') },
            ]
        });
        const reloadAll = async () => { await refreshMeta(); list.reload(); };
        document.addEventListener('click', async e => {
            if (e.target.closest('[data-add]')) itemForm(null, reloadAll);
            if (e.target.closest('[data-cats]')) categories();
            const v = e.target.closest('[data-view]'); if (v) itemView(v.dataset.view);
            const ed = e.target.closest('[data-edit]'); if (ed) { const it = (await get(`${API}/items/${ed.dataset.edit}`)).data.item; itemForm(it, reloadAll); }
        });
        if (params.get('add') && r.add) itemForm(null, reloadAll);
    };

    function itemForm(it, done) {
        const add = !it;
        const canDel = R('items').delete;
        openForm({
            title: add ? 'Add item' : 'Edit item – ' + it.name, icon: add ? 'bi-plus-square' : 'bi-pencil-square', size: 'lg', submit: add ? 'Add item' : 'Save changes',
            body: F.text('name', 'Item name', { req: true, value: it && it.name, ph: 'e.g. A4 Paper Ream' })
                + F.text('itemCode', 'Item code', { value: it && it.item_code, ph: 'Leave empty for automatic (ITM-00001)', help: 'Unique code. Letters and numbers.' })
                + F.select('categoryId', 'Category', (M.categories || []).map(c => [c.id, c.name]), { value: it && it.category_id, blank: '— No category —' })
                + `<div class="col-12 col-md-6"><label class="form-label req" for="f_unit">Unit</label><input class="form-control" id="f_unit" name="unit" list="invUnits" required value="${esc(it ? it.unit : 'Nos')}">
                   <datalist id="invUnits">${UNITS.map(u => `<option value="${u}">`).join('')}</datalist><div class="form-text">Nos, Pcs, Box, Kg, Litre …</div></div>`
                + F.area('description', 'Description', { value: it && it.description, ph: 'Size, colour, model or any detail' })
                + `<div class="col-12 col-md-6"><label class="form-label">Item image</label><div class="inv-photo" data-photo-box="image">
                     ${it && it.image_path ? `<img src="${esc(it.image_path)}" alt="">` : '<img alt="" hidden>'}
                     <label class="btn btn-sm btn-outline-secondary mb-0"><i class="bi bi-image me-1"></i>${it && it.image_path ? 'Change' : 'Choose'} image<input type="file" accept="image/*" hidden data-photo="image"></label>
                     <span data-photo-name class="small text-muted"></span><button type="button" class="btn btn-sm btn-link text-danger p-0" data-photo-clear hidden>Remove</button>
                     ${it && it.image_path ? `<div class="form-check w-100"><input class="form-check-input" type="checkbox" name="removeImage" id="f_removeImage"><label class="form-check-label small" for="f_removeImage">Remove current image</label></div>` : ''}
                   </div><div class="form-text">Optional. JPG / PNG.</div></div>`
                + F.check('isAsset', '<b>Track as asset</b> (laptop, tablet, mobile, printer …)', { col: 'col-12 col-md-6', checked: it && it.is_asset, help: 'Each piece is registered with its serial number on Asset Tracking and given one by one.' })
                + (add ? `<div class="col-12"><hr class="my-1"><div class="fw-semibold small text-muted">OPENING STOCK (what you already have today)</div></div>`
                    + F.text('openingStock', 'Opening stock', { type: 'number', col: 'col-6 col-md-4', value: 0, attrs: 'min="0" step="0.01"' })
                    + F.text('openingRate', 'Rate per unit (₹)', { type: 'number', col: 'col-6 col-md-4', value: 0, attrs: 'min="0" step="0.01"', help: 'Used for stock value.' })
                    + F.select('openingLocationId', 'Kept at', locOptions(), { col: 'col-12 col-md-4', blank: false }) : '')
                + `<div class="col-12"><hr class="my-1"><div class="fw-semibold small text-muted">LOW STOCK ALERT</div></div>`
                + F.text('minStock', 'Alert quantity (minimum stock)', { type: 'number', col: 'col-6', value: it ? it.min_stock : 0, attrs: 'min="0" step="0.01"', help: 'Alert shows when stock is this or less.' })
                + F.text('reorderQty', 'Reorder quantity', { type: 'number', col: 'col-6', value: it ? it.reorder_qty : 0, attrs: 'min="0" step="0.01"', help: 'How much to buy when it runs low.' })
                + (!add && canDel ? F.check('isActive', 'Item is active', { checked: it.is_active, help: 'An item can be made inactive only when its stock is 0. Its history stays.' }) : ''),
            onSubmit: async form => {
                const fd = formData(form);
                if (add) fd.delete('isActive');
                const j = await api(add ? 'POST' : 'PUT', add ? API + '/items' : `${API}/items/${it.id}`, fd);
                await done();
                return j.message;
            }
        });
    }

    async function itemView(id) {
        const d = (await get(`${API}/items/${id}`)).data, it = d.item;
        const tname = t => ({ OPENING: 'Opening', INWARD: 'Inward', ISSUE: 'Issue', RETURN: 'Return', DAMAGED: 'Damaged', LOST: 'Lost', MISSING: 'Missing', TRANSFER_OUT: 'Transfer out', TRANSFER_IN: 'Transfer in', ADJUST_IN: 'Adjust +', ADJUST_OUT: 'Adjust −' }[t] || t);
        openForm({
            title: it.name, icon: 'bi-box', size: 'lg', noSubmit: true,
            body: `<div class="col-12 col-md-4 text-center">${it.image_path ? `<img src="${esc(it.image_path)}" alt="" style="max-width:100%;max-height:180px;border-radius:12px">` : '<div class="inv-thumb-ph mx-auto" style="width:120px;height:120px;font-size:2.5rem"><i class="bi bi-box"></i></div>'}</div>
                <div class="col-12 col-md-8"><div class="small text-muted">${esc(it.item_code)} · ${esc(it.category || 'No category')} · ${esc(it.unit)} ${it.is_asset ? '· Asset' : ''}</div>
                  <p class="mb-2">${esc(it.description || '')}</p>
                  <div class="inv-summary"><div><b>${q2(it.available)}</b><span>Available</span></div><div><b>${q2(it.min_stock)}</b><span>Alert at</span></div><div><b>${money(it.avg_cost)}</b><span>Avg rate</span></div></div></div>
                <div class="col-12"><h6 class="fw-bold mb-2">Stock by place</h6><div class="d-flex flex-wrap gap-2">${d.byLocation.map(l => `<span class="badge-s ${num(l.qty) > 0 ? 'b-ok' : 'b-muted'}">${esc(l.name)}: ${q2(l.qty)}</span>`).join('')}</div></div>
                <div class="col-12"><h6 class="fw-bold mb-2">Last movements</h6>${d.recent.length ? `<div class="table-responsive"><table class="table table-sm small mb-0"><thead><tr><th>Date</th><th>Type</th><th>Ref</th><th>Place</th><th>Party</th><th class="text-end">Qty</th></tr></thead><tbody>
                  ${d.recent.map(t => `<tr><td>${date(t.txn_date)}</td><td>${esc(tname(t.txn_type))}</td><td>${esc(t.ref_no || '')}</td><td>${esc(t.location)}</td><td>${esc(t.party || '')}</td><td class="text-end ${num(t.qty) < 0 ? 'text-danger' : 'text-success'}">${num(t.qty) > 0 ? '+' : ''}${q2(t.qty)}</td></tr>`).join('')}</tbody></table></div>` : '<div class="text-muted small">No movement yet.</div>'}
                  <a class="small" href="/Inventory/Reports?r=ledger&q=${encodeURIComponent(it.name)}">Full stock ledger →</a></div>`
        });
    }

    async function categories() {
        const can = R('items');
        const draw = async form => {
            const rows = (await get(API + '/meta')).categories;
            $('[data-cat-list]', form).innerHTML = rows.map(c => `<li class="list-group-item d-flex justify-content-between align-items-center">${esc(c.name)}
                ${can.edit ? `<button type="button" class="btn btn-sm btn-link" data-ren="${c.id}" data-name="${esc(c.name)}">Rename</button>` : ''}</li>`).join('') || '<li class="list-group-item text-muted">No categories.</li>';
        };
        openForm({
            title: 'Item categories', icon: 'bi-tags', submit: 'Add category', noSubmit: !can.add,
            body: (can.add ? F.text('name', 'New category', { col: 'col-12', ph: 'e.g. Sports kit' }) : '') + '<div class="col-12"><ul class="list-group" data-cat-list></ul></div>',
            onOpen: form => {
                draw(form);
                form.addEventListener('click', async e => {
                    const b = e.target.closest('[data-ren]'); if (!b) return;
                    const name = window.Swal ? (await Swal.fire({ title: 'Rename category', input: 'text', inputValue: b.dataset.name, showCancelButton: true })).value : prompt('New name', b.dataset.name);
                    if (!name) return;
                    try { await api('PUT', `${API}/masters/categories/${b.dataset.ren}`, { name }); await draw(form); await refreshMeta(); } catch (err) { toast('error', 'Not saved', err.message); }
                });
            },
            onSubmit: async form => {
                const name = $('[name=name]', form).value.trim();
                if (!name) throw new Error('Please enter the category name.');
                await api('POST', API + '/masters/categories', { name });
                await refreshMeta();
                setTimeout(categories, 400);
                return 'Category added.';
            }
        });
    }

    // ---------------------------------------------------------------- Purchases
    pages.purchases = function () {
        const r = R('purchases');
        setActions(r.add ? '<button class="btn btn-sm btn-inv" type="button" data-add><i class="bi bi-cart-plus me-1"></i>New purchase</button>' : '');
        root().innerHTML = '<div class="inv-card"><div class="inv-card-body" id="lst"></div></div>';
        const list = List({
            el: $('#lst'), url: API + '/purchases', dates: true, searchPh: 'Search item, vendor, bill no, PUR no', empty: 'No purchases yet.',
            status: [['', 'All'], ['pending', 'Stock not fully received'], ['received', 'Fully received']],
            cols: [
                { h: 'Date', r: x => date(x.purchase_date) + `<div class="sub">${esc(x.no)}</div>` },
                { h: 'Item', main: true, r: x => `<b>${esc(x.item)}</b><div class="sub">${esc(x.item_code)}${x.vendor ? ' · ' + esc(x.vendor) : ''}</div>` },
                { h: 'Qty', num: true, r: x => qty(x.qty, x.unit) },
                { h: 'Rate', num: true, r: x => money(x.unit_price) },
                { h: 'Amount', num: true, r: x => `<b>${money(x.total_amount)}</b>` },
                { h: 'Stock received', r: x => statusBadge(x.status) + (x.pending_qty > 0 && x.received_qty > 0 ? `<div class="sub">${q2(x.received_qty)} of ${q2(x.qty)}</div>` : '') },
                { h: 'Bill', r: x => (x.bill_no ? `<div class="sub mb-1">${esc(x.bill_no)}</div>` : '') + fileLink(x.bill_path, 'Bill') },
                { h: '', act: true, r: x => x.pending_qty > 0 && R('inward').add ? actionBtn('<i class="bi bi-box-arrow-in-down"></i> Receive', 'btn-outline-inv', `data-recv="${x.id}"`) : '' },
            ]
        });
        const after = async () => { await refreshMeta(); list.reload(); };
        document.addEventListener('click', e => {
            if (e.target.closest('[data-add]')) purchaseForm(after);
            const rc = e.target.closest('[data-recv]'); if (rc) location.href = '/Inventory/Inward?purchase=' + rc.dataset.recv;
        });
        if ((params.get('add') || params.get('item')) && r.add) purchaseForm(after, params.get('item'));
    };

    function purchaseForm(done, itemId) {
        openForm({
            title: 'New purchase', icon: 'bi-cart-plus', size: 'lg', submit: 'Save purchase',
            body: F.select('itemId', 'Item', itemOptions(), { req: true, value: itemId, col: 'col-12', help: R('items').add ? 'Not in the list? <a href="/Inventory/Items?add=1">Add the item first</a>.' : '' })
                + F.select('vendorId', 'Vendor', vendorOptions(), { blank: '— Vendor (optional) —', help: R('masters').add ? '<a href="/Inventory/Masters?tab=vendors">Add a vendor</a>' : '' })
                + F.text('purchaseDate', 'Purchase date', { type: 'date', req: true, value: today(), attrs: `max="${today()}"` })
                + F.text('qty', 'Quantity', { type: 'number', req: true, col: 'col-6 col-md-4', attrs: 'min="0.01" step="0.01"' })
                + F.text('unitPrice', 'Price per unit (₹)', { type: 'number', req: true, col: 'col-6 col-md-4', attrs: 'min="0" step="0.01"' })
                + `<div class="col-12 col-md-4"><label class="form-label">Total amount</label><div class="form-control bg-light fw-bold" data-total>₹0.00</div></div>`
                + F.text('billNo', 'Bill / invoice number', {})
                + F.photo('bill', 'Bill upload (PDF / JPG / PNG)', { col: 'col-12 col-md-6', pdf: true, help: 'Optional. PDF, JPG or PNG up to 10 MB.' })
                + F.area('remarks', 'Remarks', {})
                + `<div class="col-12"><div class="p-3 rounded-3 border">` + F.check('receiveNow', '<b>Stock received now</b> – add this quantity to stock today', { checked: true, help: 'Untick if the goods will come later. Then record them on Stock Inward when they arrive.' })
                + `<div class="row g-3 mt-0" data-recv>` + F.select('locationId', 'Store / location', locOptions(), { blank: false }) + F.text('receivedBy', 'Received by', { value: M.me }) + '</div></div></div>',
            onOpen: form => {
                const t = () => $('[data-total]', form).textContent = money(num($('[name=qty]', form).value) * num($('[name=unitPrice]', form).value));
                form.addEventListener('input', t);
                const sync = () => $('[data-recv]', form).classList.toggle('d-none', !$('[name=receiveNow]', form).checked);
                $('[name=receiveNow]', form).addEventListener('change', sync);
                $('[name=itemId]', form).addEventListener('change', () => { const it = itemById($('[name=itemId]', form).value); if (it && !$('[name=unitPrice]', form).value && num(it.avg_cost) > 0) { $('[name=unitPrice]', form).value = it.avg_cost; t(); } });
            },
            onSubmit: async form => {
                const fd = formData(form);
                if (fd.get('bill') === null && form._files.bill) fd.append('bill', form._files.bill);
                const j = await api('POST', API + '/purchases', fd);
                await done();
                return j.message;
            }
        });
    }

    // ---------------------------------------------------------------- Inward
    pages.inward = async function () {
        const r = R('inward');
        setActions(r.add ? '<button class="btn btn-sm btn-inv" type="button" data-add><i class="bi bi-box-arrow-in-down me-1"></i>Record inward</button>' : '');
        root().innerHTML = `<div class="inv-card mb-3"><div class="inv-card-body"><div class="d-flex justify-content-between align-items-center mb-2"><h5><i class="bi bi-truck me-1"></i>Purchases waiting for stock</h5></div><div id="pend"></div></div></div>
            <div class="inv-card"><div class="inv-card-body"><h5 class="mb-2">Inward history</h5><div id="lst"></div></div></div>`;
        let pending = [];
        const loadPending = async () => {
            pending = (await get(API + '/purchases/pending')).data;
            $('#pend').innerHTML = pending.length ? `<div class="table-responsive"><table class="table inv-table inv-cards"><thead><tr><th>Purchase</th><th>Item</th><th>Vendor</th><th class="text-end">Ordered</th><th class="text-end">Received</th><th class="text-end">To receive</th><th></th></tr></thead><tbody>
                ${pending.map(p => `<tr><td data-label="Purchase">${esc(p.no)}<div class="sub">${date(p.purchase_date)}</div></td><td class="inv-main" data-label="Item"><b>${esc(p.item)}</b></td><td data-label="Vendor">${esc(p.vendor || '-')}</td>
                  <td class="num" data-label="Ordered">${qty(p.qty, p.unit)}</td><td class="num" data-label="Received">${q2(p.received_qty)}</td><td class="num" data-label="To receive"><b>${q2(p.pending_qty)}</b></td>
                  <td class="inv-act text-end">${r.add ? actionBtn('<i class="bi bi-box-arrow-in-down"></i> Receive', 'btn-inv', `data-recv="${p.id}"`) : ''}</td></tr>`).join('')}</tbody></table></div>`
                : '<div class="inv-empty py-3"><i class="bi bi-check2-circle text-success"></i>All purchased stock has been received.</div>';
        };
        await loadPending();
        const list = List({
            el: $('#lst'), url: API + '/inwards', dates: true, searchPh: 'Search item, vendor, received by, challan', empty: 'No stock received yet.',
            cols: [
                { h: 'Date', r: x => date(x.inward_date) + `<div class="sub">${esc(x.no)}</div>` },
                { h: 'Item', main: true, r: x => `<b>${esc(x.item)}</b><div class="sub">${esc(x.item_code)}</div>` },
                { h: 'Qty', num: true, r: x => `<b class="text-success">+${q2(x.qty)}</b> <span class="sub">${esc(x.unit)}</span>` },
                { h: 'Vendor', r: x => esc(x.vendor || '-') },
                { h: 'Store', r: x => esc(x.location) },
                { h: 'Received by', r: x => esc(x.received_by) },
                { h: 'Against', r: x => esc(x.purchase_no || 'Direct') + (x.challan_no ? `<div class="sub">Challan ${esc(x.challan_no)}</div>` : '') },
            ]
        });
        const after = async () => { await refreshMeta(); await loadPending(); list.reload(); };
        document.addEventListener('click', e => {
            if (e.target.closest('[data-add]')) inwardForm(pending, null, after);
            const rc = e.target.closest('[data-recv]'); if (rc) inwardForm(pending, rc.dataset.recv, after);
        });
        if (params.get('purchase') && r.add) inwardForm(pending, params.get('purchase'), after);
    };

    function inwardForm(pending, purchaseId, done) {
        openForm({
            title: 'Record stock inward', icon: 'bi-box-arrow-in-down', size: 'lg', submit: 'Add to stock',
            body: `<div class="col-12"><div class="btn-group w-100" role="group">
                     <input type="radio" class="btn-check" name="mode" id="m1" value="purchase" ${pending.length ? 'checked' : ''} ${pending.length ? '' : 'disabled'}><label class="btn btn-outline-inv" for="m1">Against a purchase</label>
                     <input type="radio" class="btn-check" name="mode" id="m2" value="direct" ${pending.length ? '' : 'checked'}><label class="btn btn-outline-inv" for="m2">Direct (donation / other)</label></div></div>
                <div class="col-12" data-mode="purchase">${F.select('purchaseId', 'Purchase', pending.map(p => [p.id, `${p.no} · ${p.item} · ${q2(p.pending_qty)} ${p.unit} to receive${p.vendor ? ' · ' + p.vendor : ''}`]), { col: 'p-0', value: purchaseId })}</div>
                <div class="col-12 d-none" data-mode="direct"><div class="row g-3">${F.select('itemId', 'Item', itemOptions(), { col: 'col-12' })}
                   ${F.select('vendorId', 'Vendor', vendorOptions(), { blank: '— Vendor (optional) —' })}${F.text('unitPrice', 'Rate per unit (₹)', { type: 'number', attrs: 'min="0" step="0.01"', help: 'Optional. Used for stock value.' })}</div></div>`
                + F.text('qty', 'Quantity received', { type: 'number', req: true, col: 'col-6 col-md-4', attrs: 'min="0.01" step="0.01"' })
                + F.text('inwardDate', 'Received on', { type: 'date', req: true, value: today(), col: 'col-6 col-md-4', attrs: `max="${today()}"` })
                + F.select('locationId', 'Store / location', locOptions(), { blank: false, col: 'col-12 col-md-4' })
                + F.text('receivedBy', 'Received by', { req: true, value: M.me })
                + F.text('challanNo', 'Challan / delivery note no.', {})
                + F.area('remarks', 'Remarks', {}),
            onOpen: form => {
                const sync = () => {
                    const mode = ($('[name=mode]:checked', form) || {}).value || 'direct';
                    $$('[data-mode]', form).forEach(d => d.classList.toggle('d-none', d.dataset.mode !== mode));
                    $('[name=purchaseId]', form).disabled = mode !== 'purchase';
                    $$('[data-mode=direct] [name]', form).forEach(i => i.disabled = mode !== 'direct');
                };
                $$('[name=mode]', form).forEach(x => x.addEventListener('change', sync));
                sync();
                const fill = () => { const p = pending.find(x => String(x.id) === $('[name=purchaseId]', form).value); if (p) $('[name=qty]', form).value = p.pending_qty; };
                $('[name=purchaseId]', form).addEventListener('change', fill);
                fill();
            },
            onSubmit: async form => {
                const o = json(form);
                delete o.mode;
                if (o.purchaseId) { delete o.itemId; } else if (!o.itemId) throw new Error('Please choose the purchase or the item.');
                const j = await api('POST', API + '/inwards', o);
                await done();
                return j.message;
            }
        });
    }

    // ---------------------------------------------------------------- Issue
    pages.issue = function () {
        const r = R('issue');
        setActions(r.add ? '<button class="btn btn-sm btn-inv" type="button" data-add><i class="bi bi-box-arrow-up me-1"></i>Issue items</button>' : '');
        root().innerHTML = '<div class="inv-card"><div class="inv-card-body" id="lst"></div></div>';
        const list = List({
            el: $('#lst'), url: API + '/issues', dates: true, searchPh: 'Search person, item, department, purpose, serial', empty: 'Nothing issued yet.',
            status: [['', 'All'], ['pending', 'Still with person'], ['returned', 'Fully returned'], ['consumed', 'Consumable (not returnable)']],
            cols: [
                { h: 'Date', r: x => date(x.issue_date) + `<div class="sub">${esc(x.no)}</div>` },
                { h: 'Item', main: true, r: x => `<b>${esc(x.item)}</b>${x.asset_tag ? ' ' + badge(x.asset_tag, 'brand') : ''}<div class="sub">${esc(x.item_code)}${x.serial_no ? ' · SN ' + esc(x.serial_no) : ''}</div>` },
                { h: 'Given to', r: x => `<b>${esc(x.issued_to)}</b><div class="sub">${esc([x.department, x.issued_to_phone].filter(Boolean).join(' · '))}</div>` },
                { h: 'Qty', num: true, r: x => qty(x.qty, x.unit) },
                { h: 'Purpose', r: x => esc(x.purpose) },
                { h: 'Status', r: x => statusBadge(x.status) + (x.returnable && num(x.pending_qty) > 0 ? `<div class="sub">${q2(x.pending_qty)} pending</div>` : '') },
                { h: 'Photo', r: x => fileLink(x.photo_path, 'Photo') },
                { h: '', act: true, r: x => x.returnable && num(x.pending_qty) > 0 && R('returns').add ? actionBtn('<i class="bi bi-arrow-counterclockwise"></i> Return', 'btn-outline-inv', `data-ret="${x.id}"`) : '' },
            ]
        });
        document.addEventListener('click', e => {
            if (e.target.closest('[data-add]')) issueForm(async () => { await refreshMeta(); list.reload(); });
            const rt = e.target.closest('[data-ret]'); if (rt) location.href = '/Inventory/Returns?issue=' + rt.dataset.ret;
        });
        if (params.get('add') && r.add) issueForm(async () => { await refreshMeta(); list.reload(); }, params.get('item'));
    };

    function issueForm(done, itemId) {
        let people = [];
        openForm({
            title: 'Issue items (stock outward)', icon: 'bi-box-arrow-up', size: 'lg', submit: 'Issue',
            body: F.select('itemId', 'Item', itemOptions(i => num(i.available) > 0), { req: true, col: 'col-12 col-md-7', value: itemId, help: 'Only items with stock are listed.' })
                + F.select('locationId', 'Give from (store / location)', locOptions(), { req: true, col: 'col-12 col-md-5', blank: false })
                + '<div class="col-12"><div data-avail></div></div>'
                + '<div class="col-12 d-none" data-asset>' + F.select('assetId', 'Which asset (serial number)', [], { col: 'p-0', help: 'Only assets in stock are listed.' }) + '</div>'
                + F.text('qty', 'Quantity to give', { type: 'number', req: true, col: 'col-6 col-md-4', attrs: 'min="0.01" step="0.01"' })
                + F.text('issueDate', 'Date given', { type: 'date', req: true, col: 'col-6 col-md-4', value: today(), attrs: `max="${today()}"` })
                + `<div class="col-12 col-md-4"><label class="form-label">Type</label><div class="form-check form-switch mt-1"><input class="form-check-input" type="checkbox" role="switch" id="f_returnable" name="returnable" checked>
                   <label class="form-check-label" for="f_returnable">Will come back (returnable)</label></div><div class="form-text">Untick for consumables (paper, pens …).</div></div>`
                + `<div class="col-12 col-md-6"><label class="form-label req" for="f_issuedTo">Given to (person)</label><input class="form-control" id="f_issuedTo" name="issuedTo" list="invPeople" required autocomplete="off" placeholder="Name of employee / volunteer / person">
                   <datalist id="invPeople"></datalist><div class="form-text">Start typing – earlier names and staff are suggested.</div></div>`
                + F.text('issuedToPhone', 'Phone', { type: 'tel', col: 'col-6 col-md-3' })
                + F.text('department', 'Department', { col: 'col-6 col-md-3' })
                + F.text('purpose', 'Purpose', { req: true, col: 'col-12 col-md-6', ph: 'e.g. School visit, workshop, office use' })
                + F.text('expectedReturn', 'Expected return date', { type: 'date', col: 'col-12 col-md-6', help: 'Optional. Shows as overdue after this date.' })
                + F.text('condition', 'Condition when given', { col: 'col-12', ph: 'e.g. New, working, small scratch on corner' })
                + F.photo('photo', 'Photo at the time of issue (proof of condition)', {})
                + F.area('remarks', 'Remarks', {}),
            onOpen: form => {
                const assetBox = $('[data-asset]', form), assetSel = $('[name=assetId]', form), qtyIn = $('[name=qty]', form);
                wireAvailability(form, {
                    onItem: async data => {
                        const isAsset = data && data.isAsset;
                        assetBox.classList.toggle('d-none', !isAsset);
                        assetSel.required = !!isAsset;
                        qtyIn.readOnly = !!isAsset;
                        if (isAsset) {
                            qtyIn.value = 1;
                            $('#f_returnable', form).checked = true;
                            const list = (await get(`${API}/assets/in-stock/${$('[name=itemId]', form).value}`)).data;
                            assetSel.innerHTML = '<option value="">— Choose asset —</option>' + list.map(a => `<option value="${a.id}" data-loc="${a.location_id || ''}">${esc(a.asset_tag)} · SN ${esc(a.serial_no || '-')} ${esc([a.brand, a.model].filter(Boolean).join(' '))}${a.location ? ' · ' + esc(a.location) : ''}</option>`).join('');
                            if (!list.length) assetSel.innerHTML = '<option value="">No asset of this item is in stock</option>';
                        } else assetSel.innerHTML = '';
                    }
                });
                assetSel.addEventListener('change', () => { const o = assetSel.selectedOptions[0]; if (o && o.dataset.loc) { $('[name=locationId]', form).value = o.dataset.loc; $('[name=locationId]', form).dispatchEvent(new Event('change')); } });
                const ret = $('#f_returnable', form);
                ret.addEventListener('change', () => $('[name=expectedReturn]', form).disabled = !ret.checked);
                const who = $('[name=issuedTo]', form);
                let t = null;
                const suggest = async () => {
                    try { people = (await get(`${API}/people?q=${encodeURIComponent(who.value.trim())}`)).data; } catch { people = []; }
                    $('#invPeople', form).innerHTML = people.map(p => `<option value="${esc(p.name)}">${esc([p.department, p.phone].filter(Boolean).join(' · '))}</option>`).join('');
                };
                who.addEventListener('input', () => {
                    clearTimeout(t); t = setTimeout(suggest, 250);
                    const p = people.find(x => x.name === who.value);
                    if (p) { if (!$('[name=issuedToPhone]', form).value && p.phone) $('[name=issuedToPhone]', form).value = p.phone; if (!$('[name=department]', form).value && p.department) $('[name=department]', form).value = p.department; }
                });
                suggest();
            },
            onSubmit: async form => {
                checkQty(form);
                const fd = formData(form);
                if (!$('#f_returnable', form).checked) fd.delete('expectedReturn');
                const j = await api('POST', API + '/issues', fd);
                await done();
                return j.message;
            }
        });
    }

    // ---------------------------------------------------------------- Returns
    pages.returns = function () {
        const r = R('returns');
        setActions(r.add ? '<button class="btn btn-sm btn-inv" type="button" data-add><i class="bi bi-arrow-counterclockwise me-1"></i>Record return</button>' : '');
        root().innerHTML = '<div class="inv-card"><div class="inv-card-body" id="lst"></div></div>';
        const list = List({
            el: $('#lst'), url: API + '/returns', dates: true, searchPh: 'Search person, item, issue no', empty: 'No returns recorded yet.',
            cols: [
                { h: 'Date', r: x => date(x.return_date) + `<div class="sub">${esc(x.no)}</div>` },
                { h: 'Item', main: true, r: x => `<b>${esc(x.item)}</b>${x.asset_tag ? ' ' + badge(x.asset_tag, 'brand') : ''}<div class="sub">${esc(x.issue_no)} · given ${date(x.issue_date)}</div>` },
                { h: 'From', r: x => `<b>${esc(x.issued_to)}</b><div class="sub">${esc(x.department || '')}</div>` },
                { h: 'Good', num: true, r: x => `<b class="text-success">${q2(x.qty_good)}</b>` },
                { h: 'Damaged', num: true, r: x => num(x.qty_damaged) ? `<b class="text-warning">${q2(x.qty_damaged)}</b>` : '0' },
                { h: 'Lost', num: true, r: x => num(x.qty_lost) ? `<b class="text-danger">${q2(x.qty_lost)}</b>` : '0' },
                { h: 'Still pending', num: true, r: x => num(x.still_pending) > 0 ? badge(q2(x.still_pending) + ' pending', 'warn') : badge('Closed', 'ok') },
                { h: 'Received by', r: x => esc(x.received_by) + (x.condition ? `<div class="sub">${esc(x.condition)}</div>` : '') },
                { h: 'Photo', r: x => fileLink(x.photo_path, 'Photo') },
            ]
        });
        document.addEventListener('click', e => { if (e.target.closest('[data-add]')) returnForm(null, async () => { await refreshMeta(); list.reload(); }); });
        if (params.get('issue') && r.add) returnForm(params.get('issue'), async () => { await refreshMeta(); list.reload(); });
    };

    function returnForm(issueId, done) {
        let rows = [];
        openForm({
            title: 'Record return', icon: 'bi-arrow-counterclockwise', size: 'lg', submit: 'Save return',
            body: `<div class="col-12"><label class="form-label req" for="f_find">Find the issue entry</label>
                    <div class="input-group"><span class="input-group-text"><i class="bi bi-search"></i></span><input class="form-control" id="f_find" placeholder="Type person name, item, serial or ISS number" autocomplete="off"></div></div>`
                + F.select('issueId', 'Pending entry', [], { req: true, col: 'col-12' })
                + `<div class="col-12" data-sum></div>`
                + F.text('qtyGood', 'Came back in good condition', { type: 'number', col: 'col-4', value: 0, attrs: 'min="0" step="0.01"', help: 'Goes back to stock.' })
                + F.text('qtyDamaged', 'Came back damaged', { type: 'number', col: 'col-4', value: 0, attrs: 'min="0" step="0.01"', help: 'Kept in damaged record.' })
                + F.text('qtyLost', 'Lost / missing', { type: 'number', col: 'col-4', value: 0, attrs: 'min="0" step="0.01"', help: 'Will not come back.' })
                + '<div class="col-12"><div class="d-flex flex-wrap gap-2 align-items-center"><button type="button" class="btn btn-sm btn-outline-inv" data-full>Full return (all good)</button><span class="small" data-after></span></div></div>'
                + F.text('returnDate', 'Return date', { type: 'date', req: true, value: today(), attrs: `max="${today()}"` })
                + F.text('receivedBy', 'Received by', { req: true, value: M.me })
                + F.text('condition', 'Condition when returned', { col: 'col-12', ph: 'e.g. Working, screen cracked, box missing' })
                + F.photo('photo', 'Photo at the time of return (proof of condition)', {})
                + F.area('remarks', 'Remarks', {}),
            onOpen: form => {
                const sel = $('[name=issueId]', form), find = $('#f_find', form);
                const load = async () => {
                    const qv = find.value.trim();
                    rows = (await get(`${API}/pending?size=200&q=${encodeURIComponent(qv)}`)).data.rows;
                    const keep = sel.value || issueId;
                    sel.innerHTML = '<option value="">— Choose —</option>' + rows.map(x => `<option value="${x.id}">${esc(x.no)} · ${esc(x.issued_to)} · ${esc(x.item)}${x.asset_tag ? ' (' + esc(x.asset_tag) + ')' : ''} · ${q2(x.pending_qty)} ${esc(x.unit)} pending · since ${date(x.issue_date)}</option>`).join('');
                    if (!rows.length) sel.innerHTML = '<option value="">Nothing pending' + (qv ? ' for “' + esc(qv) + '”' : '') + '</option>';
                    if (keep && rows.some(x => String(x.id) === String(keep))) sel.value = keep;
                    show();
                };
                const show = () => {
                    const x = rows.find(r => String(r.id) === sel.value);
                    $('[data-sum]', form).innerHTML = x ? `<div class="inv-summary"><div><b>${q2(x.qty)}</b><span>Given on ${date(x.issue_date)}</span></div><div><b>${q2(x.settled_qty)}</b><span>Already back</span></div><div><b class="text-warning">${q2(x.pending_qty)}</b><span>Pending (${x.days_pending} days)</span></div></div>
                        ${x.photo_path ? `<div class="small mt-2">Photo when given: <a href="${esc(x.photo_path)}" target="_blank" rel="noopener">open</a></div>` : ''}` : '';
                    after();
                };
                const after = () => {
                    const x = rows.find(r => String(r.id) === sel.value);
                    const n = num($('[name=qtyGood]', form).value) + num($('[name=qtyDamaged]', form).value) + num($('[name=qtyLost]', form).value);
                    const el = $('[data-after]', form);
                    if (!x) { el.textContent = ''; return; }
                    const left = num(x.pending_qty) - n;
                    el.innerHTML = left < 0 ? `<span class="text-danger">Only ${q2(x.pending_qty)} pending – you entered ${q2(n)}.</span>`
                        : left === 0 ? '<span class="text-success">This will close the entry (full return).</span>' : `After this, <b>${q2(left)}</b> will still be pending (partial return).`;
                };
                let t = null;
                find.addEventListener('input', () => { clearTimeout(t); t = setTimeout(load, 300); });
                sel.addEventListener('change', show);
                form.addEventListener('input', e => { if (/^qty/.test(e.target.name)) after(); });
                $('[data-full]', form).addEventListener('click', () => { const x = rows.find(r => String(r.id) === sel.value); if (!x) return; $('[name=qtyGood]', form).value = x.pending_qty; $('[name=qtyDamaged]', form).value = 0; $('[name=qtyLost]', form).value = 0; after(); });
                load();
            },
            onSubmit: async form => {
                const x = rows.find(r => String(r.id) === $('[name=issueId]', form).value);
                const n = num($('[name=qtyGood]', form).value) + num($('[name=qtyDamaged]', form).value) + num($('[name=qtyLost]', form).value);
                if (!x) throw new Error('Please choose the entry being returned.');
                if (n <= 0) throw new Error('Please enter how many came back (good, damaged or lost).');
                if (n > num(x.pending_qty)) throw new Error(`Only ${q2(x.pending_qty)} is pending with ${x.issued_to}.`);
                const j = await api('POST', API + '/returns', formData(form));
                await done();
                return j.message;
            }
        });
    }

    // ---------------------------------------------------------------- Pending
    pages.pending = function () {
        root().innerHTML = `<ul class="nav nav-pills gap-2 mb-3"><li class="nav-item"><button class="nav-link active" data-tab="e" type="button">By entry</button></li>
            <li class="nav-item"><button class="nav-link" data-tab="p" type="button">By person</button></li></ul>
            <div class="inv-card" data-pane="e"><div class="inv-card-body" id="lst"></div></div>
            <div class="inv-card d-none" data-pane="p"><div class="inv-card-body" id="ppl"></div></div>`;
        $$('[data-tab]').forEach(b => b.classList.add('rounded-pill'));
        const list = List({
            el: $('#lst'), url: API + '/pending', dates: true, searchPh: 'Search person, item, department, serial', empty: 'Nothing is pending. Everything given has come back.', emptyIcon: 'bi-check2-circle',
            status: [['', 'All pending'], ['overdue', 'Overdue only']],
            cols: [
                { h: 'Person', main: true, r: x => `<b>${esc(x.issued_to)}</b><div class="sub">${esc([x.department, x.issued_to_phone].filter(Boolean).join(' · '))}</div>` },
                { h: 'Item', r: x => `${esc(x.item)}${x.asset_tag ? ' ' + badge(x.asset_tag, 'brand') : ''}<div class="sub">${esc(x.no)}${x.serial_no ? ' · SN ' + esc(x.serial_no) : ''}</div>` },
                { h: 'Given', num: true, r: x => qty(x.qty, x.unit) },
                { h: 'Back', num: true, r: x => q2(x.settled_qty) },
                { h: 'Pending', num: true, r: x => `<b class="text-warning">${q2(x.pending_qty)}</b>` },
                { h: 'Pending since', r: x => `${date(x.issue_date)}<div class="sub">${x.days_pending} days</div>` },
                { h: 'Expected back', r: x => x.expected_return ? date(x.expected_return) + (x.overdue ? ' ' + badge('Overdue', 'bad') : '') : '<span class="sub">-</span>' },
                { h: '', act: true, r: x => R('returns').add ? actionBtn('<i class="bi bi-arrow-counterclockwise"></i> Record return', 'btn-outline-inv', `data-ret="${x.id}"`) : '' },
            ]
        });
        let pplLoaded = false;
        const loadPeople = async () => {
            const rows = (await get(API + '/pending/people')).data;
            $('#ppl').innerHTML = rows.length ? `<div class="table-responsive"><table class="table inv-table inv-cards"><thead><tr><th>Person</th><th>Items</th><th class="text-end">Entries</th><th class="text-end">Pending qty</th><th>Oldest since</th><th></th></tr></thead><tbody>
                ${rows.map(p => `<tr><td class="inv-main" data-label="Person"><div><b>${esc(p.person)}</b>${p.overdue ? ' ' + badge('Overdue', 'bad') : ''}<div class="sub">${esc([p.department, p.phone].filter(Boolean).join(' · '))}</div></div></td>
                  <td data-label="Items">${esc(p.items)}</td><td class="num" data-label="Entries">${p.entries}</td><td class="num" data-label="Pending qty"><b class="text-warning">${q2(p.pending_qty)}</b></td>
                  <td data-label="Oldest since">${date(p.oldest_issue)}<div class="sub">${p.oldest_days} days</div></td>
                  <td class="inv-act text-end">${actionBtn('<i class="bi bi-list-ul"></i> Show entries', 'btn-outline-inv', `data-person="${esc(p.person)}"`)}</td></tr>`).join('')}</tbody></table></div>`
                : '<div class="inv-empty"><i class="bi bi-check2-circle text-success"></i>Nobody has any pending item.</div>';
        };
        const tab = t => {
            $$('[data-tab]').forEach(b => b.classList.toggle('active', b.dataset.tab === t));
            $$('[data-pane]').forEach(p => p.classList.toggle('d-none', p.dataset.pane !== t));
            if (t === 'p' && !pplLoaded) { pplLoaded = true; loadPeople(); }
        };
        document.addEventListener('click', e => {
            const t = e.target.closest('[data-tab]'); if (t) tab(t.dataset.tab);
            const p = e.target.closest('[data-person]'); if (p) { tab('e'); list.setQuery(p.dataset.person); }
            const rt = e.target.closest('[data-ret]'); if (rt) location.href = '/Inventory/Returns?issue=' + rt.dataset.ret;
        });
        if (params.get('tab') === 'person') tab('p');
    };

    // ---------------------------------------------------------------- Damage
    pages.damage = function () {
        const r = R('damage');
        setActions(r.add ? '<button class="btn btn-sm btn-inv" type="button" data-add><i class="bi bi-exclamation-octagon me-1"></i>Record damaged / lost</button>' : '');
        root().innerHTML = '<div class="inv-card"><div class="inv-card-body" id="lst"></div></div>';
        const list = List({
            el: $('#lst'), url: API + '/damages', dates: true, searchPh: 'Search item, person, remarks', empty: 'No damaged, missing or lost stock recorded.', emptyIcon: 'bi-shield-check',
            status: [['', 'All types'], ['damaged', 'Damaged'], ['missing', 'Missing'], ['lost', 'Lost']],
            cols: [
                { h: 'Date', r: x => date(x.report_date) + `<div class="sub">${esc(x.no)}</div>` },
                { h: 'Item', main: true, r: x => `<b>${esc(x.item)}</b>${x.asset_tag ? ' ' + badge(x.asset_tag, 'brand') : ''}<div class="sub">${esc(x.item_code)}</div>` },
                { h: 'Type', r: x => statusBadge(x.kind) },
                { h: 'Qty', num: true, r: x => qty(x.qty, x.unit) },
                { h: 'Value', num: true, r: x => money(x.value) },
                { h: 'Source', r: x => x.source === 'Return' ? `Return from <b>${esc(x.person || '')}</b><div class="sub">${esc(x.issue_no)}</div>` : 'Found in store' + `<div class="sub">${esc(x.location)}</div>` },
                { h: 'Remarks', r: x => esc(x.remarks || '') },
                { h: 'Photo', r: x => fileLink(x.photo_path, 'Photo') },
            ]
        });
        document.addEventListener('click', e => { if (e.target.closest('[data-add]')) damageForm(async () => { await refreshMeta(); list.reload(); }); });
    };

    function damageForm(done) {
        openForm({
            title: 'Record damaged / missing / lost stock', icon: 'bi-exclamation-octagon', size: 'lg', submit: 'Save',
            body: '<div class="col-12"><div class="alert alert-info small py-2 mb-0"><i class="bi bi-info-circle me-1"></i>For items that come back damaged from a person, use <a href="/Inventory/Returns">Stock Return</a>. For assets (laptop, tablet …) use <a href="/Inventory/Assets">Asset Tracking</a>.</div></div>'
                + F.select('itemId', 'Item', itemOptions(i => !i.is_asset && num(i.available) > 0), { req: true, col: 'col-12 col-md-7' })
                + F.select('locationId', 'Store / location', locOptions(), { req: true, col: 'col-12 col-md-5', blank: false })
                + '<div class="col-12"><div data-avail></div></div>'
                + `<div class="col-12"><label class="form-label req">Type</label><div class="btn-group w-100" role="group">
                    <input type="radio" class="btn-check" name="kind" id="k1" value="Damaged" checked><label class="btn btn-outline-warning" for="k1">Damaged</label>
                    <input type="radio" class="btn-check" name="kind" id="k2" value="Missing"><label class="btn btn-outline-secondary" for="k2">Missing</label>
                    <input type="radio" class="btn-check" name="kind" id="k3" value="Lost"><label class="btn btn-outline-danger" for="k3">Lost</label></div></div>`
                + F.text('qty', 'Quantity', { type: 'number', req: true, col: 'col-6', attrs: 'min="0.01" step="0.01"' })
                + F.text('reportDate', 'Date', { type: 'date', req: true, col: 'col-6', value: today(), attrs: `max="${today()}"` })
                + F.area('remarks', 'What happened', { req: true, ph: 'e.g. Water damage in store room' })
                + F.photo('photo', 'Photo (proof)', {}),
            onOpen: form => wireAvailability(form, {}),
            onSubmit: async form => {
                checkQty(form);
                const fd = formData(form);
                fd.set('kind', ($('[name=kind]:checked', form) || {}).value || 'Damaged');
                const j = await api('POST', API + '/damages', fd);
                await done();
                return j.message;
            }
        });
    }

    // ---------------------------------------------------------------- Assets
    pages.assets = function () {
        const r = R('assets');
        setActions(r.add ? '<button class="btn btn-sm btn-inv" type="button" data-add><i class="bi bi-plus-lg me-1"></i>Register asset</button>' : '');
        root().innerHTML = '<div class="inv-card"><div class="inv-card-body" id="lst"></div></div>';
        const assetItems = (M.items || []).filter(i => i.is_asset);
        const list = List({
            el: $('#lst'), url: API + '/assets', searchPh: 'Search tag, serial, item, brand, person', empty: assetItems.length ? 'No assets registered yet.' : 'No asset items yet. On Item Master, add an item (e.g. Laptop) and tick “Track as asset”.',
            status: [['', 'All status'], ['in stock', 'In stock'], ['assigned', 'With a person'], ['damaged', 'Damaged'], ['lost', 'Lost']],
            extra: `<select class="form-select form-select-sm inv-status" data-x="itemId" aria-label="Item"><option value="">All asset items</option>${assetItems.map(i => `<option value="${i.id}">${esc(i.name)}</option>`).join('')}</select>`,
            cols: [
                { h: 'Asset', main: true, r: x => `<div><b>${esc(x.asset_tag)}</b> · ${esc(x.item)}<div class="sub">${esc([x.brand, x.model].filter(Boolean).join(' ') || '')}</div></div>` },
                { h: 'Serial no', r: x => `<code>${esc(x.serial_no || '-')}</code>` },
                { h: 'Status', r: x => statusBadge(x.status) },
                { h: 'With', r: x => x.current_holder ? `<b>${esc(x.current_holder)}</b><div class="sub">since ${date(x.assigned_since)} · ${esc(x.issue_no)}</div>` : '<span class="sub">-</span>' },
                { h: 'Location', r: x => esc(x.location || '-') },
                { h: 'Warranty', r: x => x.warranty_till ? date(x.warranty_till) + (x.warranty_till < today() ? ' ' + badge('Expired', 'muted') : '') : '<span class="sub">-</span>' },
                { h: 'History', num: true, r: x => `${x.times_assigned}×` },
                {
                    h: '', act: true, r: x => actionBtn('<i class="bi bi-clock-history"></i> History', 'btn-outline-secondary', `data-hist="${x.id}" data-tag="${esc(x.asset_tag)}"`)
                        + (r.edit ? actionBtn('<i class="bi bi-pencil"></i>', 'btn-outline-inv', `data-edit='${esc(JSON.stringify(x))}' title="Edit"`) : '')
                        + (r.edit && x.status === 'In Stock' ? actionBtn('Damaged / lost', 'btn-outline-danger', `data-st="${x.id}" data-tag="${esc(x.asset_tag)}"`) : '')
                        + (r.edit && x.status === 'Damaged' ? actionBtn('Repaired', 'btn-outline-success', `data-rep="${x.id}" data-tag="${esc(x.asset_tag)}"`) : '')
                        + (x.status === 'In Stock' && R('issue').add ? actionBtn('Give', 'btn-inv', `data-give="${x.item_id}"`) : '')
                },
            ]
        });
        const after = async () => { await refreshMeta(); list.reload(); };
        document.addEventListener('click', async e => {
            if (e.target.closest('[data-add]')) assetForm(null, after);
            const ed = e.target.closest('[data-edit]'); if (ed) assetForm(JSON.parse(ed.dataset.edit), after);
            const h = e.target.closest('[data-hist]'); if (h) assetHistory(h.dataset.hist, h.dataset.tag);
            const s = e.target.closest('[data-st]'); if (s) assetStatus(s.dataset.st, s.dataset.tag, false, after);
            const rp = e.target.closest('[data-rep]'); if (rp) assetStatus(rp.dataset.rep, rp.dataset.tag, true, after);
            const g = e.target.closest('[data-give]'); if (g) location.href = '/Inventory/Issue?add=1&item=' + g.dataset.give;
        });
    };

    function assetForm(a, done) {
        const add = !a;
        const items = (M.items || []).filter(i => i.is_asset);
        openForm({
            title: add ? 'Register asset' : 'Edit asset ' + a.asset_tag, icon: 'bi-laptop', size: 'lg', submit: add ? 'Register' : 'Save',
            body: (add ? F.select('itemId', 'Asset item', items.map(i => [i.id, `${i.name} (${i.item_code}) – stock ${q2(i.available)}`]), { req: true, col: 'col-12', help: 'Only items marked “Track as asset” are listed.' }) : '')
                + F.text('assetTag', 'Asset tag', { value: a && a.asset_tag, ph: 'Leave empty for automatic (AST-00001)' })
                + F.text('serialNo', 'Serial number', { value: a && a.serial_no })
                + F.text('brand', 'Brand', { value: a && a.brand, col: 'col-6' })
                + F.text('model', 'Model', { value: a && a.model, col: 'col-6' })
                + F.text('purchaseDate', 'Purchase date', { type: 'date', value: a && a.purchase_date ? String(a.purchase_date).slice(0, 10) : '', col: 'col-6 col-md-4', attrs: `max="${today()}"` })
                + F.text('purchasePrice', 'Price (₹)', { type: 'number', value: a && a.purchase_price, col: 'col-6 col-md-4', attrs: 'min="0" step="0.01"' })
                + F.text('warrantyTill', 'Warranty till', { type: 'date', value: a && a.warranty_till ? String(a.warranty_till).slice(0, 10) : '', col: 'col-12 col-md-4' })
                + (add ? F.select('locationId', 'Kept at', locOptions(), { blank: false })
                    + F.check('addToStock', '<b>Add 1 to stock now</b>', { col: 'col-12 col-md-6', help: 'Tick when this asset was NOT entered through Purchase / Inward (e.g. it was already in the office). Leave unticked if its stock is already added.' }) : '')
                + F.area('remarks', 'Remarks', { value: a && a.remarks }),
            onSubmit: async form => {
                const j = await api(add ? 'POST' : 'PUT', add ? API + '/assets' : `${API}/assets/${a.id}`, json(form));
                await done();
                return j.message;
            }
        });
    }

    async function assetHistory(id, tag) {
        const rows = (await get(`${API}/assets/${id}/history`)).data;
        openForm({
            title: 'Assignment history – ' + tag, icon: 'bi-clock-history', size: 'lg', noSubmit: true,
            body: '<div class="col-12">' + (rows.length ? `<div class="table-responsive"><table class="table table-sm small"><thead><tr><th>Given to</th><th>Given on</th><th>Returned on</th><th class="text-end">Days</th><th>Condition (given → returned)</th><th>Photos</th></tr></thead><tbody>
                ${rows.map(h => `<tr><td><b>${esc(h.assigned_to)}</b><div class="text-muted">${esc(h.department || '')} ${esc(h.issue_no)}</div></td><td>${date(h.assigned_date)}</td><td>${h.returned_date ? date(h.returned_date) : badge('With person', 'info')}</td>
                  <td class="text-end">${h.days}</td><td>${esc(h.condition_out || '-')} → ${esc(h.condition_in || '-')}</td><td>${h.photo_out ? `<a href="${esc(h.photo_out)}" target="_blank" rel="noopener">given</a>` : ''} ${h.photo_in ? `<a href="${esc(h.photo_in)}" target="_blank" rel="noopener">returned</a>` : ''}</td></tr>`).join('')}</tbody></table></div>`
                : '<div class="text-muted">This asset has never been given to anyone.</div>') + '</div>'
        });
    }

    function assetStatus(id, tag, repaired, done) {
        openForm({
            title: (repaired ? 'Mark repaired – ' : 'Mark damaged / lost – ') + tag, icon: repaired ? 'bi-tools' : 'bi-exclamation-octagon', submit: 'Save',
            body: (repaired ? '<input type="hidden" name="status" value="Repaired"><div class="col-12 small text-muted">The asset goes back to stock (+1).</div>'
                : F.select('status', 'Status', [['Damaged', 'Damaged'], ['Lost', 'Lost']], { req: true, blank: false, col: 'col-12', help: 'Stock is reduced by 1 and the asset is kept in the damaged / lost record.' }))
                + F.text('date', 'Date', { type: 'date', req: true, value: today(), col: 'col-12', attrs: `max="${today()}"` })
                + F.area('remarks', 'Remarks', { req: true }),
            onSubmit: async form => {
                const o = json(form);
                const j = await api('PUT', `${API}/assets/${id}/status`, { status: $('[name=status]', form).value, date: o.date, remarks: o.remarks });
                await done();
                return j.message;
            }
        });
    }

    // ---------------------------------------------------------------- Transfers
    pages.transfers = function () {
        const r = R('transfers');
        setActions(r.add ? '<button class="btn btn-sm btn-inv" type="button" data-add><i class="bi bi-arrow-left-right me-1"></i>New transfer</button>' : '');
        root().innerHTML = '<div class="inv-card"><div class="inv-card-body" id="lst"></div></div>';
        const list = List({
            el: $('#lst'), url: API + '/transfers', dates: true, searchPh: 'Search item or place', empty: 'No transfers yet.',
            cols: [
                { h: 'Date', r: x => date(x.transfer_date) + `<div class="sub">${esc(x.no)}</div>` },
                { h: 'Item', main: true, r: x => `<b>${esc(x.item)}</b><div class="sub">${esc(x.item_code)}</div>` },
                { h: 'From → To', r: x => `${esc(x.from_location)} <i class="bi bi-arrow-right mx-1"></i> <b>${esc(x.to_location)}</b>` },
                { h: 'Qty', num: true, r: x => qty(x.qty, x.unit) },
                { h: 'Remarks', r: x => esc(x.remarks || '') },
                { h: 'By', r: x => esc(x.created_by || '') },
            ]
        });
        document.addEventListener('click', e => { if (e.target.closest('[data-add]')) transferForm(async () => { await refreshMeta(); list.reload(); }); });
    };

    function transferForm(done) {
        if ((M.locations || []).length < 2) { toast('info', 'Add another place first', 'Stock can be moved between two places. Add a store, department or branch on Vendors & Locations.'); return; }
        openForm({
            title: 'Stock transfer', icon: 'bi-arrow-left-right', size: 'lg', submit: 'Transfer',
            body: F.select('itemId', 'Item', itemOptions(i => num(i.available) > 0), { req: true, col: 'col-12' })
                + F.select('fromLocationId', 'From', locOptions(), { req: true, blank: false })
                + F.select('toLocationId', 'To', locOptions(), { req: true })
                + '<div class="col-12"><div data-avail></div></div>'
                + F.text('qty', 'Quantity', { type: 'number', req: true, col: 'col-6', attrs: 'min="0.01" step="0.01"' })
                + F.text('transferDate', 'Date', { type: 'date', req: true, col: 'col-6', value: today(), attrs: `max="${today()}"` })
                + F.area('remarks', 'Remarks / reason', {}),
            onOpen: form => wireAvailability(form, { loc: 'fromLocationId' }),
            onSubmit: async form => {
                checkQty(form);
                const o = json(form);
                if (o.fromLocationId === o.toLocationId) throw new Error('From and To cannot be the same place.');
                const j = await api('POST', API + '/transfers', o);
                await done();
                return j.message;
            }
        });
    }

    // ---------------------------------------------------------------- Adjustments
    pages.adjustments = function () {
        const r = R('adjustments');
        setActions(r.add ? '<button class="btn btn-sm btn-inv" type="button" data-add><i class="bi bi-sliders2 me-1"></i>New adjustment</button>' : '');
        root().innerHTML = '<div class="inv-card"><div class="inv-card-body" id="lst"></div></div>';
        const list = List({
            el: $('#lst'), url: API + '/adjustments', dates: true, searchPh: 'Search item or reason', empty: 'No adjustments yet.',
            cols: [
                { h: 'Date', r: x => date(x.adjust_date) + `<div class="sub">${esc(x.no)}</div>` },
                { h: 'Item', main: true, r: x => `<b>${esc(x.item)}</b><div class="sub">${esc(x.location)}</div>` },
                { h: 'System', num: true, r: x => qty(x.system_qty, x.unit) },
                { h: 'Counted', num: true, r: x => qty(x.physical_qty, x.unit) },
                { h: 'Difference', num: true, r: x => `<b class="${num(x.difference) < 0 ? 'text-danger' : 'text-success'}">${num(x.difference) > 0 ? '+' : ''}${q2(x.difference)}</b>` },
                { h: 'Value', num: true, r: x => money(x.value) },
                { h: 'Reason', r: x => esc(x.reason) },
                { h: 'By', r: x => esc(x.created_by || '') },
            ]
        });
        document.addEventListener('click', e => { if (e.target.closest('[data-add]')) adjustForm(async () => { await refreshMeta(); list.reload(); }); });
    };

    function adjustForm(done) {
        openForm({
            title: 'Stock adjustment (physical count)', icon: 'bi-sliders2', size: 'lg', submit: 'Save adjustment',
            body: F.select('itemId', 'Item', itemOptions(), { req: true, col: 'col-12 col-md-7' })
                + F.select('locationId', 'Store / location', locOptions(), { req: true, col: 'col-12 col-md-5', blank: false })
                + '<div class="col-12"><div data-avail></div></div>'
                + F.text('physicalQty', 'Counted (physical) quantity', { type: 'number', req: true, col: 'col-6', attrs: 'min="0" step="0.01"' })
                + `<div class="col-6"><label class="form-label">Difference</label><div class="form-control bg-light fw-bold" data-diff>–</div></div>`
                + F.text('adjustDate', 'Date of count', { type: 'date', req: true, col: 'col-6', value: today(), attrs: `max="${today()}"` })
                + F.text('reason', 'Reason', { req: true, col: 'col-6', ph: 'e.g. Yearly stock count' }),
            onOpen: form => {
                let sys = null;
                const diff = () => {
                    const p = $('[name=physicalQty]', form).value, el = $('[data-diff]', form);
                    if (sys === null || p === '') { el.textContent = '–'; return; }
                    const d = num(p) - sys;
                    el.innerHTML = d === 0 ? 'No difference' : `<span class="${d < 0 ? 'text-danger' : 'text-success'}">${d > 0 ? '+' : ''}${q2(d)}</span> <span class="small fw-normal">(${d < 0 ? 'stock will go down' : 'stock will go up'})</span>`;
                };
                wireAvailability(form, { max: false, onShow: a => { sys = a; diff(); } });
                form.addEventListener('input', diff);
            },
            onSubmit: async form => {
                const j = await api('POST', API + '/adjustments', json(form));
                await done();
                return j.message;
            }
        });
    }

    // ---------------------------------------------------------------- Low stock
    pages.lowstock = function () {
        const r = R('lowstock');
        const st = params.get('status') || '';
        root().innerHTML = `<div class="alert alert-light border small"><i class="bi bi-info-circle me-1"></i><b>How the alert works:</b> every item has an <b>alert quantity</b>. Example: alert quantity 20 – when the stock becomes 20 or less, the item shows here as <b>Low stock</b>. At 0 it shows as <b>Out of stock</b>. Set the alert and reorder quantity with “Set alert”.</div>
            <div class="inv-card"><div class="inv-card-body" id="lst"></div></div>`;
        const list = List({
            el: $('#lst'), url: API + '/lowstock', searchPh: 'Search item', empty: st === 'all' ? 'No items.' : 'No item is low or out of stock.', emptyIcon: 'bi-check2-circle', statusDefault: st,
            status: [['', 'Low + out of stock'], ['low', 'Low stock only'], ['out', 'Out of stock only'], ['all', 'All items (alert settings)']],
            cols: [
                { h: 'Item', main: true, r: x => `<b>${esc(x.name)}</b><div class="sub">${esc(x.item_code)}${x.category ? ' · ' + esc(x.category) : ''}</div>` },
                { h: 'Available', num: true, r: x => `<b>${q2(x.available)}</b> <span class="sub">${esc(x.unit)}</span>` },
                { h: 'Alert at', num: true, r: x => q2(x.min_stock) },
                { h: 'Reorder qty', num: true, r: x => q2(x.reorder_qty) },
                { h: 'Status', r: x => statusBadge(x.stock_status) },
                { h: 'Last stock in', r: x => date(x.last_in) },
                { h: '', act: true, r: x => (r.edit ? actionBtn('<i class="bi bi-bell"></i> Set alert', 'btn-outline-inv', `data-alert='${esc(JSON.stringify({ id: x.id, name: x.name, min: x.min_stock, re: x.reorder_qty, unit: x.unit }))}'`) : '')
                    + (R('purchases').add ? actionBtn('<i class="bi bi-cart-plus"></i> Purchase', 'btn-inv', `data-buy="${x.id}"`) : '') },
            ]
        });
        document.addEventListener('click', e => {
            const a = e.target.closest('[data-alert]');
            if (a) {
                const x = JSON.parse(a.dataset.alert);
                openForm({
                    title: 'Low stock alert – ' + x.name, icon: 'bi-bell', submit: 'Save',
                    body: F.text('minStock', `Alert quantity (${x.unit})`, { type: 'number', req: true, value: x.min, col: 'col-6', attrs: 'min="0" step="0.01"', help: 'Alert when stock is this or less. 0 = no low-stock alert.' })
                        + F.text('reorderQty', `Reorder quantity (${x.unit})`, { type: 'number', value: x.re, col: 'col-6', attrs: 'min="0" step="0.01"', help: 'How much to buy each time.' }),
                    onSubmit: async form => { const j = await api('PUT', `${API}/items/${x.id}/alert`, json(form)); await refreshMeta(); list.reload(); showAlert(); return j.message; }
                });
            }
            const b = e.target.closest('[data-buy]'); if (b) location.href = '/Inventory/Purchases?item=' + b.dataset.buy;
        });
    };

    // ---------------------------------------------------------------- Reports
    pages.reports = function () {
        const r = R('reports');
        const reps = M.reports || [];
        root().innerHTML = `<div class="inv-rep-list mb-3" id="repList">${reps.map(x => `<button type="button" class="inv-rep" data-rep="${x.key}"><i class="bi ${x.icon}"></i><span><b>${esc(x.title)}</b><small>${esc(x.info)}</small></span></button>`).join('')}</div>
            <div class="inv-card d-none" id="repBox"><div class="inv-card-body">
              <div class="d-flex flex-wrap gap-2 justify-content-between align-items-start mb-2"><div><h5 id="repTitle"></h5><div class="small text-muted" id="repInfo"></div></div>
                <div class="d-flex flex-wrap gap-2">${r.export ? '<button class="btn btn-sm btn-outline-success" data-exp="xlsx" type="button"><i class="bi bi-file-earmark-excel me-1"></i>Excel</button><button class="btn btn-sm btn-outline-danger" data-exp="pdf" type="button"><i class="bi bi-file-earmark-pdf me-1"></i>PDF</button>' : ''}
                ${r.print ? '<button class="btn btn-sm btn-outline-secondary" data-print type="button"><i class="bi bi-printer me-1"></i>Print</button>' : ''}</div></div>
              <div class="inv-toolbar"><div class="input-group input-group-sm inv-search"><span class="input-group-text"><i class="bi bi-search"></i></span><input type="search" class="form-control" id="repQ" placeholder="Search in this report"></div>
                <input type="date" class="form-control form-control-sm inv-date" id="repFrom" aria-label="From date" title="From"><input type="date" class="form-control form-control-sm inv-date" id="repTo" aria-label="To date" title="To">
                <div class="btn-group btn-group-sm" id="repQuick"><button type="button" class="btn btn-outline-secondary" data-range="month">This month</button><button type="button" class="btn btn-outline-secondary" data-range="last">Last month</button><button type="button" class="btn btn-outline-secondary" data-range="year">This year</button><button type="button" class="btn btn-outline-secondary" data-range="">All</button></div></div>
              <div class="table-responsive"><table class="table inv-table inv-cards" id="repTable"></table></div>
              <div class="inv-pager"><span id="repInfoRows"></span><div class="d-flex gap-2 align-items-center"><select class="form-select form-select-sm" id="repSize" style="width:auto" aria-label="Rows per page"><option>25</option><option>50</option><option>100</option></select>
                <div class="btn-group btn-group-sm"><button class="btn btn-outline-secondary" id="repPrev" type="button"><i class="bi bi-chevron-left"></i> Prev</button><button class="btn btn-outline-secondary" id="repNext" type="button">Next <i class="bi bi-chevron-right"></i></button></div></div></div>
            </div></div>`;
        const st = { key: '', page: 1, size: 25, total: 0 };
        const fmt = (v, kind) => {
            if (v === null || v === undefined || v === '') return kind === 'num' || kind === 'money' ? '0' : '<span class="sub">-</span>';
            if (kind === 'money') return money(v);
            if (kind === 'num') return q2(v);
            if (kind === 'date') return date(v);
            const s = String(v);
            if (['Out of stock', 'Low stock', 'In stock', 'Received', 'Part received', 'Not received', 'Damaged', 'Lost', 'Missing', 'Assigned', 'In Stock'].includes(s)) return statusBadge(s);
            if (s === 'Yes') return badge('Overdue', 'bad');
            return esc(s);
        };
        const qs = (extra) => {
            const u = new URLSearchParams({ q: $('#repQ').value.trim(), ...extra });
            if ($('#repFrom').value) u.set('from', $('#repFrom').value);
            if ($('#repTo').value) u.set('to', $('#repTo').value);
            return u.toString();
        };
        let seq = 0, timer = null;
        async function run() {
            const my = ++seq;
            const t = $('#repTable');
            t.innerHTML = '<tbody><tr class="inv-empty-row"><td class="inv-empty"><span class="spinner-border spinner-border-sm"></span> Loading…</td></tr></tbody>';
            try {
                const j = await get(`${API}/reports/${st.key}?${qs({ page: st.page, size: st.size })}`);
                if (my !== seq) return;
                st.total = j.total;
                const cols = j.columns;
                t.innerHTML = `<thead><tr>${cols.map(c => `<th class="${c.kind === 'num' || c.kind === 'money' ? 'text-end' : ''}">${esc(c.header)}</th>`).join('')}</tr></thead>
                    <tbody>${j.rows.length ? j.rows.map(row => `<tr>${cols.map((c, i) => `<td class="${c.kind === 'num' || c.kind === 'money' ? 'num' : ''} ${i === 0 ? '' : ''}" data-label="${esc(c.header)}">${fmt(row[c.field], c.kind)}</td>`).join('')}</tr>`).join('')
                        : `<tr class="inv-empty-row"><td colspan="${cols.length}" class="inv-empty"><i class="bi bi-inbox"></i>No data for these filters.</td></tr>`}</tbody>
                    ${cols.some(c => c.sum) && j.rows.length ? `<tfoot><tr>${cols.map((c, i) => `<td class="${c.sum ? 'num' : ''}" data-label="${c.sum ? 'Total ' + esc(c.header) : ''}">${i === 0 ? 'Total (all pages)' : c.sum ? fmt(j.totals[c.field], c.kind) : ''}</td>`).join('')}</tr></tfoot>` : ''}`;
                const from = st.total ? (st.page - 1) * st.size + 1 : 0;
                $('#repInfoRows').textContent = st.total ? `${from}–${Math.min(st.page * st.size, st.total)} of ${st.total} rows` : '';
                $('#repPrev').disabled = st.page <= 1;
                $('#repNext').disabled = st.page * st.size >= st.total;
            } catch (e) { t.innerHTML = `<tbody><tr><td class="inv-empty text-danger">${esc(e.message)}</td></tr></tbody>`; }
        }
        function open(key) {
            const def = reps.find(x => x.key === key); if (!def) return;
            st.key = key; st.page = 1;
            $$('.inv-rep').forEach(b => b.classList.toggle('active', b.dataset.rep === key));
            $('#repBox').classList.remove('d-none');
            $('#repTitle').innerHTML = `<i class="bi ${def.icon} me-1"></i>${esc(def.title)}`;
            $('#repInfo').textContent = def.info + (def.hasDates ? '' : ' (date filter does not apply to this report)');
            $('#repFrom').disabled = $('#repTo').disabled = !def.hasDates;
            $$('#repQuick button').forEach(b => b.disabled = !def.hasDates);
            history.replaceState(null, '', '/Inventory/Reports?r=' + key);
            run();
            if (window.innerWidth < 768) $('#repBox').scrollIntoView({ behavior: 'smooth' });
        }
        const pad = n => String(n).padStart(2, '0');
        const ymd = d => `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`;
        document.addEventListener('click', e => {
            const b = e.target.closest('[data-rep]'); if (b) open(b.dataset.rep);
            const rg = e.target.closest('[data-range]');
            if (rg) {
                const t = new Date(today() + 'T00:00:00'); let f = '', to = '';
                if (rg.dataset.range === 'month') { f = ymd(new Date(t.getFullYear(), t.getMonth(), 1)); to = ymd(t); }
                if (rg.dataset.range === 'last') { f = ymd(new Date(t.getFullYear(), t.getMonth() - 1, 1)); to = ymd(new Date(t.getFullYear(), t.getMonth(), 0)); }
                if (rg.dataset.range === 'year') { f = ymd(new Date(t.getFullYear(), 0, 1)); to = ymd(t); }
                $('#repFrom').value = f; $('#repTo').value = to; st.page = 1; run();
            }
            const x = e.target.closest('[data-exp]'); if (x) location.href = `${API}/reports/${st.key}/export?${qs({ format: x.dataset.exp })}`;
            if (e.target.closest('[data-print]')) window.open(`/Inventory/Print/${st.key}?${qs({})}`, '_blank');
        });
        $('#repQ').addEventListener('input', () => { clearTimeout(timer); timer = setTimeout(() => { st.page = 1; run(); }, 350); });
        ['repFrom', 'repTo'].forEach(id => $('#' + id).addEventListener('change', () => { st.page = 1; run(); }));
        $('#repSize').addEventListener('change', e => { st.size = +e.target.value; st.page = 1; run(); });
        $('#repPrev').addEventListener('click', () => { if (st.page > 1) { st.page--; run(); } });
        $('#repNext').addEventListener('click', () => { if (st.page * st.size < st.total) { st.page++; run(); } });
        if (params.get('q')) $('#repQ').value = params.get('q');
        if (params.get('r')) open(params.get('r'));
    };

    // ---------------------------------------------------------------- Masters
    pages.masters = function () {
        const r = R('masters');
        const tabs = [['vendors', 'Vendors', 'bi-shop'], ['locations', 'Stores / departments / branches', 'bi-geo-alt'], ['categories', 'Item categories', 'bi-tags']];
        let cur = params.get('tab') || 'vendors';
        root().innerHTML = `<ul class="nav nav-pills gap-2 mb-3 flex-nowrap overflow-auto">${tabs.map(t => `<li class="nav-item"><button class="nav-link rounded-pill text-nowrap" data-tab="${t[0]}" type="button"><i class="bi ${t[2]} me-1"></i>${t[1]}</button></li>`).join('')}</ul>
            <div class="inv-card"><div class="inv-card-body"><div class="d-flex justify-content-between align-items-center mb-2"><h5 id="mTitle"></h5><div id="mAdd"></div></div><div id="mList"></div></div></div>`;
        const can = k => k === 'categories' ? R('items') : r;
        async function show(k) {
            cur = k;
            $$('[data-tab]').forEach(b => b.classList.toggle('active', b.dataset.tab === k));
            $('#mTitle').textContent = tabs.find(t => t[0] === k)[1];
            $('#mAdd').innerHTML = can(k).add ? `<button class="btn btn-sm btn-inv" data-madd type="button"><i class="bi bi-plus-lg me-1"></i>Add</button>` : '';
            $('#mList').innerHTML = '<div class="inv-empty"><span class="spinner-border spinner-border-sm"></span></div>';
            let rows;
            try { rows = (await get(`${API}/masters/${k}`)).data; } catch (e) { $('#mList').innerHTML = `<div class="text-danger">${esc(e.message)}</div>`; return; }
            const cols = k === 'vendors'
                ? [['Vendor', x => `<b>${esc(x.name)}</b><div class="sub">${esc(x.contact || '')}</div>`, true], ['Phone / email', x => esc([x.phone, x.email].filter(Boolean).join(' · ') || '-')], ['GSTIN', x => esc(x.gstin || '-')], ['Address', x => esc(x.address || '-')], ['Purchases', x => x.purchases]]
                : k === 'locations'
                    ? [['Place', x => `<b>${esc(x.name)}</b> ${x.is_default ? badge('Default', 'brand') : ''}`, true], ['Type', x => esc(x.kind)], ['Stock here', x => q2(x.stock)]]
                    : [['Category', x => `<b>${esc(x.name)}</b>`, true], ['Items', x => x.items]];
            $('#mList').innerHTML = rows.length ? `<div class="table-responsive"><table class="table inv-table inv-cards"><thead><tr>${cols.map(c => `<th>${c[0]}</th>`).join('')}<th>Status</th><th></th></tr></thead><tbody>
                ${rows.map(x => `<tr>${cols.map(c => `<td class="${c[2] ? 'inv-main' : ''}" data-label="${c[0]}">${c[1](x)}</td>`).join('')}<td data-label="Status">${x.is_active ? badge('Active', 'ok') : badge('Inactive', 'muted')}</td>
                  <td class="inv-act text-end">${can(k).edit ? actionBtn('<i class="bi bi-pencil"></i> Edit', 'btn-outline-inv', `data-medit='${esc(JSON.stringify(x))}'`)
                    + actionBtn(x.is_active ? 'Make inactive' : 'Make active', 'btn-outline-secondary', `data-mtoggle='${esc(JSON.stringify({ id: x.id, name: x.name, kind: x.kind, active: !x.is_active }))}'`) : ''}</td></tr>`).join('')}</tbody></table></div>`
                : '<div class="inv-empty"><i class="bi bi-inbox"></i>Nothing added yet.</div>';
        }
        function form(x) {
            const add = !x;
            const body = cur === 'vendors'
                ? F.text('name', 'Vendor name', { req: true, value: x && x.name }) + F.text('contact', 'Contact person', { value: x && x.contact }) + F.text('phone', 'Phone', { type: 'tel', value: x && x.phone })
                  + F.text('email', 'Email', { type: 'email', value: x && x.email }) + F.text('gstin', 'GSTIN', { value: x && x.gstin }) + F.area('address', 'Address', { value: x && x.address })
                : cur === 'locations'
                    ? F.text('name', 'Name', { req: true, value: x && x.name, ph: 'e.g. Main Store, Training Dept, Pune Branch' }) + F.select('kind', 'Type', [['Store', 'Store'], ['Department', 'Department'], ['Branch', 'Branch'], ['Location', 'Other location']], { value: x ? x.kind : 'Store', blank: false })
                      + F.check('isDefault', 'Default store (used when no place is chosen)', { checked: x && x.is_default })
                    : F.text('name', 'Category name', { req: true, value: x && x.name, col: 'col-12' });
            openForm({
                title: (add ? 'Add ' : 'Edit ') + ({ vendors: 'vendor', locations: 'store / location', categories: 'category' }[cur]), icon: 'bi-pencil-square', size: cur === 'vendors' ? 'lg' : '',
                body,
                onSubmit: async f => {
                    const o = json(f);
                    const j = await api(add ? 'POST' : 'PUT', add ? `${API}/masters/${cur}` : `${API}/masters/${cur}/${x.id}`, o);
                    await refreshMeta(); show(cur);
                    return j.message;
                }
            });
        }
        document.addEventListener('click', async e => {
            const t = e.target.closest('[data-tab]'); if (t) show(t.dataset.tab);
            if (e.target.closest('[data-madd]')) form(null);
            const ed = e.target.closest('[data-medit]'); if (ed) form(JSON.parse(ed.dataset.medit));
            const tg = e.target.closest('[data-mtoggle]');
            if (tg) {
                const x = JSON.parse(tg.dataset.mtoggle);
                if (!await confirmBox((x.active ? 'Make active: ' : 'Make inactive: ') + x.name + '?', x.active ? '' : 'It will not be offered in forms any more. Its history stays.')) return;
                try { await api('PUT', `${API}/masters/${cur}/${x.id}`, { name: x.name, kind: x.kind, isActive: x.active }); await refreshMeta(); show(cur); }
                catch (err) { toast('error', 'Not changed', err.message); }
            }
        });
        show(cur);
    };

    // ==================================================================
    // Boot
    // ==================================================================
    function nav() {
        const el = $('#invNav'); if (!el) return;
        el.innerHTML = PAGES.filter(p => R(p[0]).view).map(p => `<a href="/Inventory/${p[1]}" class="${p[0] === PAGE ? 'active' : ''}"><i class="bi ${p[3]} me-1"></i>${esc(p[2])}</a>`).join('');
        const a = $('a.active', el); if (a) a.scrollIntoView({ block: 'nearest', inline: 'center' });
    }
    function showAlert() {
        const el = $('#invAlert'); if (!el || !M.ready) return;
        get(API + '/meta').then(m => {
            el.innerHTML = m.alerts > 0 && R('lowstock').view && PAGE !== 'lowstock'
                ? `<div class="inv-alert"><i class="bi bi-bell-fill"></i><span><b>${m.alerts}</b> item${m.alerts > 1 ? 's are' : ' is'} low or out of stock.</span><a href="/Inventory/LowStock" class="ms-auto">View →</a></div>` : '';
        }).catch(() => { });
    }

    /** Phone cards: keep each cell's content together (value + its small line) beside the label. */
    function wrapCells() {
        $$('.inv .inv-cards td:not(.inv-act):not([data-w])').forEach(td => {
            td.dataset.w = '1';
            if (td.closest('.inv-empty-row')) return;
            td.innerHTML = '<div class="cv">' + td.innerHTML + '</div>';
        });
    }
    new MutationObserver(wrapCells).observe(document.documentElement, { childList: true, subtree: true });

    async function boot() {
        try { await refreshMeta(); }
        catch (e) { const p = root(); if (p) p.innerHTML = `<div class="alert alert-danger">${esc(e.message)}</div>`; return; }
        nav();
        if (!M.ready) { const n = $('#invNoTable'); if (n) n.classList.remove('d-none'); return; }
        if (M.alerts > 0 && R('lowstock').view && PAGE !== 'lowstock')
            $('#invAlert').innerHTML = `<div class="inv-alert"><i class="bi bi-bell-fill"></i><span><b>${M.alerts}</b> item${M.alerts > 1 ? 's are' : ' is'} low or out of stock.</span><a href="/Inventory/LowStock" class="ms-auto">View →</a></div>`;
        if (pages[PAGE] && root()) {
            try { await pages[PAGE](); }
            catch (e) { root().innerHTML = `<div class="alert alert-danger">${esc(e.message)}</div>`; }
        }
    }
    if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', boot); else boot();
})();
