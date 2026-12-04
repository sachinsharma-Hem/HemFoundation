/* Teacher MCQ tests – teacher page (Views/TeacherMcq/Teacher.cshtml) */
(function () {
    'use strict';
    var root = document.getElementById('tmTeacher');
    if (!root || !document.getElementById('tmListView')) return;

    var API = '/api/teacher-mcq/teacher';
    var $ = function (id) { return document.getElementById(id); };
    var state = {
        ctx: null, tests: [], points: [], sets: [], setId: null, bankQs: [],
        picked: [],        // [{ key, source:'bank'|'custom', id?, text, options:[{text,isCorrect}], marks, explanation }]
        students: [], chosen: {}, dialogId: null, dialogData: null, maxQ: 100
    };

    // ------------------------------------------------------------ helpers
    function esc(v) { return String(v == null ? '' : v).replace(/[&<>"']/g, function (c) { return { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]; }); }
    function api(method, path, body) {
        var opt = { method: method, credentials: 'same-origin', headers: { 'X-Requested-With': 'XMLHttpRequest' } };
        if (body !== undefined) { opt.headers['Content-Type'] = 'application/json'; opt.body = JSON.stringify(body); }
        return fetch(API + path, opt).then(function (r) {
            if (r.status === 401) { window.location.href = '/'; throw new Error('Session expired'); }
            return r.json().catch(function () { return {}; }).then(function (j) {
                if (!r.ok || j.success === false) throw new Error(j.message || 'Something went wrong. Please try again.');
                return j;
            });
        });
    }
    function toast(icon, text) {
        if (window.Swal) Swal.fire({ toast: true, position: 'top-end', icon: icon, title: text, showConfirmButton: false, timer: 3500 });
        else alert(text);
    }
    function confirmBox(title, text, ok) {
        if (window.Swal) return Swal.fire({ title: title, text: text, icon: 'question', showCancelButton: true, confirmButtonText: ok, confirmButtonColor: '#0F766E' }).then(function (r) { return r.isConfirmed; });
        return Promise.resolve(window.confirm(title + '\n' + text));
    }
    function date(d) { var t = d ? new Date(d) : null; return t && !isNaN(t) ? t.toLocaleDateString('en-IN', { day: 'numeric', month: 'short', year: 'numeric' }) : ''; }
    function dateTime(d) { var t = d ? new Date(d) : null; return t && !isNaN(t) ? t.toLocaleString('en-IN', { day: 'numeric', month: 'short', hour: 'numeric', minute: '2-digit' }) : ''; }
    function cls(std, div) { return 'Std ' + std + (div ? ' · Div ' + div : ''); }
    function letter(i) { return String.fromCharCode(65 + i); }
    function pct(a, b) { return b > 0 ? Math.round(a * 100 / b) : 0; }
    function debounce(fn, ms) { var t; return function () { var a = arguments; clearTimeout(t); t = setTimeout(function () { fn.apply(null, a); }, ms); }; }
    function csv(name, rows) {
        var text = rows.map(function (r) { return r.map(function (c) { c = String(c == null ? '' : c); return /[",\n]/.test(c) ? '"' + c.replace(/"/g, '""') + '"' : c; }).join(','); }).join('\r\n');
        var a = document.createElement('a');
        a.href = URL.createObjectURL(new Blob(['﻿' + text], { type: 'text/csv;charset=utf-8' }));
        a.download = name.replace(/[^\w\- ]+/g, '').trim().replace(/\s+/g, '_') + '.csv';
        document.body.appendChild(a); a.click(); setTimeout(function () { URL.revokeObjectURL(a.href); a.remove(); }, 500);
    }

    // ------------------------------------------------------------ list
    function loadList() {
        return api('GET', '/assignments').then(function (j) {
            state.tests = j.assignments || [];
            var s = j.summary || {};
            $('kTests').textContent = s.tests || 0;
            $('kActive').textContent = s.active || 0;
            $('kSubs').textContent = s.submissions || 0;
            $('kPoints').textContent = s.points || 0;
            $('kStudents').textContent = s.students || 0;
            $('nTests').textContent = state.tests.length;
            renderList();
        }).catch(function (e) {
            $('tmList').innerHTML = '<div class="tm-setup"><i class="bi bi-exclamation-triangle"></i><div><b>Could not load your tests</b><span>' + esc(e.message) + '</span></div></div>';
        });
    }

    function renderList() {
        $('tmEmpty').hidden = state.tests.length > 0;
        $('tmList').hidden = state.tests.length === 0;
        $('tmList').innerHTML = state.tests.map(function (a) {
            var done = pct(a.submittedCount, a.assignedCount);
            var overdue = a.dueDate && new Date(a.dueDate) < new Date();
            var chip = !a.isActive ? '<span class="tm-chip is-grey"><i class="bi bi-lock"></i> Closed</span>'
                : overdue ? '<span class="tm-chip is-warn"><i class="bi bi-hourglass-bottom"></i> Last date over</span>'
                : '<span class="tm-chip is-ok"><i class="bi bi-broadcast"></i> Open</span>';
            var who = a.targetMode === 'selected' ? a.assignedCount + ' selected students' : 'Whole class';
            return '<article class="tm-test' + (a.isActive ? '' : ' is-off') + '">' +
                '<div class="tm-test-top"><h5>' + esc(a.title) + '</h5>' + chip + '</div>' +
                '<div class="tm-meta">' +
                    '<span><i class="bi bi-mortarboard"></i> ' + esc(cls(a.standard, a.division)) + '</span>' +
                    '<span><i class="bi bi-people"></i> ' + esc(who) + '</span>' +
                    '<span><i class="bi bi-list-ol"></i> ' + a.questionCount + ' questions · ' + a.totalMarks + ' marks</span>' +
                    (a.dueDate ? '<span><i class="bi bi-calendar-event"></i> Last date ' + esc(date(a.dueDate)) + '</span>' : '') +
                '</div>' +
                '<div class="tm-progress"><div class="tm-progress-row"><span>Submitted <b>' + a.submittedCount + '</b> of ' + a.assignedCount + '</span>' +
                    '<span>' + (a.avgScore != null ? 'Average <b>' + a.avgScore + '</b> / ' + a.totalMarks : 'No submissions yet') + '</span></div>' +
                    '<div class="tm-bar"><i style="width:' + done + '%"></i></div></div>' +
                '<div class="tm-test-actions">' +
                    '<button type="button" class="tm-btn sm" data-open="' + a.id + '"><i class="bi bi-bar-chart"></i> Results</button>' +
                '</div>' +
            '</article>';
        }).join('');
    }

    function loadPoints() {
        return api('GET', '/points').then(function (j) { state.points = j.students || []; renderPoints(); })
            .catch(function (e) { $('tmPoints').innerHTML = '<tr><td colspan="6" class="tm-err">' + esc(e.message) + '</td></tr>'; });
    }
    function renderPoints() {
        var q = ($('tmPointsSearch').value || '').trim().toLowerCase();
        var rows = state.points.filter(function (p) { return !q || (p.name + ' ' + (p.rollNo || '')).toLowerCase().indexOf(q) >= 0; });
        if (!rows.length) { $('tmPoints').innerHTML = '<tr><td colspan="6" class="text-center tm-sub py-4">' + (state.points.length ? 'No student matches.' : 'No points yet. Points appear when students submit your tests.') + '</td></tr>'; return; }
        $('tmPoints').innerHTML = rows.map(function (p) {
            var rank = state.points.indexOf(p) + 1;
            return '<tr><td><span class="tm-rank' + (rank <= 3 ? ' r' + rank : '') + '">' + rank + '</span></td>' +
                '<td><b>' + esc(p.name) + '</b>' + (p.rollNo ? '<div class="tm-sub">Roll ' + esc(p.rollNo) + '</div>' : '') + '</td>' +
                '<td>' + esc(p.standard ? cls(p.standard, p.division) : '') + '</td>' +
                '<td class="num">' + p.tests + '</td>' +
                '<td class="num"><b>' + p.points + '</b> / ' + p.maxPoints + '</td>' +
                '<td class="num">' + pct(p.points, p.maxPoints) + '%</td></tr>';
        }).join('');
    }

    root.querySelectorAll('[data-tab]').forEach(function (b) {
        b.addEventListener('click', function () {
            root.querySelectorAll('[data-tab]').forEach(function (x) { x.classList.toggle('active', x === b); });
            $('tabTests').hidden = b.dataset.tab !== 'tests';
            $('tabPoints').hidden = b.dataset.tab !== 'points';
            if (b.dataset.tab === 'points') loadPoints();
        });
    });
    $('tmPointsSearch').addEventListener('input', renderPoints);
    $('tmPointsCsv').addEventListener('click', function () {
        csv('Teacher_MCQ_points', [['Rank', 'Student', 'Roll no', 'Standard', 'Division', 'Tests', 'Points', 'Max points', 'Score %']].concat(
            state.points.map(function (p, i) { return [i + 1, p.name, p.rollNo, p.standard, p.division, p.tests, p.points, p.maxPoints, pct(p.points, p.maxPoints)]; })));
    });

    // ------------------------------------------------------------ results dialog
    var dlg = $('tmDialog');
    $('tmList').addEventListener('click', function (e) {
        var b = e.target.closest('[data-open]');
        if (b) openTest(+b.dataset.open);
    });
    $('dClose').addEventListener('click', function () { dlg.close(); });
    dlg.addEventListener('click', function (e) { if (e.target === dlg) dlg.close(); });

    function openTest(id) {
        state.dialogId = id;
        $('dTitle').textContent = 'Loading…'; $('dMeta').innerHTML = ''; $('dKpis').innerHTML = '';
        $('dRes').innerHTML = '<div class="tm-skel"></div>'; $('dQs').innerHTML = '';
        setDTab('res');
        if (!dlg.open) dlg.showModal();
        api('GET', '/assignments/' + id).then(function (j) { state.dialogData = j; renderDialog(); })
            .catch(function (e) { $('dTitle').textContent = 'Could not open the test'; $('dRes').innerHTML = '<p class="tm-err">' + esc(e.message) + '</p>'; });
    }

    function renderDialog() {
        var j = state.dialogData, a = j.assignment, res = j.results || [];
        var done = res.filter(function (r) { return r.submittedDate; });
        var avg = done.length ? (done.reduce(function (s, r) { return s + r.score; }, 0) / done.length) : 0;
        var top = done.length ? Math.max.apply(null, done.map(function (r) { return r.score; })) : 0;
        $('dTitle').textContent = a.title;
        $('dMeta').innerHTML =
            '<span><i class="bi bi-mortarboard"></i> ' + esc(cls(a.standard, a.division)) + '</span>' +
            '<span><i class="bi bi-people"></i> ' + (a.targetMode === 'selected' ? 'Selected students' : 'Whole class') + '</span>' +
            '<span><i class="bi bi-calendar-plus"></i> Created ' + esc(date(a.createdDate)) + '</span>' +
            (a.dueDate ? '<span><i class="bi bi-calendar-event"></i> Last date ' + esc(date(a.dueDate)) + '</span>' : '') +
            (a.isActive ? '<span class="tm-chip is-ok">Open</span>' : '<span class="tm-chip is-grey">Closed</span>');
        $('dKpis').innerHTML =
            '<div class="tm-kpi"><span class="ic"><i class="bi bi-people"></i></span><div><small>Submitted</small><b>' + done.length + ' <em>/ ' + res.length + '</em></b></div></div>' +
            '<div class="tm-kpi"><span class="ic is-amber"><i class="bi bi-hourglass-split"></i></span><div><small>Not yet</small><b>' + (res.length - done.length) + '</b></div></div>' +
            '<div class="tm-kpi"><span class="ic is-blue"><i class="bi bi-graph-up"></i></span><div><small>Average</small><b>' + (Math.round(avg * 10) / 10) + ' <em>/ ' + a.totalMarks + '</em></b></div></div>' +
            '<div class="tm-kpi"><span class="ic is-pink"><i class="bi bi-trophy"></i></span><div><small>Top score</small><b>' + top + ' <em>/ ' + a.totalMarks + '</em></b></div></div>';

        $('dRes').innerHTML = res.length ? '<div class="tm-table-wrap"><table class="tm-table"><thead><tr><th>Roll</th><th>Student</th><th>Div</th><th>Status</th><th class="num">Correct</th><th class="num">Points</th></tr></thead><tbody>' +
            res.map(function (r) {
                var sub = !!r.submittedDate;
                return '<tr><td>' + esc(r.rollNo || '–') + '</td><td><b>' + esc(r.name) + '</b></td><td>' + esc(r.division || '') + '</td>' +
                    '<td>' + (sub ? '<span class="tm-chip is-ok"><i class="bi bi-check2"></i> ' + esc(dateTime(r.submittedDate)) + '</span>' : '<span class="tm-chip is-warn">Not submitted</span>') + '</td>' +
                    '<td class="num">' + (sub ? r.correctCount + ' / ' + a.questionCount : '–') + '</td>' +
                    '<td class="num">' + (sub ? '<b>' + r.score + '</b> / ' + r.totalMarks : '–') + '</td></tr>';
            }).join('') + '</tbody></table></div>'
            : '<p class="tm-sub text-center py-4">No students in this class yet.</p>';

        $('dQs').innerHTML = (j.questions || []).map(function (q, i) {
            return '<div class="tm-question mb-2"><div class="tm-question-top"><span class="no">Q' + (i + 1) + ' · ' + q.marks + ' mark' + (q.marks > 1 ? 's' : '') + '</span>' +
                '<span class="tm-chip ' + (q.source === 'bank' ? 'is-info">MCQ set' : '">New') + '</span></div>' +
                '<h6>' + esc(q.text) + '</h6><ul class="tm-opts">' + q.options.map(function (o, k) {
                    return '<li class="' + (o.isCorrect ? 'ok' : '') + '"><span class="k">' + letter(k) + '.</span> ' + esc(o.text) + (o.isCorrect ? ' <i class="bi bi-check-circle-fill"></i>' : '') + '</li>';
                }).join('') + '</ul>' + (q.explanation ? '<div class="tm-expl">' + esc(q.explanation) + '</div>' : '') + '</div>';
        }).join('');

        var t = $('dToggle');
        t.innerHTML = a.isActive ? '<i class="bi bi-lock"></i> Close test' : '<i class="bi bi-unlock"></i> Open again';
        t.className = 'tm-btn sm ' + (a.isActive ? 'is-danger' : 'is-outline');
    }

    function setDTab(tab) {
        dlg.querySelectorAll('[data-dtab]').forEach(function (x) { x.classList.toggle('active', x.dataset.dtab === tab); });
        $('dRes').hidden = tab !== 'res'; $('dQs').hidden = tab !== 'qs';
    }
    dlg.querySelectorAll('[data-dtab]').forEach(function (b) { b.addEventListener('click', function () { setDTab(b.dataset.dtab); }); });

    $('dToggle').addEventListener('click', function () {
        var a = state.dialogData && state.dialogData.assignment; if (!a) return;
        var close = a.isActive;
        dlg.close();
        confirmBox(close ? 'Close this test?' : 'Open this test again?',
            close ? 'Students who have not submitted will no longer be able to take it. Results are kept.' : 'Students of this test will be able to take it again (if they have not submitted).',
            close ? 'Close test' : 'Open again')
            .then(function (ok) {
                if (!ok) { dlg.showModal(); return; }
                return api('POST', '/assignments/' + a.id + '/active', { active: !close }).then(function (j) {
                    toast('success', j.message); loadList(); openTest(a.id);
                });
            }).catch(function (e) { toast('error', e.message); });
    });

    $('dCsv').addEventListener('click', function () {
        var j = state.dialogData; if (!j) return;
        csv(j.assignment.title + '_results', [['Roll no', 'Student', 'Division', 'Status', 'Submitted on', 'Correct', 'Questions', 'Points', 'Total marks']].concat(
            (j.results || []).map(function (r) {
                return [r.rollNo, r.name, r.division, r.submittedDate ? 'Submitted' : 'Not submitted', r.submittedDate ? dateTime(r.submittedDate) : '',
                    r.submittedDate ? r.correctCount : '', j.assignment.questionCount, r.submittedDate ? r.score : '', j.assignment.totalMarks];
            })));
    });

    // ------------------------------------------------------------ builder
    function showBuilder(on) {
        $('tmListView').hidden = on; $('tmBuilder').hidden = !on; $('tmNew').hidden = on;
        [document.scrollingElement, document.documentElement, document.body].forEach(function (el) { if (el) el.scrollTop = 0; });
    }
    function resetBuilder() {
        state.picked = []; state.chosen = {}; state.setId = null; state.bankQs = [];
        ['fTitle', 'fInstr', 'fDue', 'stuSearch', 'setSearch', 'nqText', 'nqExpl'].forEach(function (id) { $(id).value = ''; });
        $('fMarks').value = '1'; $('nqMarks').value = '1'; $('fShow').checked = true;
        root.querySelector('input[name=fMode][value=standard]').checked = true;
        $('pickWrap').hidden = true; $('bankWrap').hidden = true; $('sErr').textContent = ''; $('nqErr').textContent = '';
        $('fDue').min = new Date(Date.now() - new Date().getTimezoneOffset() * 60000).toISOString().slice(0, 10);
        resetNewQuestion();
        setSrc('bank');
        renderPicked();
    }
    function openBuilder() {
        var go = function () { resetBuilder(); fillStandards(); showBuilder(true); loadSets(''); };
        if (state.ctx) return go();
        api('GET', '/context').then(function (j) { state.ctx = j; state.maxQ = j.maxQuestions || 100; go(); })
            .catch(function (e) { toast('error', e.message); });
    }
    $('tmNew').addEventListener('click', openBuilder);
    $('tmEmptyNew').addEventListener('click', openBuilder);
    $('tmBack').addEventListener('click', function () {
        if (!state.picked.length && !$('fTitle').value.trim()) return showBuilder(false);
        confirmBox('Leave this test?', 'What you added will not be saved.', 'Leave').then(function (ok) { if (ok) showBuilder(false); });
    });

    function fillStandards() {
        var cl = state.ctx.classes || [];
        $('fStd').innerHTML = cl.length ? cl.map(function (c) { return '<option value="' + esc(c.standard) + '">Std ' + esc(c.standard) + ' (' + c.students + ' students)</option>'; }).join('')
            : '<option value="">No class found</option>';
        fillDivisions();
    }
    function currentClass() { var v = $('fStd').value; return (state.ctx.classes || []).filter(function (c) { return c.standard === v; })[0]; }
    function fillDivisions() {
        var c = currentClass(), html = '';
        if (c) {
            if (c.allDivisions) html += '<option value="">All divisions</option>';
            html += (c.divisions || []).map(function (d) { return '<option value="' + esc(d.division) + '">Div ' + esc(d.division) + ' (' + d.students + ')</option>'; }).join('');
        }
        $('fDiv').innerHTML = html || '<option value="">All divisions</option>';
        loadStudents();
    }
    $('fStd').addEventListener('change', fillDivisions);
    $('fDiv').addEventListener('change', loadStudents);

    function mode() { return root.querySelector('input[name=fMode]:checked').value; }
    root.querySelectorAll('input[name=fMode]').forEach(function (r) {
        r.addEventListener('change', function () { $('pickWrap').hidden = mode() !== 'selected'; renderPicked(); });
    });

    function loadStudents() {
        state.students = []; state.chosen = {};
        $('stuList').innerHTML = '<div class="tm-sub">Loading students…</div>';
        var std = $('fStd').value;
        if (!std) { $('stuList').innerHTML = ''; renderPicked(); return; }
        api('GET', '/students?standard=' + encodeURIComponent(std) + '&division=' + encodeURIComponent($('fDiv').value))
            .then(function (j) { state.students = j.students || []; renderStudents(); renderPicked(); })
            .catch(function (e) { $('stuList').innerHTML = '<div class="tm-err">' + esc(e.message) + '</div>'; });
    }
    function renderStudents() {
        var q = ($('stuSearch').value || '').trim().toLowerCase();
        var list = state.students.filter(function (s) { return !q || (s.name + ' ' + (s.rollNo || '')).toLowerCase().indexOf(q) >= 0; });
        $('stuList').innerHTML = list.length ? list.map(function (s) {
            return '<label class="tm-student"><input type="checkbox" value="' + s.id + '"' + (state.chosen[s.id] ? ' checked' : '') + ' />' +
                '<span>' + esc(s.name) + '<small>' + [s.rollNo ? 'Roll ' + esc(s.rollNo) : '', s.division ? 'Div ' + esc(s.division) : ''].filter(Boolean).join(' · ') + '</small></span></label>';
        }).join('') : '<div class="tm-sub">' + (state.students.length ? 'No student matches.' : 'No students in this class.') + '</div>';
        $('stuCount').textContent = Object.keys(state.chosen).length;
    }
    $('stuSearch').addEventListener('input', renderStudents);
    $('stuList').addEventListener('change', function (e) {
        if (e.target.type !== 'checkbox') return;
        if (e.target.checked) state.chosen[e.target.value] = true; else delete state.chosen[e.target.value];
        $('stuCount').textContent = Object.keys(state.chosen).length; renderPicked();
    });
    $('stuAll').addEventListener('click', function () {
        $('stuList').querySelectorAll('input[type=checkbox]').forEach(function (c) { c.checked = true; state.chosen[c.value] = true; });
        $('stuCount').textContent = Object.keys(state.chosen).length; renderPicked();
    });
    $('stuNone').addEventListener('click', function () { state.chosen = {}; renderStudents(); renderPicked(); });

    // question source tabs
    function setSrc(src) {
        root.querySelectorAll('[data-src]').forEach(function (b) { b.classList.toggle('active', b.dataset.src === src); });
        $('srcBank').hidden = src !== 'bank'; $('srcNew').hidden = src !== 'new';
    }
    root.querySelectorAll('[data-src]').forEach(function (b) { b.addEventListener('click', function () { setSrc(b.dataset.src); }); });

    // bank sets
    function loadSets(q) {
        $('setList').innerHTML = '<div class="tm-sub">Loading MCQ sets…</div>';
        api('GET', '/bank/sets?q=' + encodeURIComponent(q || '')).then(function (j) { state.sets = j.sets || []; renderSets(); })
            .catch(function (e) { $('setList').innerHTML = '<div class="tm-err">' + esc(e.message) + '</div>'; });
    }
    function renderSets() {
        $('setList').innerHTML = state.sets.length ? state.sets.map(function (s) {
            var n = state.picked.filter(function (p) { return p.source === 'bank' && p.setId === s.setId; }).length;
            return '<button type="button" class="tm-set' + (s.setId === state.setId ? ' active' : '') + '" data-set="' + s.setId + '">' +
                '<span style="min-width:0"><b>' + esc(s.setName) + '</b><small>' + esc([s.courseName, s.topicName].filter(Boolean).join(' › ')) + '</small></span>' +
                '<span class="cnt">' + (n ? '<span class="tm-chip is-ok me-1">' + n + ' picked</span>' : '') + '<span class="tm-chip is-grey">' + s.questionCount + ' Q</span></span></button>';
        }).join('') : '<div class="tm-sub">No MCQ sets found.</div>';
    }
    $('setSearch').addEventListener('input', debounce(function () { loadSets($('setSearch').value.trim()); }, 350));
    $('setList').addEventListener('click', function (e) {
        var b = e.target.closest('[data-set]'); if (!b) return;
        state.setId = +b.dataset.set; renderSets();
        var set = state.sets.filter(function (s) { return s.setId === state.setId; })[0];
        $('bankTitle').textContent = set ? set.setName : '';
        $('bankWrap').hidden = false;
        $('bankList').innerHTML = '<div class="tm-sub">Loading questions…</div>';
        api('GET', '/bank/sets/' + state.setId + '/questions').then(function (j) { state.bankQs = j.questions || []; renderBank(); })
            .catch(function (er) { $('bankList').innerHTML = '<div class="tm-err">' + esc(er.message) + '</div>'; });
    });
    function isPicked(id) { return state.picked.some(function (p) { return p.source === 'bank' && p.id === id; }); }
    function renderBank() {
        $('bankList').innerHTML = state.bankQs.length ? state.bankQs.map(function (q) {
            return '<label class="tm-q"><input type="checkbox" value="' + q.id + '"' + (isPicked(q.id) ? ' checked' : '') + ' />' +
                '<div style="min-width:0"><div class="tm-q-text">' + esc(q.text) + '</div><ul class="tm-opts">' +
                q.options.map(function (o, k) { return '<li class="' + (o.isCorrect ? 'ok' : '') + '"><span class="k">' + letter(k) + '.</span> ' + esc(o.text) + '</li>'; }).join('') +
                '</ul></div></label>';
        }).join('') : '<div class="tm-sub">This set has no usable MCQ questions.</div>';
    }
    function pickBank(q, on) {
        if (on && !isPicked(q.id)) state.picked.push({ key: 'b' + q.id, source: 'bank', id: q.id, setId: state.setId, text: q.text, options: q.options, explanation: q.explanation });
        if (!on) state.picked = state.picked.filter(function (p) { return !(p.source === 'bank' && p.id === q.id); });
    }
    $('bankList').addEventListener('change', function (e) {
        if (e.target.type !== 'checkbox') return;
        var q = state.bankQs.filter(function (x) { return x.id === +e.target.value; })[0];
        if (q) pickBank(q, e.target.checked);
        renderPicked(); renderSets();
    });
    $('bankAll').addEventListener('click', function () { state.bankQs.forEach(function (q) { pickBank(q, true); }); renderBank(); renderPicked(); renderSets(); });
    $('bankNone').addEventListener('click', function () { state.bankQs.forEach(function (q) { pickBank(q, false); }); renderBank(); renderPicked(); renderSets(); });

    // new question
    function optRow(i, val, right) {
        return '<div class="tm-newopt"><span class="key">' + letter(i) + '</span>' +
            '<input class="tm-input" maxlength="500" placeholder="Option ' + letter(i) + '" value="' + esc(val || '') + '" />' +
            '<label class="right" title="Right answer"><input type="radio" name="nqRight" aria-label="Right answer" ' + (right ? 'checked' : '') + ' /><span class="rt"> Right</span></label>' +
            '<button type="button" class="tm-icon-btn is-danger" data-delopt title="Remove option" aria-label="Remove option"><i class="bi bi-x"></i></button></div>';
    }
    function readOpts() {
        return Array.prototype.map.call($('nqOpts').querySelectorAll('.tm-newopt'), function (r) {
            return { text: r.querySelector('.tm-input').value, right: r.querySelector('input[type=radio]').checked };
        });
    }
    function drawOpts(list) {
        $('nqOpts').innerHTML = list.map(function (o, i) { return optRow(i, o.text, o.right); }).join('');
        $('nqAddOpt').hidden = list.length >= 6;
        $('nqOpts').querySelectorAll('[data-delopt]').forEach(function (b) { b.disabled = list.length <= 2; });
    }
    function resetNewQuestion() { $('nqText').value = ''; $('nqExpl').value = ''; drawOpts([{}, {}, {}, {}]); }
    $('nqAddOpt').addEventListener('click', function () { var l = readOpts(); if (l.length < 6) { l.push({}); drawOpts(l); } });
    $('nqOpts').addEventListener('click', function (e) {
        var b = e.target.closest('[data-delopt]'); if (!b) return;
        var rows = Array.prototype.slice.call($('nqOpts').children), i = rows.indexOf(b.closest('.tm-newopt'));
        var l = readOpts(); if (l.length > 2) { l.splice(i, 1); drawOpts(l); }
    });
    $('nqAdd').addEventListener('click', function () {
        var text = $('nqText').value.trim(), opts = readOpts().map(function (o) { return { text: o.text.trim(), right: o.right }; });
        var err = !text ? 'Please type the question.'
            : opts.some(function (o) { return !o.text; }) ? 'Please fill every option, or remove the empty one.'
            : new Set(opts.map(function (o) { return o.text.toLowerCase(); })).size !== opts.length ? 'Two options are the same.'
            : !opts.some(function (o) { return o.right; }) ? 'Tick the right answer.' : '';
        $('nqErr').textContent = err;
        if (err) return;
        state.picked.push({
            key: 'c' + Date.now(), source: 'custom', text: text, marks: +$('nqMarks').value,
            explanation: $('nqExpl').value.trim(),
            options: opts.map(function (o) { return { text: o.text, isCorrect: o.right }; })
        });
        resetNewQuestion(); renderPicked();
        toast('success', 'Question added to the test.');
        $('nqText').focus();
    });

    // summary
    function studentCount() { return mode() === 'selected' ? Object.keys(state.chosen).length : state.students.length; }
    function renderPicked() {
        var bankMarks = +$('fMarks').value;
        var total = state.picked.reduce(function (s, p) { return s + (p.source === 'bank' ? bankMarks : p.marks); }, 0);
        var nb = state.picked.filter(function (p) { return p.source === 'bank'; }).length;
        $('sQ').textContent = state.picked.length; $('sM').textContent = total; $('sS').textContent = studentCount();
        $('sMix').textContent = state.picked.length ? nb + ' from MCQ sets · ' + (state.picked.length - nb) + ' new' : 'No questions yet. Pick from an MCQ set or write a new one.';
        $('sList').innerHTML = state.picked.map(function (p, i) {
            return '<div class="tm-picked-item"><span class="no">' + (i + 1) + '.</span><span class="txt">' + esc(p.text) + '</span>' +
                '<span class="tm-chip ' + (p.source === 'bank' ? 'is-info">Set' : '">New') + '</span>' +
                '<button type="button" data-unpick="' + esc(p.key) + '" title="Remove" aria-label="Remove question ' + (i + 1) + '"><i class="bi bi-trash"></i></button></div>';
        }).join('');
        $('allSub').textContent = 'Everyone in ' + (($('fStd').value ? cls($('fStd').value, $('fDiv').value) : 'the class')) + ' (' + state.students.length + ' students)';
    }
    $('fMarks').addEventListener('change', renderPicked);
    $('sList').addEventListener('click', function (e) {
        var b = e.target.closest('[data-unpick]'); if (!b) return;
        state.picked = state.picked.filter(function (p) { return p.key !== b.dataset.unpick; });
        renderPicked(); renderSets(); if (!$('bankWrap').hidden) renderBank();
    });

    $('tmAssign').addEventListener('click', function () {
        var err = !$('fTitle').value.trim() ? 'Please give the test a title.'
            : !$('fStd').value ? 'Please choose a standard.'
            : !state.picked.length ? 'Add at least one question.'
            : state.picked.length > state.maxQ ? 'A test can have ' + state.maxQ + ' questions at most.'
            : mode() === 'selected' && !Object.keys(state.chosen).length ? 'Please select at least one student.'
            : mode() === 'standard' && !state.students.length ? 'There are no students in this class yet.' : '';
        $('sErr').textContent = err;
        if (err) { if (!$('fTitle').value.trim()) $('fTitle').focus(); return; }

        var body = {
            title: $('fTitle').value.trim(), instructions: $('fInstr').value.trim(),
            standard: $('fStd').value, division: $('fDiv').value || null,
            targetMode: mode(), studentIds: Object.keys(state.chosen).map(Number),
            dueDate: $('fDue').value || null, showAnswers: $('fShow').checked, marksPerQuestion: +$('fMarks').value,
            bankQuestionIds: state.picked.filter(function (p) { return p.source === 'bank'; }).map(function (p) { return p.id; }),
            customQuestions: state.picked.filter(function (p) { return p.source === 'custom'; }).map(function (p) {
                return { text: p.text, explanation: p.explanation, marks: p.marks, options: p.options.map(function (o) { return o.text; }), correctIndex: p.options.findIndex(function (o) { return o.isCorrect; }) };
            })
        };
        var who = mode() === 'selected' ? Object.keys(state.chosen).length + ' selected students' : 'all ' + state.students.length + ' students of ' + cls(body.standard, body.division);
        confirmBox('Assign this test?', state.picked.length + ' questions will be sent to ' + who + '.', 'Assign').then(function (ok) {
            if (!ok) return;
            var btn = $('tmAssign'); btn.disabled = true;
            api('POST', '/assignments', body).then(function (j) {
                toast('success', j.message || 'The test has been assigned.');
                showBuilder(false); loadList();
            }).catch(function (e) { $('sErr').textContent = e.message; toast('error', e.message); })
              .finally(function () { btn.disabled = false; });
        });
    });

    // opened from a notification: /Teacher/McqTests?open=<test id> shows that test's results
    var openId = +(new URLSearchParams(location.search).get('open') || 0);
    loadList().then(function () {
        if (!openId) return;
        history.replaceState(null, '', location.pathname);
        if (state.tests.some(function (t) { return t.id === openId; })) openTest(openId);
    });
})();
