/* Congratulations: birthday / anniversary cards (Views/Congratulations/Index.cshtml). */
(function () {
    'use strict';

    var root = document.getElementById('cgRoot');
    if (!root) return;

    var API = '/api/congratulations';

    // Fixed designs. Positions are in the template's own pixels.
    var TEMPLATES = {
        Birthday: {
            src: '/images/congratulations/birthday-template.jpg',
            star: { cx: 630, cy: 304, h: 120 },
            name: { cy: 447, maxWidth: 920, size: 75 }
        },
        Anniversary: {
            src: '/images/congratulations/anniversary-template.jpg',
            star: { cx: 1015, cy: 491, h: 198 },
            name: { cy: 745, maxWidth: 1480, size: 121 }
        }
    };

    var NAME_COLOR = '#c7040a';
    var DATE_COLOR = '#fff200';
    var NAME_FONT = "'Mukta', 'Noto Sans Devanagari', 'Mangal', sans-serif";
    var DATE_FONT = "'Poppins', 'Arial Black', Arial, sans-serif";
    var MONTHS = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec'];

    var images = {};
    var occasion = 'Birthday';
    var photoWish = null;
    var photoFile = null;
    var pages = { contacts: 1, pending: 1, given: 1 };

    var $ = function (id) { return document.getElementById(id); };
    var esc = function (v) {
        return String(v == null ? '' : v).replace(/[&<>"']/g, function (c) {
            return { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c];
        });
    };

    // ------------------------------------------------------------------
    // API
    // ------------------------------------------------------------------
    function api(method, path, body) {
        var options = { method: method, credentials: 'same-origin', headers: { 'X-Requested-With': 'XMLHttpRequest' } };

        if (body instanceof FormData) options.body = body;
        else if (body !== undefined) {
            options.headers['Content-Type'] = 'application/json';
            options.body = JSON.stringify(body);
        }

        return fetch(API + path, options).then(function (r) {
            if (r.status === 401) { window.location.replace('/'); throw new Error('Session expired'); }
            return r.json().catch(function () { return {}; }).then(function (j) {
                if (!r.ok || j.success === false) throw new Error(j.message || 'Something went wrong. Please try again.');
                return j;
            });
        });
    }

    function toast(icon, text) {
        if (window.Swal) Swal.fire({ toast: true, position: 'top-end', icon: icon, title: text, showConfirmButton: false, timer: 3000 });
    }

    function showError(id, message) {
        $(id).textContent = message || '';
        $(id).hidden = !message;
    }

    // ------------------------------------------------------------------
    // Card drawing
    // ------------------------------------------------------------------
    function loadImage(src) {
        if (images[src]) return images[src];
        images[src] = new Promise(function (resolve, reject) {
            var img = new Image();
            img.onload = function () { resolve(img); };
            img.onerror = reject;
            img.src = src;
        });
        return images[src];
    }

    var fontsReady = (document.fonts && document.fonts.load)
        ? Promise.all([
            document.fonts.load("800 60px 'Mukta'", 'प्रिय डॉ. चेतना'),
            document.fonts.load("700 60px 'Poppins'", '27 Nov')
        ]).catch(function () { })
        : Promise.resolve();

    function nameOnCard() {
        var name = $('cgName').value.trim();
        if (!name) return '';
        if ($('cgPriya').checked && name.indexOf('प्रिय') !== 0) name = 'प्रिय ' + name;
        return name;
    }

    function dateParts() {
        var v = $('cgDate').value;   // yyyy-MM-dd
        if (!/^\d{4}-\d{2}-\d{2}$/.test(v)) return null;
        return { day: Number(v.slice(8, 10)), month: MONTHS[Number(v.slice(5, 7)) - 1] };
    }

    function draw() {
        var t = TEMPLATES[occasion];
        var canvas = $('cgCanvas');

        return Promise.all([loadImage(t.src), fontsReady]).then(function (res) {
            var img = res[0];
            canvas.width = img.naturalWidth;
            canvas.height = img.naturalHeight;

            var ctx = canvas.getContext('2d');
            ctx.drawImage(img, 0, 0);

            // Date inside the star
            var d = dateParts();
            if (d) {
                ctx.fillStyle = DATE_COLOR;
                ctx.textAlign = 'center';
                ctx.textBaseline = 'middle';
                ctx.font = '700 ' + Math.round(t.star.h * 0.5) + 'px ' + DATE_FONT;
                ctx.fillText(String(d.day), t.star.cx, t.star.cy - t.star.h * 0.07);
                ctx.font = '700 ' + Math.round(t.star.h * 0.245) + 'px ' + DATE_FONT;
                ctx.fillText(d.month, t.star.cx, t.star.cy + t.star.h * 0.225);
            }

            // Name line (shrinks to fit)
            var name = nameOnCard();
            if (name) {
                var size = t.name.size;
                ctx.font = '800 ' + size + 'px ' + NAME_FONT;
                while (ctx.measureText(name).width > t.name.maxWidth && size > 20) {
                    size -= 2;
                    ctx.font = '800 ' + size + 'px ' + NAME_FONT;
                }
                ctx.fillStyle = NAME_COLOR;
                ctx.textAlign = 'center';
                ctx.textBaseline = 'middle';
                ctx.fillText(name, canvas.width / 2, t.name.cy);
            }
        }).catch(function () {
            showError('cgFormError', 'The card design could not be loaded. Please refresh the page.');
        });
    }

    function validateCard() {
        if (!$('cgName').value.trim()) return 'Please enter the name.';
        if (!dateParts()) return 'Please choose the date.';
        return null;
    }

    // Download name, e.g. "प्रिय_सौरव शर्मा_Birthday_15_09_1993_CreateDate_30_11_2026.jpg":
    // प्रिय + name on the card, card type, date on the card, and the day the card is made.
    // Only characters a file name cannot hold are removed.
    function fileBase() {
        var name = $('cgName').value.trim().replace(/^प्रिय\s*/, '')
            .replace(/[\\/:*?"<>|\u0000-\u001f]/g, '').replace(/\s+/g, ' ').replace(/^[.\s]+|[.\s]+$/g, '');
        var two = function (n) { return String(n).padStart(2, '0'); };
        var v = $('cgDate').value;   // yyyy-MM-dd
        var cardDate = /^\d{4}-\d{2}-\d{2}$/.test(v) ? v.slice(8, 10) + '_' + v.slice(5, 7) + '_' + v.slice(0, 4) : '';
        var d = new Date();
        var made = two(d.getDate()) + '_' + two(d.getMonth() + 1) + '_' + d.getFullYear();
        return ['प्रिय', name, occasion, cardDate, 'CreateDate', made].filter(Boolean).join('_');
    }

    // Records the card (and the contact) on the server before downloading.
    function recordCard() {
        return api('POST', '/wishes', {
            contactId: Number($('cgContactId').value) || null,
            name: $('cgName').value.trim(),
            occasion: occasion,
            date: $('cgDate').value,
            mobile: $('cgMobile').value.trim(),
            saveContact: $('cgSave').checked,
            wishId: Number($('cgWishId').value) || null
        });
    }

    function saveBlob(blob, name) {
        var a = document.createElement('a');
        a.href = URL.createObjectURL(blob);
        a.download = name;
        document.body.appendChild(a);
        a.click();
        a.remove();
        setTimeout(function () { URL.revokeObjectURL(a.href); }, 3000);
    }

    function cardJpeg() {
        return draw().then(function () {
            return new Promise(function (resolve) { $('cgCanvas').toBlob(resolve, 'image/jpeg', 0.93); });
        });
    }

    function download(kind, button) {
        var problem = validateCard();
        showError('cgFormError', problem);
        if (problem) return;

        button.disabled = true;
        var saved = null;

        recordCard()
            .then(function (res) {
                if (res.contact) $('cgContactId').value = res.contact.id;
                saved = res.wish;
                return cardJpeg();
            })
            .then(function (blob) {
                if (kind === 'jpg') {
                    saveBlob(blob, fileBase() + '.jpg');
                    return;
                }
                var form = new FormData();
                form.append('image', blob, 'card.jpg');
                form.append('fileName', fileBase());
                return fetch(API + '/card-pdf', {
                    method: 'POST', credentials: 'same-origin',
                    headers: { 'X-Requested-With': 'XMLHttpRequest' }, body: form
                }).then(function (r) {
                    if (!r.ok) throw new Error('The PDF could not be made.');
                    return r.blob();
                }).then(function (pdf) { saveBlob(pdf, fileBase() + '.pdf'); });
            })
            .then(function () {
                toast('success', $('cgWishId').value ? 'Card updated and downloaded.' : 'Card downloaded.');
                // Downloading again (JPEG after PDF, or after a correction) updates this same card.
                if (saved) keepEditing(saved);
                refreshAll();
            })
            .catch(function (e) { showError('cgFormError', e.message); })
            .then(function () { button.disabled = false; });
    }

    function setOccasion(value) {
        occasion = value === 'Anniversary' ? 'Anniversary' : 'Birthday';
        root.querySelectorAll('.cg-toggle button').forEach(function (b) {
            b.classList.toggle('active', b.getAttribute('data-occasion') === occasion);
        });
        draw();
    }

    // Make a card in the list again (to correct a mistake): the same record is updated.
    function remake(wish) {
        fillMaker({ id: wish.contactId, name: wish.name, occasion: wish.occasion, mobile: '' }, wish.date);
        $('cgWishId').value = wish.id;
        $('cgRemakeWho').textContent = wish.name + ' · ' + wish.occasion + ' · ' + wish.dateLabel;
        $('cgRemake').hidden = false;
        $('cgName').focus({ preventScroll: true });
    }
    function keepEditing(wish) {
        $('cgWishId').value = wish.id;
        $('cgRemakeWho').textContent = wish.name + ' · ' + wish.occasion + ' · ' + wish.dateLabel;
        $('cgRemake').hidden = false;
    }
    function endRemake() {
        $('cgWishId').value = '';
        $('cgRemake').hidden = true;
    }

    function fillMaker(c, date) {
        endRemake();
        $('cgContactId').value = c.id || '';
        $('cgName').value = c.name || '';
        $('cgDate').value = date || c.nextDate || '';
        $('cgMobile').value = c.mobile || '';
        $('cgPriya').checked = (c.name || '').indexOf('प्रिय') !== 0;
        setOccasion(c.occasion);
        showError('cgFormError', '');
        $('cgMaker').scrollIntoView({ behavior: 'smooth', block: 'start' });
    }

    // ------------------------------------------------------------------
    // Summary and upcoming
    // ------------------------------------------------------------------
    function loadSummary() {
        api('GET', '/summary').then(function (s) {
            // Each chip opens the list it counts.
            var chip = function (go, cls, html, title) {
                return '<button type="button" class="cg-chip' + (cls ? ' ' + cls : '') + '" data-go="' + go + '" title="' + title + '">' + html + '</button>';
            };
            $('cgSummary').innerHTML =
                chip('range:1', 'is-hot', 'Today <b>' + s.today + '</b>', 'Show today\'s birthdays and anniversaries') +
                chip('range:7', '', 'Next 7 days <b>' + s.next7 + '</b>', 'Show the next 7 days') +
                chip('tab:contacts', '', 'Contacts <b>' + s.contacts + '</b> (' + s.birthdays + ' birthdays, ' + s.anniversaries + ' anniversaries)', 'Open the contact list') +
                chip('tab:given', '', 'Given <b>' + s.delivered + '</b>', 'Open cards given') +
                chip('tab:pending', '', 'Photo pending <b>' + s.pending + '</b>', 'Open cards with photo pending') +
                chip('prasad', s.prasadPending ? 'is-hot' : '', 'Prasad pending <b>' + (s.prasadPending || 0) + '</b>', 'Open cards with prasad pending');
        }).catch(function () { });
    }

    function statusBadge(wish) {
        if (!wish) return '<span class="cg-badge is-new">Card not made</span>';
        return wish.status === 'Delivered'
            ? '<span class="cg-badge is-given"><i class="bi bi-check2"></i> Given</span>'
            : '<span class="cg-badge is-made">Card made · photo pending</span>';
    }

    var upcomingItems = [];

    var upRange = { days: 7, from: '', to: '' };

    function setRange(days) {
        upRange = { days: days, from: '', to: '' };
        $('cgUpFrom').value = ''; $('cgUpTo').value = '';
        loadUpcoming();
    }

    function loadUpcoming() {
        var q = upRange.from ? 'from=' + upRange.from + '&to=' + (upRange.to || upRange.from) : 'days=' + upRange.days;
        root.querySelectorAll('.cg-range [data-range]').forEach(function (b) {
            b.classList.toggle('active', !upRange.from && Number(b.getAttribute('data-range')) === upRange.days);
        });
        $('cgUpTitle').textContent = upRange.from ? 'Dates' : upRange.days === 1 ? 'Today' : 'Next ' + upRange.days + ' days';

        api('GET', '/upcoming?' + q).then(function (res) {
            $('cgToday').textContent = upRange.from ? '· ' + res.rangeLabel : '· from ' + res.todayLabel;
            upcomingItems = res.items;

            $('cgUpcoming').innerHTML = res.items.length ? res.items.map(function (x, i) {
                var c = x.contact, w = x.wish, d = x.daysFromToday;
                var when = d === 0 ? '<span class="cg-badge is-today">Today</span>'
                    : d === 1 ? 'Tomorrow' : d === -1 ? 'Yesterday' : d < 0 ? (-d) + ' days ago' : 'In ' + d + ' days';

                return '<div class="cg-up' + (d === 0 ? ' is-today' : '') + '">' +
                    (w && w.photoUrl ? '<img class="cg-up-photo" src="' + esc(w.photoUrl) + '" alt="Photo when the card was given">' : '') +
                    '<div class="cg-up-top"><span class="cg-up-ico' + (c.occasion === 'Anniversary' ? ' is-anniv' : '') + '"><i class="bi ' +
                    (c.occasion === 'Anniversary' ? 'bi-heart-fill' : 'bi-cake2-fill') + '"></i></span>' +
                    '<div><button type="button" class="cg-up-name" data-up-photo="' + i + '" title="Add the photo when the card is given">' + esc(c.name) + '</button>' +
                    '<div class="cg-up-meta">' + esc(c.occasion) + ' · ' + esc(x.onLabel) + ' · ' + when + '</div></div></div>' +
                    '<div>' + statusBadge(w) + '</div>' +
                    '<div class="cg-up-actions">' +
                    '<button type="button" class="cg-btn is-sm is-primary" data-up-make="' + i + '"><i class="bi bi-magic"></i> Make card</button>' +
                    '<button type="button" class="cg-btn is-sm" data-up-photo="' + i + '"><i class="bi bi-camera"></i> ' + (w && w.photoUrl ? 'Change photo' : 'Add photo') + '</button>' +
                    '</div></div>';
            }).join('') : '<div class="cg-empty">No birthdays or anniversaries ' +
                (upRange.from ? 'on these dates.' : upRange.days === 1 ? 'today.' : 'in the next ' + upRange.days + ' days.') + '</div>';
        }).catch(function (e) {
            $('cgUpcoming').innerHTML = '<div class="cg-empty">' + esc(e.message) + '</div>';
        });
    }

    // ------------------------------------------------------------------
    // Contact list
    // ------------------------------------------------------------------
    var contactItems = [];

    function pager(el, data, key, reload) {
        var pagesCount = Math.max(1, Math.ceil(data.total / data.pageSize));
        el.innerHTML = '<span>' + data.total + ' record' + (data.total === 1 ? '' : 's') + ' · Page ' + data.page + ' of ' + pagesCount + '</span>' +
            '<div><button type="button" class="cg-btn is-sm" data-p="-1"' + (data.page <= 1 ? ' disabled' : '') + '>Previous</button>' +
            '<button type="button" class="cg-btn is-sm" data-p="1"' + (data.page >= pagesCount ? ' disabled' : '') + '>Next</button></div>';
        el.querySelectorAll('[data-p]').forEach(function (b) {
            b.addEventListener('click', function () { pages[key] += Number(b.getAttribute('data-p')); reload(); });
        });
    }

    function contactFilters() {
        return new URLSearchParams({
            search: $('cgSearch').value.trim(), occasion: $('cgFilterType').value,
            month: $('cgFilterMonth').value, from: $('cgFrom').value, to: $('cgTo').value
        });
    }

    function loadContacts() {
        var q = contactFilters();
        q.set('page', pages.contacts); q.set('pageSize', 25);

        api('GET', '/contacts?' + q).then(function (res) {
            contactItems = res.items;
            $('cgContacts').innerHTML = res.items.length ? res.items.map(function (c, i) {
                return '<tr>' +
                    '<td data-label="Name"><b>' + esc(c.name) + '</b>' + (c.notes ? '<div class="cg-up-meta">' + esc(c.notes) + '</div>' : '') + '</td>' +
                    '<td data-label="Occasion">' + esc(c.occasion) + '</td>' +
                    '<td data-label="Date">' + esc(c.dayMonth) + (c.year ? ' ' + c.year : '') + '</td>' +
                    '<td data-label="Next">' + esc(c.nextLabel) + (c.daysLeft === 0 ? ' <span class="cg-badge is-today">Today</span>' : ' <span class="cg-up-meta">(' + c.daysLeft + ' days)</span>') + '</td>' +
                    '<td data-label="Mobile">' + esc(c.mobile || '—') + '</td>' +
                    '<td data-label="Email / City"><div class="cg-contact-extra">' +
                        (c.email || c.city || c.pincode
                            ? esc(c.email || '') + (c.email && (c.city || c.pincode) ? '<br>' : '') + esc([c.city, c.pincode].filter(Boolean).join(' – '))
                            : '—') +
                        (c.address ? '<div title="' + esc(c.address) + '">' + esc(c.address.length > 40 ? c.address.slice(0, 40) + '…' : c.address) + '</div>' : '') +
                    '</div></td>' +
                    '<td class="is-actions"><div class="cg-row-actions">' +
                    '<button type="button" class="cg-btn is-sm is-primary" data-c-make="' + i + '"><i class="bi bi-magic"></i> Card</button>' +
                    '<button type="button" class="cg-btn is-sm" data-c-edit="' + i + '"><i class="bi bi-pencil"></i></button>' +
                    '<button type="button" class="cg-btn is-sm" data-c-del="' + i + '" aria-label="Remove"><i class="bi bi-trash"></i></button>' +
                    '</div></td></tr>';
            }).join('') : '<tr><td colspan="7" class="cg-empty">No contacts yet. Add one, or make a card – it is saved here automatically.</td></tr>';

            pager($('cgContactsPager'), res, 'contacts', loadContacts);
        }).catch(function (e) {
            $('cgContacts').innerHTML = '<tr><td colspan="7" class="cg-empty">' + esc(e.message) + '</td></tr>';
        });
    }

    function openContact(c) {
        showError('cgContactError', '');
        $('cgContactTitle').textContent = c ? 'Edit contact' : 'Add contact';
        $('cgCId').value = c ? c.id : '';
        $('cgCName').value = c ? c.name : '';
        $('cgCOccasion').value = c ? c.occasion : 'Birthday';
        $('cgCYearKnown').checked = !c || !!c.year;
        $('cgCDate').value = c ? (c.date || ('2000-' + String(c.month).padStart(2, '0') + '-' + String(c.day).padStart(2, '0'))) : '';
        $('cgCMobile').value = c && c.mobile ? c.mobile : '';
        $('cgCNotes').value = c && c.notes ? c.notes : '';
        $('cgCEmail').value = c && c.email ? c.email : '';
        $('cgCAddress').value = c && c.address ? c.address : '';
        $('cgCCity').value = c && c.city ? c.city : '';
        $('cgCPincode').value = c && c.pincode ? c.pincode : '';
        bootstrap.Modal.getOrCreateInstance($('cgContactModal')).show();
    }

    // ------------------------------------------------------------------
    // Cards made / given
    // ------------------------------------------------------------------
    var wishItems = { pending: [], given: [] };

    function wishFilters(kind) {
        var q = new URLSearchParams({ status: kind === 'given' ? 'Delivered' : 'Generated' });
        root.querySelectorAll('[data-wish-filters="' + kind + '"] [data-f]').forEach(function (el) {
            if (el.value.trim()) q.set(el.getAttribute('data-f'), el.value.trim());
        });
        return q;
    }

    function exportFile(path, q) {
        var a = document.createElement('a');
        a.href = API + path + '?' + q.toString();
        document.body.appendChild(a); a.click(); a.remove();
        toast('success', 'Excel download started.');
    }

    function openTab(tab) {
        var b = root.querySelector('.cg-tabs button[data-tab="' + tab + '"]');
        if (b) b.click();
        root.querySelector('.cg-tabs').scrollIntoView({ behavior: 'smooth', block: 'start' });
    }

    function loadWishes(kind) {
        var q = wishFilters(kind);
        q.set('page', pages[kind]); q.set('pageSize', 12);
        var box = kind === 'given' ? $('cgGiven') : $('cgPending');

        api('GET', '/wishes?' + q).then(function (res) {
            wishItems[kind] = res.items;
            box.innerHTML = res.items.length ? res.items.map(function (w, i) {
                return '<div class="cg-given">' +
                    (w.photoUrl ? '<img src="' + esc(w.photoUrl) + '" alt="Photo when the card was given" loading="lazy">'
                        : '<div class="cg-given-noimg"><i class="bi bi-camera"></i></div>') +
                    '<div class="cg-given-body"><b>' + esc(w.name) + '</b>' +
                    '<span>' + esc(w.occasion) + ' · ' + esc(w.dateLabel) + '</span>' +
                    '<span>' + (w.deliveredAt ? 'Given ' + esc(w.deliveredAt) : 'Card made ' + esc(w.generatedAt)) + '</span>' +
                    '<span class="cg-prasad' + (w.prasadDate ? ' is-done' : '') + '"><i class="bi bi-gift"></i> ' +
                    (w.prasadDate ? 'Prasad given ' + esc(w.prasadLabel) : 'Prasad: pending') + '</span>' +
                    '<div class="cg-given-actions">' +
                    '<button type="button" class="cg-btn is-sm' + (w.photoUrl ? '' : ' is-primary') + '" data-w-photo="' + kind + ':' + i + '"><i class="bi bi-camera"></i> ' +
                    (w.photoUrl ? 'Change photo' : 'Add photo') + '</button>' +
                    '<button type="button" class="cg-btn is-sm' + (w.photoUrl && !w.prasadDate ? ' is-primary' : '') + '" data-w-prasad="' + kind + ':' + i + '"><i class="bi bi-calendar-check"></i> ' +
                    (w.prasadDate ? 'Change prasad date' : 'Add prasad date') + '</button>' +
                    '<button type="button" class="cg-btn is-sm" data-w-remake="' + kind + ':' + i + '" title="Make this card again"><i class="bi bi-arrow-repeat"></i> Regenerate</button>' +
                    '<button type="button" class="cg-btn is-sm is-danger" data-w-delete="' + kind + ':' + i + '" title="Delete this card"><i class="bi bi-trash"></i> Delete</button>' +
                    '</div></div></div>';
            }).join('') : '<div class="cg-empty">' + (kind === 'given' ? 'No cards given yet.' : 'Every card made has a photo.') + '</div>';

            pager(kind === 'given' ? $('cgGivenPager') : $('cgPendingPager'), res, kind, function () { loadWishes(kind); });
        }).catch(function (e) { box.innerHTML = '<div class="cg-empty">' + esc(e.message) + '</div>'; });
    }

    // ------------------------------------------------------------------
    // Photo when the card is given
    // ------------------------------------------------------------------
    function openPhoto(wish) {
        photoWish = wish;
        photoFile = null;
        showError('cgPhotoError', '');
        $('cgPhotoWho').textContent = wish.name + ' · ' + wish.occasion + ' · ' + wish.dateLabel;
        $('cgPhotoPreview').innerHTML = wish.photoUrl
            ? '<img src="' + esc(wish.photoUrl) + '" alt="Current photo">'
            : '<i class="bi bi-image"></i><span>No photo yet</span>';
        $('cgPhotoSave').disabled = true;
        $('cgPhotoCamera').value = '';
        $('cgPhotoGallery').value = '';
        bootstrap.Modal.getOrCreateInstance($('cgPhotoModal')).show();
    }

    // From the upcoming list: make sure there is a card record first.
    function openPhotoForUpcoming(item) {
        if (item.wish) { openPhoto(item.wish); return; }

        api('POST', '/wishes', {
            contactId: item.contact.id, name: item.contact.name, occasion: item.contact.occasion,
            date: item.on || item.contact.nextDate, mobile: item.contact.mobile, saveContact: true
        }).then(function (res) {
            item.wish = res.wish;
            openPhoto(res.wish);
        }).catch(function (e) { toast('error', e.message); });
    }

    function choosePhoto(input) {
        var file = input.files && input.files[0];
        if (!file) return;
        if (file.size > 12 * 1024 * 1024) { showError('cgPhotoError', 'The photo must be 12 MB or smaller.'); return; }
        photoFile = file;
        showError('cgPhotoError', '');
        $('cgPhotoPreview').innerHTML = '<img src="' + URL.createObjectURL(file) + '" alt="Selected photo">';
        $('cgPhotoSave').disabled = false;
    }

    function refreshAll() {
        loadSummary();
        loadUpcoming();
        loadContacts();
        loadWishes('pending');
        loadWishes('given');
    }


    // ------------------------------------------------------------------
    // Type in English, write in Hindi
    // ------------------------------------------------------------------
    var hindiKnown = {};          // word → Hindi from the server (Google Input Tools)
    var hindiServerOff = false;   // the server could not convert: use the built-in converter only

    function hindiPreferred() {
        try { return localStorage.getItem('cg-hindi') !== 'off'; } catch (e) { return true; }
    }

    function hindiRemember(on) {
        try { localStorage.setItem('cg-hindi', on ? 'on' : 'off'); } catch (e) { }
    }

    function englishWords(text) {
        var seen = {}, list = [];
        (text.match(/[A-Za-z]+/g) || []).forEach(function (w) {
            var k = w.toLowerCase();
            if (!seen[k] && !hindiKnown.hasOwnProperty(k) && !HindiTranslit.isListed(k)) { seen[k] = true; list.push(k); }
        });
        return list;
    }

    function askServer(words) {
        if (!words.length || hindiServerOff || !window.fetch) return Promise.resolve();
        return api('GET', '/transliterate?text=' + encodeURIComponent(words.join(' '))).then(function (res) {
            if (res.online === false) { hindiServerOff = true; return; }
            words.forEach(function (w) {
                var hi = res.words ? res.words[w] : null;
                hindiKnown[w] = hi || '';   // '' = not known: the built-in converter is used
            });
        }).catch(function () { hindiServerOff = true; });
    }

    /** Converts the finished English words in an input; the word being typed is left alone. */
    function hindiInput(input, checkbox, onChange) {
        var running = null;

        function convert(all) {
            if (!checkbox.checked) return Promise.resolve();
            if (running) return running.then(function () { return convert(all); });
            var value = input.value;
            var cut = all ? value.length : Math.max(value.lastIndexOf(' '), value.lastIndexOf('.')) + 1;
            var done = value.slice(0, cut);
            if (!/[A-Za-z]/.test(done)) return Promise.resolve();

            running = askServer(englishWords(done)).then(function () {
                running = null;
                var now = input.value;
                if (now.slice(0, done.length) !== done) return;   // changed meanwhile: next key or blur will convert
                var start = input.selectionStart, fromEnd = now.length - (start == null ? now.length : start);
                var converted = HindiTranslit.text(done, hindiKnown);
                input.value = converted + now.slice(done.length);
                var pos = Math.max(0, input.value.length - fromEnd);
                if (document.activeElement === input) try { input.setSelectionRange(pos, pos); } catch (e) { }
                if (onChange) onChange();
            });
            return running;
        }

        input.addEventListener('keyup', function (e) {
            if (e.key === ' ' || e.key === 'Enter' || e.key === '.' || e.key === 'Spacebar') convert(false);
        });
        input.addEventListener('input', function (e) {
            // Mobile keyboards often send no useful key code: react to the typed space.
            if (e.data === ' ' || e.data === '.') convert(false);
        });
        input.addEventListener('blur', function () { convert(true); });
        checkbox.addEventListener('change', function () {
            hindiRemember(checkbox.checked);
            $('cgHindi').checked = $('cgCHindi').checked = checkbox.checked;
            if (checkbox.checked) convert(true);
        });
        return convert;
    }

    $('cgHindi').checked = $('cgCHindi').checked = hindiPreferred();
    var convertCardName = hindiInput($('cgName'), $('cgHindi'), draw);
    var convertContactName = hindiInput($('cgCName'), $('cgCHindi'));

    // ------------------------------------------------------------------
    // Wiring
    // ------------------------------------------------------------------
    root.querySelectorAll('.cg-toggle button').forEach(function (b) {
        b.addEventListener('click', function () { setOccasion(b.getAttribute('data-occasion')); });
    });
    ['cgName', 'cgDate'].forEach(function (id) { $(id).addEventListener('input', draw); });
    $('cgPriya').addEventListener('change', draw);
    // Any English still in the name is converted before the card is saved.
    $('cgDownloadJpg').addEventListener('click', function () { var b = this; convertCardName(true).then(function () { download('jpg', b); }); });
    $('cgDownloadPdf').addEventListener('click', function () { var b = this; convertCardName(true).then(function () { download('pdf', b); }); });
    $('cgRemakeCancel').addEventListener('click', function () { $('cgClear').click(); });
    $('cgClear').addEventListener('click', function () {
        endRemake();
        $('cgForm').reset();
        $('cgHindi').checked = hindiPreferred();
        $('cgContactId').value = '';
        showError('cgFormError', '');
        draw();
    });
    // Editing the name keeps the link to the contact / card: the correction updates them
    // instead of adding a second entry. "New card" (or Clear) starts a separate one.

    $('cgUpcoming').addEventListener('click', function (e) {
        var make = e.target.closest('[data-up-make]');
        var photo = e.target.closest('[data-up-photo]');
        if (make) { var it = upcomingItems[Number(make.getAttribute('data-up-make'))]; fillMaker(it.contact, it.on); }
        else if (photo) openPhotoForUpcoming(upcomingItems[Number(photo.getAttribute('data-up-photo'))]);
    });

    root.querySelectorAll('.cg-tabs button').forEach(function (b) {
        b.addEventListener('click', function () {
            var tab = b.getAttribute('data-tab');
            root.querySelectorAll('.cg-tabs button').forEach(function (x) { x.classList.toggle('active', x === b); });
            root.querySelectorAll('.cg-tab').forEach(function (p) { p.classList.toggle('active', p.getAttribute('data-tab-panel') === tab); });
        });
    });

    var searchTimer;
    $('cgSearch').addEventListener('input', function () { clearTimeout(searchTimer); searchTimer = setTimeout(function () { pages.contacts = 1; loadContacts(); }, 300); });
    $('cgFilterType').addEventListener('change', function () { pages.contacts = 1; loadContacts(); });
    $('cgFilterMonth').addEventListener('change', function () { pages.contacts = 1; loadContacts(); });
    ['cgFrom', 'cgTo'].forEach(function (id) { $(id).addEventListener('change', function () { pages.contacts = 1; loadContacts(); }); });
    $('cgFilterReset').addEventListener('click', function () {
        ['cgSearch', 'cgFilterType', 'cgFilterMonth', 'cgFrom', 'cgTo'].forEach(function (id) { $(id).value = ''; });
        pages.contacts = 1; loadContacts();
    });
    $('cgExportContacts').addEventListener('click', function () { exportFile('/contacts/export', contactFilters()); });

    root.querySelectorAll('[data-wish-filters]').forEach(function (box) {
        var kind = box.getAttribute('data-wish-filters');
        var reload = function () { pages[kind] = 1; loadWishes(kind); };
        box.querySelectorAll('[data-f]').forEach(function (el) {
            el.addEventListener(el.type === 'search' ? 'input' : 'change', function () {
                clearTimeout(searchTimer); searchTimer = setTimeout(reload, el.type === 'search' ? 300 : 0);
            });
        });
        box.querySelector('[data-f-reset]').addEventListener('click', function () {
            box.querySelectorAll('[data-f]').forEach(function (el) { el.value = ''; });
            reload();
        });
        box.querySelector('[data-f-export]').addEventListener('click', function () { exportFile('/wishes/export', wishFilters(kind)); });
    });

    // Upcoming: Today / 2 / 7 / 15 / 30 days, or a date range.
    root.querySelectorAll('.cg-range [data-range]').forEach(function (b) {
        b.addEventListener('click', function () { setRange(Number(b.getAttribute('data-range'))); });
    });
    $('cgUpGo').addEventListener('click', function () {
        var f = $('cgUpFrom').value, t = $('cgUpTo').value;
        if (!f && !t) { toast('info', 'Choose a date first.'); return; }
        upRange = { days: 7, from: f || t, to: t || f };
        loadUpcoming();
    });

    // Summary chips open the list they count.
    $('cgSummary').addEventListener('click', function (e) {
        var b = e.target.closest('[data-go]');
        if (!b) return;
        var go = b.getAttribute('data-go');
        if (go.indexOf('range:') === 0) {
            setRange(Number(go.slice(6)));
            $('cgUpcomingPanel').scrollIntoView({ behavior: 'smooth', block: 'start' });
        } else if (go === 'prasad') {
            var box = root.querySelector('[data-wish-filters="given"]');
            box.querySelectorAll('[data-f]').forEach(function (el) { el.value = ''; });
            box.querySelector('[data-f="prasad"]').value = 'pending';
            pages.given = 1; loadWishes('given');
            openTab('given');
        } else openTab(go.slice(4));
    });
    $('cgAddContact').addEventListener('click', function () { openContact(null); });

    $('cgContacts').addEventListener('click', function (e) {
        var b = e.target.closest('button');
        if (!b) return;
        if (b.hasAttribute('data-c-make')) fillMaker(contactItems[Number(b.getAttribute('data-c-make'))]);
        if (b.hasAttribute('data-c-edit')) openContact(contactItems[Number(b.getAttribute('data-c-edit'))]);
        if (b.hasAttribute('data-c-del')) {
            var c = contactItems[Number(b.getAttribute('data-c-del'))];
            var go = function () {
                api('DELETE', '/contacts/' + c.id).then(function (res) { toast('success', res.message); refreshAll(); })
                    .catch(function (err) { toast('error', err.message); });
            };
            if (window.Swal) Swal.fire({ icon: 'warning', title: 'Remove ' + c.name + '?', text: 'Cards already given stay in the history.', showCancelButton: true, confirmButtonText: 'Remove', confirmButtonColor: '#c7040a' })
                .then(function (r) { if (r.isConfirmed) go(); });
            else if (window.confirm('Remove ' + c.name + '?')) go();
        }
    });

    $('cgContactForm').addEventListener('submit', function (e) {
        e.preventDefault();
        convertContactName(true).then(saveContact);
    });

    function saveContact() {
        var known = $('cgCYearKnown').checked;
        var date = $('cgCDate').value;
        if (date && !known) date = '2000' + date.slice(4);

        var button = $('cgContactSave');
        button.disabled = true;

        api('POST', '/contacts', {
            id: Number($('cgCId').value) || 0, name: $('cgCName').value, occasion: $('cgCOccasion').value,
            date: date, yearKnown: known, mobile: $('cgCMobile').value, notes: $('cgCNotes').value,
            email: $('cgCEmail').value, address: $('cgCAddress').value, city: $('cgCCity').value, pincode: $('cgCPincode').value
        }).then(function (res) {
            bootstrap.Modal.getOrCreateInstance($('cgContactModal')).hide();
            toast('success', res.message);
            refreshAll();
        }).catch(function (err) { showError('cgContactError', err.message); })
          .then(function () { button.disabled = false; });
    }

    function deleteWish(w) {
        var go = function () {
            api('DELETE', '/wishes/' + w.id).then(function (res) {
                if (String(w.id) === $('cgWishId').value) endRemake();
                toast('success', res.message);
                refreshAll();
            }).catch(function (err) { toast('error', err.message); });
        };
        var text = 'This card' + (w.photoUrl ? ', its photo' : '') + (w.prasadDate ? ' and the prasad date' : '') +
            ' will be removed. ' + w.name + ' stays in the contact list.';
        if (window.Swal) Swal.fire({ icon: 'warning', title: 'Delete this card?', text: text, showCancelButton: true, confirmButtonText: 'Delete', confirmButtonColor: '#c7040a' })
            .then(function (r) { if (r.isConfirmed) go(); });
        else if (window.confirm('Delete this card? ' + text)) go();
    }

    root.addEventListener('click', function (e) {
        var r = e.target.closest('[data-w-remake]'), d = e.target.closest('[data-w-delete]');
        if (r) { var rp = r.getAttribute('data-w-remake').split(':'); remake(wishItems[rp[0]][Number(rp[1])]); return; }
        if (d) { var dp = d.getAttribute('data-w-delete').split(':'); deleteWish(wishItems[dp[0]][Number(dp[1])]); return; }
        var b = e.target.closest('[data-w-photo]');
        if (!b) return;
        var parts = b.getAttribute('data-w-photo').split(':');
        openPhoto(wishItems[parts[0]][Number(parts[1])]);
    });

    $('cgPhotoCamera').addEventListener('change', function () { choosePhoto(this); });
    $('cgPhotoGallery').addEventListener('change', function () { choosePhoto(this); });

    $('cgPhotoSave').addEventListener('click', function () {
        if (!photoWish || !photoFile) return;
        var button = this;
        button.disabled = true;

        var form = new FormData();
        form.append('photo', photoFile, photoFile.name || 'photo.jpg');

        api('POST', '/wishes/' + photoWish.id + '/photo', form).then(function (res) {
            bootstrap.Modal.getOrCreateInstance($('cgPhotoModal')).hide();
            toast('success', res.message);
            refreshAll();
        }).catch(function (err) {
            showError('cgPhotoError', err.message);
            button.disabled = false;
        });
    });


    // ------------------------------------------------------------------
    // Prasad given after the card
    // ------------------------------------------------------------------
    var prasadWish = null;
    function isoDay(daysAgo) {
        var d = new Date(); d.setDate(d.getDate() - (daysAgo || 0));
        return d.getFullYear() + '-' + String(d.getMonth() + 1).padStart(2, '0') + '-' + String(d.getDate()).padStart(2, '0');
    }
    function openPrasad(wish) {
        prasadWish = wish;
        showError('cgPrasadError', '');
        $('cgPrasadWho').textContent = wish.name + ' · ' + wish.occasion + ' · ' + wish.dateLabel;
        $('cgPrasadDate').max = isoDay(0);
        $('cgPrasadDate').value = wish.prasadDate || isoDay(0);
        $('cgPrasadClear').hidden = !wish.prasadDate;
        bootstrap.Modal.getOrCreateInstance($('cgPrasadModal')).show();
    }
    function savePrasad(date, button) {
        if (!prasadWish) return;
        button.disabled = true;
        api('POST', '/wishes/' + prasadWish.id + '/prasad', { date: date }).then(function (res) {
            bootstrap.Modal.getOrCreateInstance($('cgPrasadModal')).hide();
            toast('success', res.message);
            refreshAll();
        }).catch(function (err) { showError('cgPrasadError', err.message); })
          .then(function () { button.disabled = false; });
    }
    document.addEventListener('click', function (e) {
        var b = e.target.closest('[data-w-prasad]');
        if (b) { var parts = b.getAttribute('data-w-prasad').split(':'); openPrasad(wishItems[parts[0]][Number(parts[1])]); return; }
        var q = e.target.closest('[data-prasad-days]');
        if (q) $('cgPrasadDate').value = isoDay(Number(q.getAttribute('data-prasad-days')));
    });
    $('cgPrasadSave').addEventListener('click', function () {
        if (!$('cgPrasadDate').value) { showError('cgPrasadError', 'Please choose the date.'); return; }
        savePrasad($('cgPrasadDate').value, this);
    });
    $('cgPrasadClear').addEventListener('click', function () { savePrasad('', this); });

    // ------------------------------------------------------------------
    // Excel upload
    // ------------------------------------------------------------------
    $('cgImport').addEventListener('click', function () {
        $('cgImportFile').value = '';
        $('cgImportUpload').disabled = true;
        showError('cgImportError', '');
        $('cgImportResult').hidden = true;
        bootstrap.Modal.getOrCreateInstance($('cgImportModal')).show();
    });

    $('cgImportFile').addEventListener('change', function () {
        showError('cgImportError', '');
        $('cgImportResult').hidden = true;
        var f = this.files && this.files[0];
        if (f && !/\.xlsx$/i.test(f.name)) {
            showError('cgImportError', 'Please choose an .xlsx file (Excel Workbook).');
            $('cgImportUpload').disabled = true;
            return;
        }
        $('cgImportUpload').disabled = !f;
    });

    $('cgImportUpload').addEventListener('click', function () {
        var f = $('cgImportFile').files[0];
        if (!f) return;
        var button = this;
        button.disabled = true;
        button.innerHTML = '<span class="spinner-border spinner-border-sm"></span> Uploading…';
        showError('cgImportError', '');

        var form = new FormData();
        form.append('file', f, f.name);

        api('POST', '/contacts/import', form).then(function (res) {
            var html = '<div class="is-ok"><i class="bi bi-check2-circle"></i> ' + res.added + ' added · ' + res.updated + ' already in the list (details updated)</div>';
            if (res.failed) {
                html += '<div>' + res.failed + ' row(s) not added:</div><ul>' + res.errors.map(function (x) {
                    return '<li>Row ' + x.row + (x.name ? ' (' + esc(x.name) + ')' : '') + ': ' + esc(x.message) + '</li>';
                }).join('') + '</ul>';
            }
            $('cgImportResult').innerHTML = html;
            $('cgImportResult').hidden = false;
            $('cgImportFile').value = '';
            refreshAll();
        }).catch(function (err) {
            showError('cgImportError', err.message);
            button.disabled = false;
        }).then(function () {
            button.innerHTML = '<i class="bi bi-upload"></i> Upload';
        });
    });

    draw();
    refreshAll();
})();
