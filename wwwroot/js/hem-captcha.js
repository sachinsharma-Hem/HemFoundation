/*
 * Picture code (captcha) for the login / forgot-password / registration forms,
 * and input guards so a mobile number takes only digits and a name takes no
 * special characters.
 *
 *   <div class="hem-captcha" data-hem-captcha></div>     → filled automatically
 *   HemCaptcha.data(el)     → { captchaToken, captchaCode }
 *   HemCaptcha.refresh(el)  → new picture (call after a failed try)
 *   HemCaptcha.check(el)    → '' or a message when the code is empty
 *
 *   <input data-guard="mobile|name|pincode|place|digits">  → cleaned while typing
 */
(function () {
    'use strict';

    var STYLE_ID = 'hem-captcha-style';
    function addStyle() {
        if (document.getElementById(STYLE_ID)) return;
        var css =
            '.hem-captcha{display:flex;flex-wrap:wrap;align-items:center;gap:8px;margin:0 0 14px}' +
            '.hem-captcha[hidden]{display:none}' +
            '.hem-captcha .hc-pic{position:relative;display:inline-flex;align-items:center;gap:6px}' +
            '.hem-captcha .hc-img{width:170px;height:54px;border-radius:10px;border:1px solid #e3e1ec;background:#f6f5fb;display:block;user-select:none;-webkit-user-drag:none}' +
            '.hem-captcha .hc-refresh{width:40px;height:40px;border:1px solid #e3e1ec;border-radius:10px;background:#fff;color:#5b5874;display:inline-flex;align-items:center;justify-content:center;cursor:pointer;flex:0 0 auto}' +
            '.hem-captcha .hc-refresh:hover{color:#1f1b3a;border-color:#b9b4d4}' +
            '.hem-captcha .hc-refresh.is-spin i{animation:hcspin .6s linear infinite}' +
            '@keyframes hcspin{to{transform:rotate(360deg)}}' +
            '.hem-captcha .hc-input{flex:1 1 140px;min-width:0;height:48px;border:1.5px solid #e3e1ec;border-radius:12px;padding:0 14px;font-size:1.05rem;font-weight:600;letter-spacing:.18em;text-transform:uppercase;background:#faf9fe;color:#1f1b3a;outline:none}' +
            '.hem-captcha .hc-input:focus{border-color:#5b3fd6;background:#fff;box-shadow:0 0 0 4px rgba(91,63,214,.12)}' +
            '.hem-captcha .hc-input.is-bad{border-color:#e0484d}' +
            '.hem-captcha .hc-label{width:100%;font-size:.8rem;color:#6b6884;margin:0;display:flex;align-items:center;gap:6px}' +
            '@media (max-width:380px){.hem-captcha .hc-img{width:150px;height:48px}}';
        var st = document.createElement('style');
        st.id = STYLE_ID;
        st.textContent = css;
        document.head.appendChild(st);
    }

    var seq = 0;

    function build(el) {
        if (el._hc) return el._hc;
        addStyle();
        var id = 'hcInput' + (++seq);
        el.classList.add('hem-captcha');
        el.innerHTML =
            '<label class="hc-label" for="' + id + '"><i class="bi bi-shield-check"></i> Type the characters shown in the picture</label>' +
            '<span class="hc-pic"><img class="hc-img" alt="Picture code" draggable="false">' +
            '<button type="button" class="hc-refresh" title="New picture" aria-label="Show a new picture"><i class="bi bi-arrow-clockwise"></i></button></span>' +
            '<input type="text" class="hc-input" id="' + id + '" maxlength="8" autocomplete="off" autocapitalize="characters" spellcheck="false" inputmode="text" placeholder="Code" aria-label="Picture code">';
        var state = {
            img: el.querySelector('.hc-img'),
            input: el.querySelector('.hc-input'),
            btn: el.querySelector('.hc-refresh'),
            token: '',
            enabled: true,
            loading: null
        };
        state.btn.addEventListener('click', function () { load(el); state.input.focus(); });
        state.input.addEventListener('input', function () {
            state.input.classList.remove('is-bad');
            var v = state.input.value.replace(/[^A-Za-z0-9]/g, '').toUpperCase();
            if (v !== state.input.value) state.input.value = v;
        });
        el._hc = state;
        return state;
    }

    function load(el) {
        var st = build(el);
        st.btn.classList.add('is-spin');
        st.input.value = '';
        st.loading = fetch('/api/captcha', { credentials: 'same-origin', cache: 'no-store' })
            .then(function (r) { return r.json(); })
            .then(function (res) {
                st.enabled = res.enabled !== false;
                el.hidden = !st.enabled;
                st.token = res.token || '';
                if (res.image) st.img.src = res.image;
            })
            .catch(function () { st.token = ''; })
            .then(function () { st.btn.classList.remove('is-spin'); st.loading = null; });
        return st.loading;
    }

    function find(el) {
        if (typeof el === 'string') el = document.querySelector(el);
        return el && el.nodeType === 1 && !el.hasAttribute('data-hem-captcha') ? el.querySelector('[data-hem-captcha]') || el : el;
    }

    window.HemCaptcha = {
        mount: function (el) { el = find(el); if (el) load(el); },
        refresh: function (el) { el = find(el); if (el) load(el); },
        data: function (el) {
            el = find(el);
            var st = el && el._hc;
            if (!st) return { captchaToken: '', captchaCode: '' };
            return { captchaToken: st.token, captchaCode: st.input.value.trim() };
        },
        /** '' when ready, otherwise a message (and the box is marked). */
        check: function (el) {
            el = find(el);
            var st = el && el._hc;
            if (!st || !st.enabled) return '';
            if (st.input.value.trim().length < 4) {
                st.input.classList.add('is-bad');
                st.input.focus();
                return 'Please type the characters shown in the picture.';
            }
            return '';
        },
        markWrong: function (el) {
            el = find(el);
            var st = el && el._hc;
            if (!st) return;
            load(el).then(function () { st.input.classList.add('is-bad'); st.input.focus(); });
        }
    };

    // ------------------------------------------------------------------
    // Input guards
    // ------------------------------------------------------------------
    var rules = {
        // digits only, at most 10 (a leading +91 / 0 typed or pasted is dropped)
        mobile: function (v) {
            var d = v.replace(/\D/g, '');
            if (d.length > 10 && d.indexOf('91') === 0) d = d.slice(2);
            if (d.length > 10 && d.charAt(0) === '0') d = d.slice(1);
            return d.slice(0, 10);
        },
        digits: function (v) { return v.replace(/\D/g, ''); },
        pincode: function (v) { return v.replace(/\D/g, '').slice(0, 6); },
        // letters of any language, spaces, . ' -
        name: function (v) { return v.replace(/[^\p{L}\p{M} .'\-]/gu, '').replace(/\s{2,}/g, ' ').replace(/^[\s.'\-]+/, ''); },
        place: function (v) { return v.replace(/[^\p{L}\p{M} .\-]/gu, '').replace(/\s{2,}/g, ' ').replace(/^[\s.\-]+/, ''); },
        org: function (v) { return v.replace(/[^\p{L}\p{M}\p{Nd} .,'&()\/\-]/gu, '').replace(/\s{2,}/g, ' '); },
        code: function (v) { return v.replace(/[^\p{L}\p{M}\p{Nd} \-\/]/gu, ''); }
    };

    function guard(input) {
        var rule = rules[input.getAttribute('data-guard')];
        if (!rule || input._guarded) return;
        input._guarded = true;
        if (input.getAttribute('data-guard') === 'mobile') {
            input.setAttribute('inputmode', 'numeric');
            input.setAttribute('maxlength', '10');
            input.setAttribute('pattern', '[6-9][0-9]{9}');
        }
        if (input.getAttribute('data-guard') === 'pincode') {
            input.setAttribute('inputmode', 'numeric');
            input.setAttribute('maxlength', '6');
        }
        var apply = function () {
            if (input.composing) return;
            var v = rule(input.value);
            if (v !== input.value) {
                var pos = input.selectionStart, diff = input.value.length - v.length;
                input.value = v;
                try { input.setSelectionRange(Math.max(0, pos - diff), Math.max(0, pos - diff)); } catch (e) { }
            }
        };
        input.addEventListener('compositionstart', function () { input.composing = true; });
        input.addEventListener('compositionend', function () { input.composing = false; apply(); });
        input.addEventListener('input', apply);
        input.addEventListener('blur', function () { input.value = input.value.trim(); });
    }

    window.HemInputGuard = {
        apply: function (root) {
            (root || document).querySelectorAll('[data-guard]').forEach(guard);
        },
        isMobile: function (v) { return /^[6-9]\d{9}$/.test(String(v || '').trim()); },
        isName: function (v) { return /^[\p{L}\p{M}][\p{L}\p{M} .'\-]*$/u.test(String(v || '').trim()); }
    };

    function boot() {
        window.HemInputGuard.apply(document);
        document.querySelectorAll('[data-hem-captcha][data-autoload]').forEach(function (el) { load(el); });
    }
    if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', boot);
    else boot();
})();
