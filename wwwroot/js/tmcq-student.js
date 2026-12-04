/* Teacher MCQ tests – student page (Views/TeacherMcq/Student.cshtml) */
(function () {
    'use strict';
    var root = document.getElementById('tmStudent');
    if (!root || !document.getElementById('tmHome')) return;

    var API = '/api/teacher-mcq/student';
    var $ = function (id) { return document.getElementById(id); };
    var state = { list: [], tab: 'todo', test: null, answers: {}, startedAt: null };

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
    function pct(a, b) { return b > 0 ? Math.round(a * 100 / b) : 0; }
    function letter(i) { return String.fromCharCode(65 + i); }
    function nowIst() {   // local timestamp in IST, the same clock the server stores
        var d = new Date(Date.now() + (330 + new Date().getTimezoneOffset()) * 60000);
        return d.getFullYear() + '-' + String(d.getMonth() + 1).padStart(2, '0') + '-' + String(d.getDate()).padStart(2, '0') + 'T' +
            String(d.getHours()).padStart(2, '0') + ':' + String(d.getMinutes()).padStart(2, '0') + ':' + String(d.getSeconds()).padStart(2, '0');
    }
    function daysLeft(due) {
        if (!due) return '';
        var ms = new Date(due) - new Date(nowIst());
        var d = Math.floor(ms / 864e5);
        return d <= 0 ? 'Last day today' : d === 1 ? '1 day left' : d + ' days left';
    }

    // ------------------------------------------------------------ list
    function load() {
        return api('GET', '/assignments').then(function (j) {
            state.list = j.assignments || [];
            var s = j.summary || {};
            $('sPoints').textContent = s.points || 0; $('sMax').textContent = s.maxPoints || 0;
            $('kPts').textContent = s.points || 0; $('kDone').textContent = s.completed || 0;
            $('kPending').textContent = s.pending || 0; $('kPct').textContent = pct(s.points, s.maxPoints) + '%';
            $('nTodo').textContent = state.list.filter(isTodo).length;
            $('nDone').textContent = state.list.filter(function (a) { return !isTodo(a); }).length;
            render();
        }).catch(function (e) {
            $('tmList').innerHTML = '<div class="tm-setup"><i class="bi bi-exclamation-triangle"></i><div><b>Could not load your tests</b><span>' + esc(e.message) + '</span></div></div>';
        });
    }
    function isTodo(a) { return a.status === 'pending'; }

    function render() {
        var rows = state.list.filter(function (a) { return state.tab === 'todo' ? isTodo(a) : !isTodo(a); });
        $('tmEmpty').hidden = rows.length > 0; $('tmList').hidden = rows.length === 0;
        $('emptyTitle').textContent = state.tab === 'todo' ? 'All done!' : 'Nothing here yet';
        $('emptyText').textContent = state.tab === 'todo' ? 'There is no test for you right now. New tests from your teacher will appear here.' : 'Tests you submit will appear here with your points.';
        $('tmList').innerHTML = rows.map(function (a) {
            var chip = a.status === 'submitted' ? '<span class="tm-chip is-ok"><i class="bi bi-check2"></i> Submitted</span>'
                : a.status === 'overdue' ? '<span class="tm-chip is-bad"><i class="bi bi-x-circle"></i> Missed</span>'
                : a.status === 'closed' ? '<span class="tm-chip is-grey">Closed</span>'
                : '<span class="tm-chip is-warn"><i class="bi bi-hourglass-split"></i> ' + esc(a.dueDate ? daysLeft(a.dueDate) : 'To do') + '</span>';
            var score = a.status === 'submitted'
                ? '<div class="tm-progress"><div class="tm-progress-row"><span>Points <b>' + a.score + '</b> / ' + a.totalMarks + '</span><span>' + a.correctCount + ' of ' + a.questionCount + ' correct</span></div>' +
                  '<div class="tm-bar"><i style="width:' + pct(a.score, a.totalMarks) + '%"></i></div></div>' : '';
            var btn = a.status === 'submitted' ? '<button type="button" class="tm-btn is-outline sm" data-open="' + a.id + '"><i class="bi bi-eye"></i> See result</button>'
                : a.status === 'pending' ? '<button type="button" class="tm-btn sm" data-open="' + a.id + '"><i class="bi bi-play-circle"></i> Start test</button>'
                : '';
            return '<article class="tm-test"><div class="tm-test-top"><h5>' + esc(a.title) + '</h5>' + chip + '</div>' +
                '<div class="tm-meta">' +
                    (a.teacherName ? '<span><i class="bi bi-person-badge"></i> ' + esc(a.teacherName) + '</span>' : '') +
                    '<span><i class="bi bi-list-ol"></i> ' + a.questionCount + ' questions · ' + a.totalMarks + ' marks</span>' +
                    (a.dueDate ? '<span><i class="bi bi-calendar-event"></i> Last date ' + esc(date(a.dueDate)) + '</span>' : '') +
                    (a.submittedDate ? '<span><i class="bi bi-check2-square"></i> ' + esc(date(a.submittedDate)) + '</span>' : '') +
                '</div>' + score + (btn ? '<div class="tm-test-actions">' + btn + '</div>' : '') + '</article>';
        }).join('');
    }

    root.querySelectorAll('[data-tab]').forEach(function (b) {
        b.addEventListener('click', function () {
            state.tab = b.dataset.tab;
            root.querySelectorAll('[data-tab]').forEach(function (x) { x.classList.toggle('active', x === b); });
            render();
        });
    });
    $('tmList').addEventListener('click', function (e) { var b = e.target.closest('[data-open]'); if (b) openTest(+b.dataset.open); });

    // ------------------------------------------------------------ paper
    function show(paper) {
        $('tmHome').hidden = paper; $('tmPaper').hidden = !paper;
        scrollers().forEach(function (el) { el.scrollTop = 0; });
    }
    function dirty() { return state.test && state.test.assignment.status === 'pending' && Object.keys(state.answers).length > 0; }
    $('pBack').addEventListener('click', function () {
        if (!dirty()) { show(false); return; }
        confirmBox('Leave this test?', 'Your answers are not submitted yet and will be lost.', 'Leave').then(function (ok) { if (ok) { state.test = null; show(false); } });
    });
    window.addEventListener('beforeunload', function (e) { if (dirty() && !$('tmPaper').hidden) { e.preventDefault(); e.returnValue = ''; } });

    function openTest(id) {
        state.test = null; state.answers = {};
        $('pTitle').textContent = 'Loading…'; $('pMeta').innerHTML = ''; $('pResult').innerHTML = ''; $('pQuestions').innerHTML = '<div class="tm-skel"></div>';
        $('pInstr').hidden = true; $('pProgress').hidden = true; $('pFoot').hidden = true;
        show(true);
        api('GET', '/assignments/' + id).then(function (j) {
            state.test = j; state.startedAt = nowIst();
            renderPaper();
        }).catch(function (e) { $('pTitle').textContent = 'Could not open the test'; $('pQuestions').innerHTML = '<p class="tm-err">' + esc(e.message) + '</p>'; });
    }

    function renderPaper() {
        var a = state.test.assignment, qs = state.test.questions || [];
        var review = a.status === 'submitted';
        $('pTitle').textContent = a.title;
        $('pMeta').innerHTML = (a.teacherName ? '<span><i class="bi bi-person-badge"></i> ' + esc(a.teacherName) + '</span>' : '') +
            '<span><i class="bi bi-list-ol"></i> ' + a.questionCount + ' questions · ' + a.totalMarks + ' marks</span>' +
            (a.dueDate ? '<span><i class="bi bi-calendar-event"></i> Last date ' + esc(date(a.dueDate)) + '</span>' : '');
        $('pInstr').hidden = !a.instructions || review;
        $('pInstr').innerHTML = a.instructions ? '<i class="bi bi-info-circle me-1"></i> ' + esc(a.instructions) : '';

        if (review) {
            var p = pct(a.score, a.totalMarks);
            $('pResult').innerHTML = '<div class="tm-card"><div class="tm-score"><div class="tm-ring" style="--p:' + p + '"><div><b>' + a.score + '</b><small>of ' + a.totalMarks + '</small></div></div>' +
                '<div class="tm-score-text"><h3>' + (p >= 80 ? 'Excellent work!' : p >= 50 ? 'Well done!' : 'Keep practising!') + '</h3>' +
                '<p>You got <b>' + a.correctCount + '</b> of ' + a.questionCount + ' questions right and earned <b>' + a.score + ' point' + (a.score === 1 ? '' : 's') + '</b>.</p>' +
                '<p class="mt-1">Submitted on ' + esc(date(a.submittedDate)) + '</p>' +
                (a.showAnswers ? '' : '<p class="mt-1"><i class="bi bi-eye-slash"></i> Your teacher has not shared the right answers for this test.</p>') + '</div></div></div>';
        }
        $('pProgress').hidden = review; $('pFoot').hidden = review;
        $('pTotal').textContent = qs.length;

        $('pQuestions').innerHTML = qs.map(function (q, i) {
            var opts = q.options.map(function (o, k) {
                var c = '', tag = '';
                if (review) {
                    var mine = q.selected === o.id;
                    if (o.isCorrect === true) { c = ' is-right'; tag = mine ? '<span class="tag">Your answer ✓</span>' : '<span class="tag">Right answer</span>'; }
                    else if (mine) { c = (o.isCorrect === false ? ' is-wrong' : ''); tag = '<span class="tag">Your answer</span>'; }
                    else c = ' is-plain';
                    if (mine && o.isCorrect == null) c = ' is-mine';
                }
                return '<label class="tm-answer' + c + '">' +
                    '<input type="radio" name="q' + q.id + '" value="' + o.id + '"' + (review ? ' disabled' : '') + ' />' +
                    '<span class="key">' + letter(k) + '</span><span>' + esc(o.text) + '</span>' + tag + '</label>';
            }).join('');
            var mark = '';
            if (review && a.showAnswers) {
                var ok = q.options.some(function (o) { return o.id === q.selected && o.isCorrect; });
                mark = q.selected == null ? '<span class="tm-chip is-grey">Skipped</span>' : ok ? '<span class="tm-chip is-ok">+' + q.marks + '</span>' : '<span class="tm-chip is-bad">0</span>';
            }
            return '<div class="tm-question" id="qq' + q.id + '"><div class="tm-question-top"><span class="no">Question ' + (i + 1) + ' of ' + qs.length + '</span>' +
                (mark || '<span class="tm-chip is-grey">' + q.marks + ' mark' + (q.marks > 1 ? 's' : '') + '</span>') + '</div>' +
                '<h6>' + esc(q.text) + '</h6><div class="tm-answers" role="radiogroup">' + opts + '</div>' +
                (review && q.explanation ? '<div class="tm-expl"><i class="bi bi-lightbulb"></i> ' + esc(q.explanation) + '</div>' : '') + '</div>';
        }).join('');
        updateProgress();
    }

    function updateProgress() {
        var total = (state.test && state.test.questions || []).length, n = Object.keys(state.answers).length;
        $('pAnswered').textContent = n; $('pBar').style.width = pct(n, total) + '%';
    }
    // Choosing an answer must never move the page: keep the scroll position the user had.
    // (the layout scrolls <body>, not the window, so remember every scroller)
    var keep = null;
    function scrollers() { return [document.scrollingElement, document.documentElement, document.body].filter(function (x, i, a) { return x && a.indexOf(x) === i; }); }
    function snap() { return scrollers().map(function (el) { return [el, el.scrollTop]; }); }
    function restore(k) { k.forEach(function (p) { if (p[0].scrollTop !== p[1]) p[0].scrollTop = p[1]; }); }
    $('pQuestions').addEventListener('pointerdown', function (e) { if (e.target.closest('.tm-answer')) keep = snap(); }, true);
    $('pQuestions').addEventListener('click', function (e) {
        var lab = e.target.closest('.tm-answer'); if (!lab || state.test.assignment.status !== 'pending') return;
        var input = lab.querySelector('input'); if (!input || input.disabled) return;
        e.preventDefault();                          // no default label → focus jump
        if (!input.checked) { input.checked = true; input.dispatchEvent(new Event('change', { bubbles: true })); }
        try { input.focus({ preventScroll: true }); } catch (er) { }
        if (keep) { var k = keep; keep = null; restore(k); requestAnimationFrame(function () { restore(k); }); }
    });
    $('pQuestions').addEventListener('change', function (e) {
        if (e.target.type !== 'radio') return;
        var qid = +e.target.name.slice(1);
        state.answers[qid] = +e.target.value;
        var card = $('qq' + qid); if (card) card.classList.remove('is-missing');
        updateProgress();
    });

    $('pSubmit').addEventListener('click', function () {
        var qs = state.test.questions || [];
        var missing = qs.filter(function (q) { return state.answers[q.id] == null; });
        qs.forEach(function (q) { var c = $('qq' + q.id); if (c) c.classList.toggle('is-missing', state.answers[q.id] == null); });
        var text = missing.length ? missing.length + ' question' + (missing.length > 1 ? 's are' : ' is') + ' not answered. You cannot change answers after submitting.'
            : 'You cannot change your answers after submitting.';
        confirmBox(missing.length ? 'Submit with unanswered questions?' : 'Submit your test?', text, 'Submit').then(function (ok) {
            if (!ok) { if (missing.length) { var c = $('qq' + missing[0].id); if (c) c.scrollIntoView({ behavior: 'smooth', block: 'center' }); } return; }
            var btn = $('pSubmit'); btn.disabled = true;
            var id = state.test.assignment.id;
            api('POST', '/assignments/' + id + '/submit', {
                startedAt: state.startedAt,
                answers: qs.map(function (q) { return { questionId: q.id, optionId: state.answers[q.id] == null ? null : state.answers[q.id] }; })
            }).then(function (j) {
                toast('success', j.message);
                state.answers = {};
                load(); openTest(id);
            }).catch(function (e) { toast('error', e.message); })
              .finally(function () { btn.disabled = false; });
        });
    });

    // opened from a notification: /Student/McqTests?open=<test id>
    var openId = +(new URLSearchParams(location.search).get('open') || 0);
    load().then(function () {
        if (!openId) return;
        history.replaceState(null, '', location.pathname);
        var a = state.list.filter(function (x) { return x.id === openId; })[0];
        if (a && (a.status === 'pending' || a.status === 'submitted')) openTest(openId);
        else toast('info', a ? 'This test is closed.' : 'This test is no longer available.');
    });
})();
