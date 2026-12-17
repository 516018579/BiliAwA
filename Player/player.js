/*!
 * BiliAwA player page — player.js
 * Runs inside a WKWebView hosted by the native AwAUI app. `dashjs` / `flvjs`
 * globals are injected by the host before this file runs. No frameworks, no CDN.
 */
(function () {
  'use strict';

  /* TEMP diagnostics */
  window.onerror = function (m, src, line, col) {
    var t = document.getElementById('title') || document.getElementById('videoTitle');
    if (t) t.textContent = 'JSERR ' + m + ' @' + line + ':' + col;
    return false;
  };

  /* ---- 0. tiny utilities ------------------------------------------------- */

  var DEBUG = /[?&]debug=1/.test(location.search);
  function $(id) { return document.getElementById(id); }
  function clamp(v, lo, hi) { return v < lo ? lo : (v > hi ? hi : v); }
  function num(v, fb) {
    if (typeof v === 'number' && isFinite(v)) return v;
    if (typeof v === 'string' && v.trim() !== '' && isFinite(+v)) return +v;
    return fb;
  }
  function round3(v) { return Math.round((isFinite(v) ? v : 0) * 1000) / 1000; }
  function nowMs() { return (window.performance && performance.now) ? performance.now() : Date.now(); }
  function pad2(n) { n = Math.floor(Math.abs(n)); return n < 10 ? '0' + n : '' + n; }
  function fmtTime(sec) {
    sec = num(sec, 0);
    if (!isFinite(sec) || sec < 0) sec = 0;
    var s = Math.floor(sec % 60), m = Math.floor((sec / 60) % 60), h = Math.floor(sec / 3600);
    return h > 0 ? h + ':' + pad2(m) + ':' + pad2(s) : pad2(m) + ':' + pad2(s);
  }
  function rateLabel(r) {
    return Math.abs(r - Math.round(r)) < 1e-3 ? r.toFixed(1) : String(parseFloat(r.toFixed(2)));
  }
  var CHECK_SVG = '<svg class="check" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.4" ' +
    'stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M20 6.5 9.4 17.1 4 11.7"/></svg>';

  /* ---- 1. native bridge (window.awaui — optional, no-ops when absent) ---- */

  var Bridge = (function () {
    var api = (typeof window.awaui === 'object' && window.awaui) ? window.awaui : null;
    var available = !!(api && typeof api.postMessage === 'function');
    var listeners = [];

    function normalize(raw) {
      if (raw == null) return null;
      if (typeof raw === 'string') {
        var s = raw.trim();
        if (!s || (s.charAt(0) !== '{' && s.charAt(0) !== '[')) return null;
        try { return JSON.parse(s); } catch (e) { return null; }
      }
      return typeof raw === 'object' ? raw : null;
    }
    function emit(msg) {
      for (var i = 0; i < listeners.length; i++) {
        try { listeners[i](msg); } catch (e) { warn('listener failed', e); }
      }
    }
    function send(type, extra) {
      var msg = { type: type };
      if (extra) for (var k in extra) if (Object.prototype.hasOwnProperty.call(extra, k)) msg[k] = extra[k];
      if (!available) { if (DEBUG) log('→', msg); return false; }
      try { api.postMessage(msg); if (DEBUG) log('→', msg); return true; }
      catch (e) { warn('postMessage failed', e); return false; }
    }
    function on(fn) { if (typeof fn === 'function') listeners.push(fn); }

    if (available && typeof api.addEventListener === 'function') {
      try {
        api.addEventListener(function (raw) { var m = normalize(raw); if (m) emit(m); });
      } catch (e) { warn('bridge addEventListener failed', e); }
    }
    /* also accept window.postMessage so a plain browser can drive the page */
    window.addEventListener('message', function (ev) {
      var m = normalize(ev && ev.data);
      if (m && (m.type === 'load' || m.type === 'cmd' || m.type === 'settings')) emit(m);
    });

    return { available: available, send: send, on: on, normalize: normalize };
  })();

  function log() { if (DEBUG && window.console) console.log.apply(console, ['[player]'].concat([].slice.call(arguments))); }
  function warn() { if (window.console && console.warn) console.warn.apply(console, ['[player]'].concat([].slice.call(arguments))); }

  /* ---- 2. state --------------------------------------------------------- */

  function defaultSettings() {
    return {
      volume: 0.8, muted: false, speed: 1, autoPlay: true, skipOpEd: true, roundedCorners: true,
      danmaku: {
        enabled: true, opacity: 0.9, fontSize: 25, speed: 6, density: 75, area: 60,
        showScroll: true, showTop: true, showBottom: true, bold: false, stroke: 1.2, mergeSame: true,
      },
      assist: {
        enabled: true, autoSkipOp: false, autoSkipEd: false, showButton: true, minVotes: 0, useChapters: true,
      },
    };
  }

  var SPEEDS = [2, 1.5, 1.25, 1, 0.75, 0.5];
  var MEDIA_ERRORS = {
    1: '播放被中止', 2: '网络错误，视频无法继续播放',
    3: '视频解码失败', 4: '视频格式不受支持或资源不可用',
  };

  var state = {
    settings: defaultSettings(),
    kind: 'dash', url: '', audioUrl: null, title: '', subtitle: '', poster: '',
    duration: 0, qualities: [], qn: 0, chapters: [], heat: null, storyboard: null,
    isLive: false, roomId: null, startTime: 0, pendingStart: 0, danmakuList: [],

    loaded: false, playing: false, buffering: false, error: null, switching: false,
    viewerCount: 0,
    teardownAt: 0, recoveries: 0, autoStarted: false, autoPlayPending: false,

    volume: 0.8, muted: false, rate: 1, buffered: 0,
    theater: false, fullscreen: false, seeking: false, seekTarget: null,
    assist: { key: null, since: 0, skipped: {} },
  };

  var media = { dash: null, flv: null, hls: false };

  /* ---- 3. dom ----------------------------------------------------------- */

  var el = {
    stage: $('stage'), frame: $('frame'), video: $('video'), danmaku: $('danmaku'),
    topbar: $('topbar'), title: $('title'), subtitle: $('subtitle'), viewerCount: $('viewer-count'),
    centerPlay: $('center-play'), idleHint: $('idle-hint'),
    loading: $('loading'), loadingText: $('loading-text'),
    errorOverlay: $('error-overlay'), errorMsg: $('error-msg'), retryBtn: $('retry-btn'),
    skipPill: $('skip-pill'), skipLabel: $('skip-label'), toasts: $('toasts'),

    controls: $('controls'), seekArea: $('seek-area'), track: $('track'), heat: $('heat'),
    bufferedFill: $('buffered-fill'), playedFill: $('played-fill'), ticks: $('ticks'),
    seekThumb: $('seek-thumb'),
    preview: $('preview'), previewImg: $('preview-img'),
    previewTime: $('preview-time'), previewChapter: $('preview-chapter'),

    playBtn: $('play-btn'), curTime: $('cur-time'), durTime: $('dur-time'),
    volWrap: $('vol-wrap'), muteBtn: $('mute-btn'), volRange: $('vol-range'), volTip: $('vol-tip'),

    dmBtn: $('dm-btn'), dmSettingsBtn: $('dm-settings-btn'), settingsBtn: $('settings-btn'),
    theaterBtn: $('theater-btn'), fullscreenBtn: $('fullscreen-btn'),

    settingsPop: $('settings-pop'), speedList: $('speed-list'), qualityList: $('quality-list'),
    qualityNote: $('quality-note'), qualityHint: $('quality-hint'),

    dmPop: $('dm-pop'), dmEnabled: $('dm-enabled'),
    dmOpacity: $('dm-opacity'), dmOpacityVal: $('dm-opacity-val'),
    dmSize: $('dm-size'), dmSizeVal: $('dm-size-val'),
    dmSpeed: $('dm-speed'), dmSpeedVal: $('dm-speed-val'), dmMore: $('dm-more'),
  };

  var video = el.video;

  /* ---- 3b. persistent live Super Chat dock ------------------------------ */

  /* Paid messages are pinned above the stage for the lifetime granted by Bilibili.
     Their tinted background and bottom hairline drain over that same interval, then
     the card is removed. Leaving the room still clears every pending timer/card. */
  var LiveSuperChat = (function () {
    var dock = $('live-sc-dock');
    var MAX_PINNED = 200;
    var MAX_SECONDS = 7200;
    var timers = new Map();
    function validAvatar(src) {
      return typeof src === 'string' && /^http:\/\/127\.0\.0\.1:\d+\/i\//.test(src);
    }
    // duration is the official data.time value forwarded by the socket. When an
    // older/custom event omits it, use Bilibili's published CNY duration tiers.
    function durationMs(m) {
      var seconds = Math.floor(num(m.duration, 0));
      if (!(seconds > 0)) {
        var price = Math.max(0, num(m.price, 0));
        seconds = price >= 2000 ? 7200
          : price >= 1000 ? 3600
          : price >= 500 ? 1800
          : price >= 100 ? 300
          : price >= 50 ? 120
          : price >= 30 ? 60
          : price >= 2 ? 5
          : 60;
      }
      return Math.max(1, Math.min(seconds, MAX_SECONDS)) * 1000;
    }
    function forget(card) {
      var timer = timers.get(card);
      if (timer !== undefined) {
        clearTimeout(timer);
        timers.delete(card);
      }
    }
    function retire(card) {
      forget(card);
      if (!dock) return;
      if (card.parentNode === dock) dock.removeChild(card);
      if (dock.children.length === 0) dock.hidden = true;
    }
    function arm(card, lifetime) {
      timers.set(card, setTimeout(function () { retire(card); }, lifetime));
    }
    function makeCard(m, lifetime) {
      var card = document.createElement('article');
      var price = Math.max(0, Math.floor(num(m.price, 0)));
      card.className = 'live-sc-card' + (price >= 100 ? ' high' : '');
      card.style.setProperty('--sc-duration', lifetime + 'ms');

      var head = document.createElement('div');
      head.className = 'live-sc-head';
      if (validAvatar(m.face)) {
        var avatar = document.createElement('img');
        avatar.className = 'live-sc-avatar';
        avatar.alt = '';
        avatar.src = m.face;
        head.appendChild(avatar);
      }
      var name = document.createElement('span');
      name.className = 'live-sc-name';
      name.textContent = String(m.uname == null ? '' : m.uname).trim() || '匿名用户';
      head.appendChild(name);
      var badge = document.createElement('span');
      badge.className = 'live-sc-price';
      badge.textContent = '¥' + price.toLocaleString('zh-CN');
      head.appendChild(badge);
      card.appendChild(head);

      var text = m.text == null ? '' : String(m.text);
      if (text.length > 0) {
        var body = document.createElement('p');
        body.className = 'live-sc-text';
        body.textContent = text;
        card.appendChild(body);
      }
      return card;
    }
    function push(value) {
      if (!dock || !state.isLive) return;
      var list = Array.isArray(value) ? value : (value && Array.isArray(value.list) ? value.list : [value]);
      var added = 0;
      for (var i = 0; i < list.length; i++) {
        var m = list[i];
        if (!m || typeof m !== 'object') continue;
        var lifetime = durationMs(m);
        var card = makeCard(m, lifetime);
        dock.insertBefore(card, dock.firstChild);
        arm(card, lifetime);
        added++;
      }
      if (!added) return;
      while (dock.children.length > MAX_PINNED) {
        var oldest = dock.lastElementChild;
        forget(oldest);
        dock.removeChild(oldest);
      }
      dock.hidden = false;
      dock.scrollTop = 0;
    }
    function clear() {
      timers.forEach(function (timer) { clearTimeout(timer); });
      timers.clear();
      if (!dock) return;
      dock.textContent = '';
      dock.hidden = true;
    }
    return { push: push, clear: clear, count: function () { return dock ? dock.children.length : 0; } };
  })();

  /* ---- 4. danmaku engine ------------------------------------------------ */

  var Danmaku = (function () {
    var canvas = el.danmaku;
    var ctx = canvas.getContext('2d', { alpha: true });
    var cfg = state.settings.danmaku;

    var W = 0, H = 0, dpr = 1, laneH = 26;
    var all = [], active = [], cursor = 0;
    /* Live rooms have no seekable timeline. Arrivals wait in liveQueue and are spawned
       directly on the next animation frame, using the wall clock as their motion origin. */
    var liveQueue = [], MAX_LIVE_QUEUE = 240;
    var lastT = -1, dirty = true, cleared = true;
    var lanes = { scroll: [], top: [], bottom: [] };
    var widths = new Map(), merged = new Map();
    var FONT = '-apple-system, "SF Pro Text", "PingFang SC", sans-serif';
    /* Downloaded sticker/emote pictures, shared by every live item. Loading one out of band
       only marks the canvas dirty; it never blocks arrival, motion or expiry of the message. */
    var STICKER_H = 60, INLINE_EMOTE = 24, LIVE_TEXT_MAX = 140, PICTURE_LIMIT = 320;
    var pictures = new Map();
    function pictureOf(url) {
      var rec = pictures.get(url);
      if (rec) return rec;
      rec = { img: new Image(), ok: false, failed: false, done: false };
      rec.img.onload = function () { rec.ok = true; rec.done = true; dirty = true; };
      rec.img.onerror = function () { rec.failed = true; rec.done = true; dirty = true; };
      rec.img.src = url;
      pictures.set(url, rec);
      if (pictures.size > PICTURE_LIMIT) {
        pictures.forEach(function (v, k) { if (pictures.size > PICTURE_LIMIT / 2 && v.done) pictures.delete(k); });
      }
      return rec;
    }

    function fontOf(px) { return (cfg.bold ? '600 ' : '500 ') + px + 'px ' + FONT; }

    /* canvas follows the letterboxed video content box, not the frame */
    function contentRect() {
      var fr = el.frame.getBoundingClientRect();
      var fw = fr.width || 1, fh = fr.height || 1;
      var vw = video.videoWidth || 0, vh = video.videoHeight || 0;
      if (!(vw > 0) || !(vh > 0)) { vw = 16; vh = 9; }
      var scale = Math.min(fw / vw, fh / vh);
      var w = Math.max(1, Math.round(vw * scale));
      var h = Math.max(1, Math.round(vh * scale));
      return { left: Math.round((fw - w) / 2), top: Math.round((fh - h) / 2), width: w, height: h };
    }

    function resize() {
      var r = contentRect();
      dpr = clamp(window.devicePixelRatio || 1, 1, 3);
      W = r.width; H = r.height;
      canvas.style.left = r.left + 'px';
      canvas.style.top = r.top + 'px';
      canvas.style.width = W + 'px';
      canvas.style.height = H + 'px';
      var cw = Math.max(1, Math.round(W * dpr)), ch = Math.max(1, Math.round(H * dpr));
      if (canvas.width !== cw) canvas.width = cw;
      if (canvas.height !== ch) canvas.height = ch;
      ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
      buildLanes();
      active = [];
      dirty = true;
      cleared = false;
    }

    function buildLanes() {
      laneH = Math.round(clamp(cfg.fontSize, 12, 40) * 1.52) + 3;
      var usable = Math.max(laneH, H * (clamp(cfg.area, 10, 100) / 100));
      var n = Math.max(1, Math.min(40, Math.floor(usable / laneH)));
      lanes.scroll = []; lanes.top = []; lanes.bottom = [];
      for (var i = 0; i < n; i++) {
        lanes.scroll.push({ freeAt: -1e9, exitAt: -1e9, vx: 0 });
        lanes.top.push({ freeAt: -1e9 });
        lanes.bottom.push({ freeAt: -1e9 });
      }
    }

    function colorOf(n) {
      if (typeof n !== 'number' || !isFinite(n)) return '#ffffff';
      var v = Math.max(0, Math.min(0xffffff, n | 0));
      return '#' + ('000000' + v.toString(16)).slice(-6);
    }
    function pxFor(size) {
      var f = num(size, 25) / 25;
      return Math.round(clamp(cfg.fontSize * clamp(f, 0.7, 1.5), 10, 64));
    }
    function measure(text, px) {
      var key = (cfg.bold ? 'b' : 'n') + px + '|' + text;
      var v = widths.get(key);
      if (v == null) {
        ctx.font = fontOf(px);
        v = ctx.measureText(text).width;
        if (widths.size > 900) widths.clear();
        widths.set(key, v);
      }
      return v;
    }
    function maxActive() { return Math.round(8 + clamp(cfg.density, 0, 100) * 1.92); }

    /* Picture descriptors from the live socket bridge: provider URL plus nominal dimensions. */
    function livePicture(raw) {
      if (!raw || typeof raw !== 'object') return null;
      var url = typeof raw.url === 'string' ? raw.url.trim() : '';
      /* Pictures arrive through the app's loopback image proxy, which supplies the provider
         headers the embedded WebView cannot send on its own. Direct provider HTTPS is fine too. */
      if (!url || url.length > 2048 || !(url.slice(0, 8).toLowerCase() === 'https://' || /^http:\/\/127\.0\.0\.1:\d+\/i\//.test(url))) return null;
      var w = num(raw.width, 24), h = num(raw.height, 24);
      if (!(w > 0)) w = 24;
      if (!(h > 0)) h = 24;
      return { url: url, width: clamp(w, 1, 4096), height: clamp(h, 1, 4096) };
    }

    /* Resolve the wire format once on arrival. Rich payloads keep text and picture runs in
       order; plain timeline/live text keeps the original text-only shape. */
    function liveItem(d) {
      var mode = num(d.mode, 1), size = num(d.size, 25), color = num(d.color, 16777215);
      var raw = typeof d.text === 'string' ? d.text : (d.text == null ? '' : String(d.text));
      var text = raw.slice(0, LIVE_TEXT_MAX);
      var sticker = livePicture(d.sticker);
      if (sticker) {
        return {
          time: 0, mode: mode, size: size, color: color, text: text || '[表情]', kind: 'sticker',
          sticker: sticker, aspect: clamp(sticker.width / Math.max(1, sticker.height), 0.2, 4),
        };
      }
      if (Array.isArray(d.parts)) {
        var runs = [], used = 0, hasPicture = false;
        for (var i = 0; i < d.parts.length; i++) {
          var p = d.parts[i];
          if (!p || used >= LIVE_TEXT_MAX) continue;
          if (typeof p.text === 'string' && p.text) {
            var piece = p.text.slice(0, LIVE_TEXT_MAX - used);
            if (piece) { used += piece.length; runs.push({ text: piece }); }
          } else {
            var pic = livePicture(p);
            if (!pic) continue;
            hasPicture = true; used += 1;
            var maxSide = Math.max(1, pic.width, pic.height);
            runs.push({ picture: pic, w: INLINE_EMOTE * pic.width / maxSide, h: INLINE_EMOTE * pic.height / maxSide, pad: 2 });
          }
        }
        if (hasPicture && runs.length) return { time: 0, mode: mode, size: size, color: color, text: text, kind: 'rich', runs: runs };
      }
      if (!text) return null;
      return { time: 0, mode: mode, size: size, color: color, text: text };
    }

    function spawn(dm, t) {
      var mode = dm.mode | 0;
      var isTop = mode === 5, isBottom = mode === 4;
      if (isTop && !cfg.showTop) return;
      if (isBottom && !cfg.showBottom) return;
      if (!isTop && !isBottom && !cfg.showScroll) return;
      if (active.length >= maxActive()) return;

      var text = String(dm.text == null ? '' : dm.text).slice(0, LIVE_TEXT_MAX);
      if (!text) return;
      if (cfg.mergeSame) {
        var prevAt = merged.get(text);
        if (prevAt != null && t - prevAt < 4) return;
      }

      var px = pxFor(dm.size), color = colorOf(dm.color);
      var w = 0, h = px, layout = null, sticker = null;
      if (dm.kind === 'sticker') {
        /* Every standalone picture sticker uses the same 60px height as the chat list;
           wide badges keep their wide proportions, square emotes stay square. */
        sticker = dm.sticker;
        w = Math.round(STICKER_H * dm.aspect);
        h = STICKER_H;
      } else if (dm.kind === 'rich' && Array.isArray(dm.runs)) {
        layout = [];
        var pictureMax = 0;
        for (var r = 0; r < dm.runs.length; r++) {
          var run = dm.runs[r];
          if (run.text) {
            var rw = measure(run.text, px);
            layout.push({ text: run.text, w: rw }); w += rw;
          } else if (run.picture) {
            layout.push(run); w += run.w + run.pad; pictureMax = Math.max(pictureMax, run.h);
          }
        }
        if (!layout.length) return;
        h = Math.max(px, pictureMax);
      } else {
        w = measure(text, px);
      }
      /* A tall sticker reserves every text row its box intersects, so scrolling/fixed
         neighbours cannot be scheduled through the artwork. */
      var span = Math.max(1, Math.ceil(h / laneH));
      function rowTop(idx, rows, height, band) { return band + idx * laneH + (rows * laneH - height) / 2; }

      if (isTop || isBottom) {
        var arr = isTop ? lanes.top : lanes.bottom;
        var idx = -1;
        for (var i = 0; i + span <= arr.length; i++) {
          var free = true;
          for (var k = 0; k < span; k++) {
            if (arr[i + k].freeAt > t) { free = false; break; }
            /* a top item shares its y band with scroll rows: do not sit on an entering rider */
            if (isTop && lanes.scroll[i + k] && lanes.scroll[i + k].freeAt > t) { free = false; break; }
          }
          if (free) { idx = i; break; }
        }
        if (idx < 0) return;
        var hold = 4.2;
        for (var a = 0; a < span; a++) arr[idx + a].freeAt = t + hold;
        var y = isTop
          ? rowTop(idx, span, h, 6)
          : H - 6 - (idx + span) * laneH + (span * laneH - h) / 2;
        active.push({
          text: text, color: color, px: px, w: w, h: h, y: y, x: Math.max(4, (W - w) / 2),
          born: t, hold: hold, scroll: false, vx: 0, dur: hold,
          runs: layout, sticker: sticker,
        });
      } else {
        var dur = clamp(9.5 * (6 / clamp(cfg.speed, 1, 10)), 3.2, 24);
        var vx = (W + w) / dur;
        var li = -1;
        for (var j = 0; j + span <= lanes.scroll.length; j++) {
          var open = true;
          for (var q = 0; q < span; q++) {
            var L = lanes.scroll[j + q];
            if (lanes.top[j + q] && lanes.top[j + q].freeAt > t) { open = false; break; } /* a fixed item holds this row */
            /* free after the rider ahead is fully on screen; a faster newcomer must wait until it exits */
            if (!(t >= L.exitAt || (L.freeAt <= t && vx <= L.vx + 0.001))) { open = false; break; }
          }
          if (open) { li = j; break; }
        }
        if (li < 0) return;
        var gap = Math.max(18, px * 0.9);
        for (var u = 0; u < span; u++) {
          var lane = lanes.scroll[li + u];
          lane.freeAt = t + (w + gap) / vx;
          lane.exitAt = t + (W + w) / vx;
          lane.vx = vx;
        }
        active.push({
          text: text, color: color, px: px, w: w, h: h, y: rowTop(li, span, h, 6),
          x: 0, born: t, hold: dur, scroll: true, vx: vx, dur: dur,
          runs: layout, sticker: sticker,
        });
      }

      if (cfg.mergeSame) {
        merged.set(text, t);
        if (merged.size > 500) merged.forEach(function (v, k) { if (t - v > 30) merged.delete(k); });
      }
    }

    function draw(t) {
      if (!W || !H) return;
      ctx.clearRect(0, 0, W, H);
      ctx.textBaseline = 'top';
      ctx.lineJoin = 'round';
      ctx.miterLimit = 2;
      function paintText(text, x, y, px, color) {
        ctx.font = fontOf(px);
        if (cfg.stroke > 0.05) {
          ctx.lineWidth = cfg.stroke;
          ctx.strokeStyle = 'rgba(0,0,0,0.78)';
          ctx.strokeText(text, x, y);
        }
        ctx.fillStyle = color;
        ctx.fillText(text, x, y);
      }
      for (var i = 0; i < active.length; i++) {
        var it = active[i];
        var x = it.scroll ? (W - (t - it.born) * it.vx) : it.x;
        if (x > W + it.w + 40 || x + it.w < -40) continue;
        var alpha = cfg.opacity;
        if (!it.scroll) {
          var rem = it.born + it.hold - t;
          if (rem < 0.45) alpha *= clamp(rem / 0.45, 0, 1);
        }
        ctx.globalAlpha = clamp(alpha, 0, 1);
        if (it.sticker) {
          var stickerPic = pictureOf(it.sticker.url);
          if (stickerPic.ok) {
            ctx.drawImage(stickerPic.img, x, it.y, it.w, it.h);
          } else if (stickerPic.failed) {
            /* Picture unavailable: keep the readable caption instead of leaving a gap. */
            paintText(it.text, x, it.y + (it.h - it.px) / 2, it.px, it.color);
          }
        } else if (it.runs) {
          var cursorX = x;
          var textY = it.y + (it.h - it.px) / 2;
          for (var r = 0; r < it.runs.length; r++) {
            var run = it.runs[r];
            if (run.text) {
              paintText(run.text, cursorX, textY, it.px, it.color);
              cursorX += run.w;
            } else if (run.picture) {
              var rec = pictureOf(run.picture.url);
              if (rec.ok) ctx.drawImage(rec.img, cursorX + run.pad / 2, it.y + (it.h - run.h) / 2, run.w, run.h);
              cursorX += run.w + run.pad;
            }
          }
        } else {
          paintText(it.text, x, it.y, it.px, it.color);
        }
      }
      ctx.globalAlpha = 1;
    }

    function seekTo(t) {
      if (state.isLive) return;
      active = [];
      merged.clear();
      var target = t - 0.05;
      var lo = 0, hi = all.length;
      while (lo < hi) {
        var mid = (lo + hi) >> 1;
        if (all[mid].time < target) lo = mid + 1; else hi = mid;
      }
      cursor = lo;
      lastT = t;
      dirty = true;
    }

    function pushLive(list) {
      if (!Array.isArray(list)) list = list ? [list] : [];
      for (var i = 0; i < list.length; i++) {
        var d = list[i];
        if (!d) continue;
        var item = liveItem(d);
        if (item) liveQueue.push(item);
      }
      if (liveQueue.length > MAX_LIVE_QUEUE) liveQueue.splice(0, liveQueue.length - MAX_LIVE_QUEUE);
    }

    function tickLive(t) {
      if (!cfg.enabled) {
        liveQueue.length = 0;
        if (!cleared) { active = []; ctx.clearRect(0, 0, W, H); cleared = true; }
        return;
      }
      cleared = false;
      if (!W || !H) return;
      while (liveQueue.length > 0) spawn(liveQueue.shift(), t);
      for (var i = active.length - 1; i >= 0; i--) {
        var it = active[i];
        if (it.scroll) {
          if ((t - it.born) * it.vx > W + it.w + 60) active.splice(i, 1);
        } else if (t > it.born + it.hold + 0.2) {
          active.splice(i, 1);
        }
      }
      /* Overlay motion follows the wall clock even while a live stream buffers or is paused. */
      if (active.length || dirty) { draw(t); dirty = false; }
    }

    function tick(t, playing) {
      if (state.isLive) { tickLive(nowMs() / 1000); return; }
      if (!cfg.enabled) {
        if (!cleared) { active = []; ctx.clearRect(0, 0, W, H); cleared = true; }
        return;
      }
      cleared = false;
      if (!all.length) {
        if (dirty) { ctx.clearRect(0, 0, W, H); dirty = false; }
        return;
      }
      if (lastT < 0) lastT = t;
      if (t < lastT - 0.8 || t > lastT + 3.5) seekTo(t);
      lastT = t;

      while (cursor < all.length && all[cursor].time <= t) {
        var dm = all[cursor++];
        if (t - dm.time <= 1.2) spawn(dm, t);
      }
      for (var i = active.length - 1; i >= 0; i--) {
        var it = active[i];
        if (it.scroll) {
          if ((t - it.born) * it.vx > W + it.w + 60) active.splice(i, 1);
        } else if (t > it.born + it.hold + 0.2) {
          active.splice(i, 1);
        }
      }
      if (!playing && !dirty) return;
      draw(t);
      dirty = false;
    }

    function load(list) {
      var out = [];
      if (Array.isArray(list)) {
        for (var i = 0; i < list.length; i++) {
          var d = list[i];
          if (!d) continue;
          var time = Number(d.time);
          if (!isFinite(time) || time < 0) continue;
          var text = (typeof d.text === 'string') ? d.text : (d.text == null ? '' : String(d.text));
          if (!text) continue;
          out.push({ time: time, mode: num(d.mode, 1), size: num(d.size, 25), color: num(d.color, 16777215), text: text });
        }
      }
      out.sort(function (a, b) { return a.time - b.time; });
      if (out.length > 20000) out = out.slice(0, 20000);
      all = out;
      cursor = 0; active = []; merged.clear(); lastT = -1; dirty = true;
      liveQueue.length = 0;
      return all.length;
    }

    function clear() {
      active = []; cursor = 0; merged.clear(); liveQueue.length = 0;
      ctx.clearRect(0, 0, W, H);
      dirty = false; cleared = true;
    }
    function refresh() { buildLanes(); active = []; widths.clear(); dirty = true; }
    function setEnabled(on) {
      cfg.enabled = !!on;
      if (!on) clear(); else { dirty = true; cleared = false; }
    }

    return {
      resize: resize, load: load, clear: clear, seekTo: seekTo, tick: tick,
      refresh: refresh, setEnabled: setEnabled, pushLive: pushLive,
      count: function () { return state.isLive ? active.length + liveQueue.length : all.length; },
    };
  })();

  /* ---- 5. high-energy curve -------------------------------------------- */

  var Heat = (function () {
    var canvas = el.heat;
    var ctx = canvas.getContext('2d');
    var data = null;

    function set(h) {
      data = (h && Array.isArray(h.values) && h.values.length) ? h : null;
      draw();
    }

    function draw() {
      if (!canvas) return;
      var rect = canvas.getBoundingClientRect();
      var W = Math.round(rect.width), Hh = Math.round(rect.height);
      if (!W || !Hh) return;
      var dpr = clamp(window.devicePixelRatio || 1, 1, 3);
      canvas.width = Math.round(W * dpr);
      canvas.height = Math.round(Hh * dpr);
      ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
      ctx.clearRect(0, 0, W, Hh);
      if (!data || state.isLive) return;

      var vals = data.values;
      var step = num(data.stepSec, 1);
      if (!(step > 0)) step = 1;
      var dur = mediaDuration() || (vals.length * step);
      if (!(dur > 0)) return;

      var max = 1;
      for (var i = 0; i < vals.length; i++) if (vals[i] > max) max = vals[i];

      var pts = [];
      for (var k = 0; k < vals.length; k++) {
        var x = clamp((k * step) / dur, 0, 1) * W;
        var rel = clamp(vals[k] / max, 0, 1);
        var y = Hh - (0.12 + Math.pow(rel, 0.72) * 0.84) * (Hh - 2) - 1;
        pts.push([x, y]);
      }
      if (pts.length < 2) return;

      ctx.beginPath();
      ctx.moveTo(pts[0][0], pts[0][1]);
      for (var p = 1; p < pts.length; p++) {
        var px = pts[p - 1], cx = pts[p];
        ctx.quadraticCurveTo(px[0], px[1], (px[0] + cx[0]) / 2, (px[1] + cx[1]) / 2);
      }
      ctx.lineTo(pts[pts.length - 1][0], pts[pts.length - 1][1]);
      ctx.strokeStyle = 'rgba(251,114,153,0.82)';
      ctx.lineWidth = 1.4;
      ctx.lineJoin = 'round';
      ctx.shadowColor = 'rgba(251,114,153,0.5)';
      ctx.shadowBlur = 6;
      ctx.stroke();
      ctx.shadowBlur = 0;

      ctx.lineTo(W, Hh);
      ctx.lineTo(0, Hh);
      ctx.closePath();
      var grad = ctx.createLinearGradient(0, 0, 0, Hh);
      grad.addColorStop(0, 'rgba(251,114,153,0.17)');
      grad.addColorStop(0.6, 'rgba(251,114,153,0.05)');
      grad.addColorStop(1, 'rgba(251,114,153,0)');
      ctx.fillStyle = grad;
      ctx.fill();
    }

    function clear() { data = null; draw(); }
    return { set: set, draw: draw, clear: clear };
  })();

  /* ---- 6. storyboard hover preview -------------------------------------- */

  var PREVIEW_W = 154, PREVIEW_H = 86;

  function spriteFor(t) {
    var sb = state.storyboard;
    if (!sb || !Array.isArray(sb.images) || !sb.images.length) return null;
    var xLen = Math.max(1, Math.round(num(sb.xLen, 10)));
    var yLen = Math.max(1, Math.round(num(sb.yLen, 10)));
    var xSize = Math.max(1, Math.round(num(sb.xSize, 160)));
    var ySize = Math.max(1, Math.round(num(sb.ySize, 90)));
    var idx = Array.isArray(sb.index) ? sb.index : [];
    var perSprite = xLen * yLen;

    /* one sprite covers xLen*yLen seconds; index[i] is sprite i's first second */
    var s = 0;
    if (idx.length) {
      var lo = 0, hi = idx.length - 1, best = 0;
      while (lo <= hi) {
        var mid = (lo + hi) >> 1;
        if (num(idx[mid], 0) <= t) { best = mid; lo = mid + 1; } else { hi = mid - 1; }
      }
      s = best;
    } else if (perSprite > 0) {
      s = Math.floor(t / perSprite);
    }
    if (s >= sb.images.length) s = sb.images.length - 1;
    if (s < 0) s = 0;

    var start = idx.length ? num(idx[s], s * perSprite) : s * perSprite;
    var thumb = Math.floor(t - start);
    if (!(thumb >= 0)) thumb = 0;
    if (thumb > perSprite - 1) thumb = perSprite - 1;
    var image = sb.images[s] || sb.images[0];
    if (!image) return null;

    return {
      image: image, col: thumb % xLen, row: Math.floor(thumb / xLen),
      xLen: xLen, yLen: yLen, xSize: xSize, ySize: ySize,
      sx: PREVIEW_W / xSize, sy: PREVIEW_H / ySize,
    };
  }

  function updatePreview(clientX, time) {
    if (state.isLive) return;
    var rect = el.seekArea.getBoundingClientRect();
    if (!rect.width) return;
    var x = clamp(clientX - rect.left, 0, rect.width);
    var half = PREVIEW_W / 2 + 4;
    el.preview.style.left = clamp(x, half, Math.max(half, rect.width - half)) + 'px';
    el.previewTime.textContent = fmtTime(time);
    var ch = chapterAt(time);
    el.previewChapter.textContent = ch && ch.content ? ch.content : '';
    var sb = spriteFor(time);
    if (sb) {
      el.previewImg.style.backgroundImage = 'url("' + String(sb.image).replace(/"/g, '%22') + '")';
      el.previewImg.style.backgroundSize =
        (sb.xSize * sb.xLen * sb.sx) + 'px ' + (sb.ySize * sb.yLen * sb.sy) + 'px';
      el.previewImg.style.backgroundPosition =
        (-sb.col * sb.xSize * sb.sx) + 'px ' + (-sb.row * sb.ySize * sb.sy) + 'px';
    } else {
      el.previewImg.style.backgroundImage = 'none';
    }
    el.preview.classList.add('show');
  }
  function hidePreview() { el.preview.classList.remove('show'); }

  /* ---- 7. media engine --------------------------------------------------- */

  function mediaDuration() {
    var d = video.duration;
    if (isFinite(d) && d > 0) return d;
    return state.duration > 0 ? state.duration : 0;
  }

  function bufferedEnd() {
    try {
      var b = video.buffered;
      if (!b || !b.length) return 0;
      var t = video.currentTime || 0;
      for (var i = 0; i < b.length; i++) {
        if (b.start(i) <= t + 0.35 && b.end(i) >= t - 0.05) return b.end(i);
      }
      return b.end(b.length - 1);
    } catch (e) { return 0; }
  }

  function teardownMedia() {
    state.teardownAt = nowMs();
    var d = media.dash;
    media.dash = null;
    if (d) {
      try { d.reset(); } catch (e) { /* noop */ }
      try { if (typeof d.destroy === 'function') d.destroy(); } catch (e) { /* noop */ }
    }
    var f = media.flv;
    media.flv = null;
    if (f) {
      try { f.pause(); } catch (e) { /* noop */ }
      try { f.unload(); } catch (e) { /* noop */ }
      try { f.detachMediaElement(); } catch (e) { /* noop */ }
      try { f.destroy(); } catch (e) { /* noop */ }
    }
    media.hls = false;
    try { video.pause(); } catch (e) { /* noop */ }
    try { video.removeAttribute('src'); video.load(); } catch (e) { /* noop */ }
    clearStallWatchdog();
  }

  function setupSource() {
    if (!state.url) { fail('缺少播放地址'); return; }
    setBuffering(true, '加载中…');
    try {
      if (state.kind === 'flv') setupFlv();
      else if (state.kind === 'hls') setupHls();
      else setupDash();
    } catch (e) {
      fail('初始化播放器失败：' + (e && e.message ? e.message : String(e)));
    }
  }

  function setupDash() {
    if (typeof window.dashjs === 'undefined' || !window.dashjs.MediaPlayer) {
      fail('DASH 播放组件不可用');
      return;
    }
    var auto = !!state.settings.autoPlay;
    var p = dashjs.MediaPlayer().create();
    media.dash = p;
    try {
      p.updateSettings({
        streaming: { lowLatencyEnabled: false, fastSwitchEnabled: true },
        autoPlay: auto,
      });
    } catch (e) { /* older dashjs builds */ }
    p.initialize(video, null, auto);

    var ev = dashjs.MediaPlayer.events;
    if (ev) {
      if (ev.ERROR) p.on(ev.ERROR, onDashError);
      if (ev.PLAYBACK_WAITING) p.on(ev.PLAYBACK_WAITING, function () { setBuffering(true); });
      if (ev.PLAYBACK_PLAYING) p.on(ev.PLAYBACK_PLAYING, function () { setBuffering(false); clearStallWatchdog(); });
      if (ev.PLAYBACK_PAUSED) p.on(ev.PLAYBACK_PAUSED, function () { sendState(true); });
      if (ev.STREAM_INITIALIZED) p.on(ev.STREAM_INITIALIZED, function () { setBuffering(false); maybeAutoStart(); });
      if (ev.BUFFER_EMPTY) p.on(ev.BUFFER_EMPTY, function () { armStallWatchdog(); });
      if (ev.BUFFER_LOADED) p.on(ev.BUFFER_LOADED, function () { setBuffering(false); });
    }
    p.attachSource(state.url);
  }

  function onDashError(e) {
    var err = (e && e.error) ? e.error : {};
    var msg = err.message || err.error || (typeof e.error === 'string' ? e.error : '');
    if (typeof msg !== 'string') msg = msg ? String(msg) : '';
    // Keep technical details (including signed stream URLs) in the dev console,
    // and show the viewer an actionable message instead.
    if (msg) warn('dash error:', msg, e);
    fail('视频加载失败，请检查网络后重试');
  }

  function setupFlv() {
    var ok = typeof window.flvjs !== 'undefined' &&
      typeof flvjs.isSupported === 'function' && flvjs.isSupported();
    if (!ok) { fail('当前环境不支持 FLV 播放'); return; }

    var live = !!state.isLive;
    var p = flvjs.createPlayer(
      { type: 'flv', url: state.url, isLive: live, hasAudio: true, hasVideo: true },
      {
        enableStashBuffer: !live, stashInitialSize: 128, autoCleanupSourceBuffer: true,
        lazyLoad: false, lazyLoadMaxDuration: 180, deferLoadAfterSourceOpen: true,
      }
    );
    media.flv = p;
    p.attachMediaElement(video);

    var ev = flvjs.Events;
    if (ev && ev.ERROR) {
      p.on(ev.ERROR, function (type, detail) {
        var tail = detail || type || '';
        fail('FLV 播放出错' + (tail ? '：' + tail : ''));
      });
    }
    if (ev && ev.MEDIA_INFO) p.on(ev.MEDIA_INFO, function () { setBuffering(false); });
    if (ev && ev.STATISTICS_INFO) {
      p.on(ev.STATISTICS_INFO, function (info) { if (info && info.speed > 0) clearStallWatchdog(); });
    }
    p.load();
    maybeAutoStart();
  }

  function setupHls() {
    media.hls = true;
    video.src = state.url;
    try { video.load(); } catch (e) { /* noop */ }
    maybeAutoStart();
  }

  function maybeAutoStart() {
    if (!state.autoPlayPending) return;
    state.autoPlayPending = false;
    state.autoStarted = true;
    var p = video.play();
    if (p && typeof p.catch === 'function') {
      p.catch(function (err) {
        log('autoplay rejected', err && err.name);
        state.autoStarted = false;
        if (state.loaded) showCenterPlay(true);
      });
    }
  }

  /* stall watchdog: nudge recovery when the buffer stops growing */
  var stallTimer = 0;
  var errorRecheck = 0;

  function armStallWatchdog() {
    clearTimeout(stallTimer);
    stallTimer = setTimeout(function () {
      stallTimer = 0;
      if (!state.loaded || video.paused || state.buffering === false) return;
      if (state.recoveries >= 2) { fail('网络连接不稳定，请重试'); return; }
      state.recoveries += 1;
      toast('连接中断，正在重试…');
      retry();
    }, 9000);
  }
  function clearStallWatchdog() { if (stallTimer) { clearTimeout(stallTimer); stallTimer = 0; } }

  /* ---- 8. transport api ------------------------------------------------- */

  function play() {
    if (!state.loaded) return;
    var p = video.play();
    if (p && typeof p.catch === 'function') {
      p.catch(function (err) {
        if (err && err.name === 'NotAllowedError') showCenterPlay(true);
        else log('play failed', err && err.message);
      });
    }
  }
  function pause() { try { video.pause(); } catch (e) { /* noop */ } }
  function toggle() { if (video.paused || video.ended) play(); else pause(); }

  function commitSeek(t) {
    var d = mediaDuration();
    if (d > 0) t = clamp(t, 0, Math.max(0, d - 0.08));
    else t = Math.max(0, t);
    try { video.currentTime = t; } catch (e) { /* noop */ }
    Danmaku.seekTo(t);
    paintProgress(t, d);
    sendState(true);
  }
  function seek(t) { t = num(t, NaN); if (isFinite(t)) commitSeek(t); }
  function seekBy(delta) {
    var d = mediaDuration();
    var t = (video.currentTime || 0) + delta;
    if (d > 0) t = clamp(t, 0, Math.max(0, d - 0.1));
    commitSeek(t);
  }

  function setVolume(v) {
    var val = num(v, NaN);
    if (!isFinite(val)) return;
    if (val > 1) val = val / 100;
    val = clamp(val, 0, 1);
    try { video.volume = val; } catch (e) { /* noop */ }
    if (val > 0.001 && video.muted) { try { video.muted = false; } catch (e) { /* noop */ } }
    state.volume = val;
    updateVolumeUI();
    sendState(true);
  }

  function setMuted(m) {
    var on = (typeof m === 'boolean') ? m : !video.muted;
    try { video.muted = on; } catch (e) { /* noop */ }
    state.muted = on;
    updateVolumeUI();
    sendState(true);
  }

  function setRate(r, silent) {
    if (state.isLive) {
      // Live rooms are realtime: playback speed is a VOD-only feature.
      state.rate = 1;
      try { video.playbackRate = 1; } catch (e) { /* noop */ }
      return;
    }
    var val = clamp(num(r, 1), 0.25, 4);
    state.rate = val;
    try { video.playbackRate = val; } catch (e) { /* noop */ }
    updateRateUI();
    renderSpeeds();
    sendState(true);
    if (!silent) toast('倍速 ' + rateLabel(val) + 'x');
  }

  function stepRate(dir) {
    if (state.isLive) return;
    var idx = 0, best = Infinity;
    for (var i = 0; i < SPEEDS.length; i++) {
      var diff = Math.abs(SPEEDS[i] - state.rate);
      if (diff < best) { best = diff; idx = i; }
    }
    var next = clamp(idx + dir, 0, SPEEDS.length - 1);
    if (next === idx) return;
    setRate(SPEEDS[next]);
  }

  /* quality is delegated to native: it answers with a fresh `load` */
  function requestQuality(qn) {
    var target = num(qn, NaN);
    if (!isFinite(target) || target === state.qn) return;
    state.qn = target;
    state.switching = true;
    closePops();
    el.loadingText.textContent = '切换中…';
    el.loading.hidden = false;
    hideError();
    Bridge.send('quality-change', { qn: target });
    sendState(true);
    if (DEBUG) log('quality requested', target);
  }

  function setDanmakuEnabled(on) {
    var enabled = !!on;
    state.settings.danmaku.enabled = enabled;
    Danmaku.setEnabled(enabled);
    el.dmBtn.classList.toggle('on', enabled);
    el.dmBtn.classList.toggle('off', !enabled);
    el.dmBtn.setAttribute('aria-pressed', String(enabled));
    el.dmEnabled.setAttribute('aria-checked', String(enabled));
    if (!enabled) Danmaku.clear();
    Bridge.send('danmaku-settings', { settings: cloneDanmaku() });
  }

  function cloneDanmaku() {
    var d = state.settings.danmaku;
    return {
      enabled: !!d.enabled, opacity: d.opacity, fontSize: d.fontSize, speed: d.speed,
      density: d.density, area: d.area, showScroll: !!d.showScroll, showTop: !!d.showTop,
      showBottom: !!d.showBottom, bold: !!d.bold, stroke: d.stroke, mergeSame: !!d.mergeSame,
    };
  }

  function setTheater(on) {
    var val = (typeof on === 'boolean') ? on : !state.theater;
    if (val === state.theater) return;
    state.theater = val;
    document.body.classList.toggle('theater', val);
    el.theaterBtn.classList.toggle('on', val);
    el.theaterBtn.setAttribute('aria-pressed', String(val));
    Bridge.send('theater-change', { value: val });
    sendState(true);
    wake();
    setTimeout(scheduleLayout, 240);
  }

  /* fullscreen: the WKWebView container may refuse, so failures surface loudly */

  function isFullscreen() { return !!(document.fullscreenElement || document.webkitFullscreenElement); }

  function enterFullscreen() {
    var root = document.documentElement;
    var fn = root.requestFullscreen || root.webkitRequestFullscreen;
    if (!fn) { fsUnavailable(); return; }
    var p;
    try { p = fn.call(root, { navigationUI: 'hide' }); } catch (e) { p = null; }
    if (!p || typeof p.then !== 'function') {
      if (!isFullscreen()) fsUnavailable();
      return;
    }
    p.catch(function () { fsUnavailable(); });
  }

  function exitFullscreen() {
    var fn = document.exitFullscreen || document.webkitExitFullscreen;
    if (!fn) return;
    try {
      var p = fn.call(document);
      if (p && typeof p.catch === 'function') p.catch(function () { /* noop */ });
    } catch (e) { /* noop */ }
  }

  function fsUnavailable() {
    toast('无法进入全屏');
    Bridge.send('toast', { message: '无法进入全屏' });
  }
  function toggleFullscreen() { if (isFullscreen()) exitFullscreen(); else enterFullscreen(); }

  function onFullscreenChange() {
    var on = isFullscreen();
    if (on === state.fullscreen) return;
    state.fullscreen = on;
    el.stage.classList.toggle('fullscreen-on', on);
    el.fullscreenBtn.setAttribute('aria-label', on ? '退出全屏' : '全屏');
    Bridge.send('fullscreen-change', { value: on });
    sendState(true);
    wake();
    setTimeout(scheduleLayout, 200);
  }

  /* ---- 9. native messages ----------------------------------------------- */

  function handleLoad(p) {
    if (!p || typeof p !== 'object') return;

    var wasLive = state.isLive;
    var previousRoomId = state.roomId;
    teardownMedia();
    hideError();
    hidePreview();
    closePops();
    state.switching = false;
    state.loaded = false;
    state.viewerCount = 0;
    renderViewerCount();
    state.error = null;
    state.recoveries = 0;
    state.autoStarted = false;
    state.assist.key = null;
    state.assist.since = 0;
    state.assist.skipped = {};
    state.isLive = !!p.isLive;
    state.roomId = p.roomId == null ? null : num(p.roomId, null);
    // A reconnect of the same live room keeps its pinned SC history; every other
    // load (another room or back to VOD) starts with an empty dock.
    if (!(state.isLive && wasLive && state.roomId === previousRoomId)) LiveSuperChat.clear();

    state.kind = (typeof p.kind === 'string' && p.kind) ? p.kind : 'dash';
    state.url = (typeof p.url === 'string') ? p.url : '';
    state.audioUrl = (typeof p.audioUrl === 'string' && p.audioUrl) ? p.audioUrl : null;
    state.title = (typeof p.title === 'string') ? p.title : '';
    state.subtitle = (typeof p.subtitle === 'string') ? p.subtitle : '';
    state.poster = (typeof p.poster === 'string') ? p.poster : '';
    state.duration = Math.max(0, num(p.duration, 0));
    state.startTime = Math.max(0, num(p.startTime, 0));
    state.pendingStart = state.startTime;
    state.chapters = Array.isArray(p.chapters) ? p.chapters : [];
    state.heat = (p.heat && typeof p.heat === 'object') ? p.heat : null;
    state.storyboard = (p.storyboard && typeof p.storyboard === 'object') ? p.storyboard : null;

    state.qualities = [];
    if (Array.isArray(p.qualities)) {
      for (var i = 0; i < p.qualities.length; i++) {
        var q = p.qualities[i];
        if (!q) continue;
        state.qualities.push({ qn: num(q.qn, 0), desc: String(q.desc == null ? q.qn : q.desc) });
      }
    }
    state.qn = num(p.currentQn, 0);
    if (p.settings && typeof p.settings === 'object') applySettings(p.settings, true);

    el.title.textContent = state.title || '视频';
    el.subtitle.textContent = state.subtitle || '';
    el.stage.classList.toggle('is-live', state.isLive);
    revealLiveChrome(false);
    if (state.isLive) {
      if (idleTimer) { clearTimeout(idleTimer); idleTimer = 0; }
      el.stage.classList.remove('idle');
    } else {
      wake();
    }
    el.idleHint.hidden = true;
    if (state.poster) video.setAttribute('poster', state.poster);
    else video.removeAttribute('poster');

    state.danmakuList = Array.isArray(p.danmaku) ? p.danmaku : [];
    Danmaku.load(state.danmakuList);
    Danmaku.setEnabled(state.settings.danmaku.enabled);

    Heat.set(state.heat);
    renderTicks();
    renderQualities();
    renderSpeeds();
    updateDurationUI();
    updateAssistUI();

    state.volume = state.settings.volume;
    state.rate = state.isLive ? 1 : state.settings.speed;
    state.autoPlayPending = !!state.settings.autoPlay;
    try { video.playbackRate = state.rate; } catch (e) { /* noop */ }

    Danmaku.resize();
    scheduleLayout();
    updateVolumeUI();
    updateTransportUI();
    sendState(true);

    if (!state.url) { fail('缺少播放地址'); return; }
    setupSource();

    if (DEBUG) {
      log('load', {
        kind: state.kind, live: state.isLive, dur: state.duration,
        danmaku: state.danmakuList.length, chapters: state.chapters.length,
      });
    }
  }

  /* Danmaku and the storyboard are fetched next to the playurl call but must never hold
     playback up, so the host may push them a few seconds after the load message. */
  function appendDanmaku(list) {
    if (!Array.isArray(list) || !list.length) return;
    var merged = state.danmakuList.concat(list);
    merged.sort(function (a, b) { return num(a && a.time, 0) - num(b && b.time, 0); });
    state.danmakuList = merged;
    Danmaku.load(state.danmakuList);
    Danmaku.setEnabled(state.settings.danmaku.enabled);
    if (DEBUG) log('danmaku appended', list.length);
  }

  function setStoryboard(sb) {
    if (!sb || typeof sb !== 'object' || !Array.isArray(sb.images) || !sb.images.length) return;
    state.storyboard = sb;
    if (typeof renderTicks === 'function') renderTicks();
    if (DEBUG) log('storyboard set', sb.images.length);
  }

  function applySurface(p) {
    if (!p || typeof p !== 'object') return;
    var root = document.documentElement;
    var vars = { tl: '--surface-tl', tr: '--surface-tr', bottom: '--surface-bottom' };
    Object.keys(vars).forEach(function (k) {
      var v = p[k];
      if (typeof v === 'string' && /^#[0-9a-fA-F]{6}$/.test(v)) root.style.setProperty(vars[k], v);
    });
  }

  function handleCommand(name, value) {
    if (typeof name !== 'string') return;
    switch (name) {
      case 'play': play(); break;
      case 'pause': pause(); break;
      case 'toggle': toggle(); break;
      case 'seek': seek(value); break;
      case 'volume':
        if (value && typeof value === 'object') setVolume(value.value); else setVolume(value);
        break;
      case 'mute':
        if (value && typeof value === 'object') setMuted(!!value.value);
        else setMuted(typeof value === 'boolean' ? value : undefined);
        break;
      case 'rate': setRate(value, true); break;
      case 'quality': requestQuality(value && typeof value === 'object' ? value.qn : value); break;
      case 'danmaku': {
        var on;
        if (value && typeof value === 'object') on = !!value.enabled;
        else if (typeof value === 'boolean') on = value;
        else on = !state.settings.danmaku.enabled;
        setDanmakuEnabled(on);
        break;
      }
      case 'theater': setTheater(typeof value === 'boolean' ? value : undefined); break;
      case 'danmaku-append':
        if (Array.isArray(value)) appendDanmaku(value);
        else if (value && Array.isArray(value.list)) appendDanmaku(value.list);
        break;
      case 'live-danmaku':
        if (Array.isArray(value)) Danmaku.pushLive(value);
        else if (value && Array.isArray(value.list)) Danmaku.pushLive(value.list);
        else if (value && typeof value === 'object') Danmaku.pushLive(value);
        break;
      case 'live-superchat': LiveSuperChat.push(value); break;
      // An audience refresh is passive: return before wake() so it never brings
      // back hidden controls. The chip lives in the topbar and fades with it.
      case 'viewer-count': setViewerCount(value); return;
      case 'storyboard': setStoryboard(value); break;
      case 'fullscreen':
        if (value === false) exitFullscreen();
        else if (value === true) enterFullscreen();
        else toggleFullscreen();
        break;
      default: log('unknown cmd', name);
    }
    wake();
  }

  function onNativeMessage(msg) {
    if (!msg || typeof msg !== 'object') return;
    if (msg.type === 'load') handleLoad(msg.payload || msg.data || null);
    else if (msg.type === 'cmd') {
      if (msg.name === 'surface-palette') applySurface(msg.value);
      else handleCommand(msg.name, msg.value);
    }
    else if (msg.type === 'settings') applySettings(msg.settings || null);
  }

  function sanitizeDanmaku(d) {
    var out = {};
    if (d.enabled !== undefined) out.enabled = !!d.enabled;
    if (d.opacity !== undefined) {
      var o = num(d.opacity, 0.9);
      out.opacity = clamp(o > 1 ? o / 100 : o, 0.05, 1);
    }
    if (d.fontSize !== undefined) out.fontSize = clamp(num(d.fontSize, 25), 12, 40);
    if (d.speed !== undefined) out.speed = clamp(num(d.speed, 6), 1, 10);
    if (d.density !== undefined) out.density = clamp(num(d.density, 75), 0, 100);
    if (d.area !== undefined) out.area = clamp(num(d.area, 60), 10, 100);
    if (d.stroke !== undefined) out.stroke = clamp(num(d.stroke, 1), 0, 4);
    ['showScroll', 'showTop', 'showBottom', 'bold', 'mergeSame'].forEach(function (k) {
      if (d[k] !== undefined) out[k] = !!d[k];
    });
    return out;
  }

  function sanitizeAssist(a) {
    var out = {};
    ['enabled', 'autoSkipOp', 'autoSkipEd', 'showButton', 'useChapters'].forEach(function (k) {
      if (a[k] !== undefined) out[k] = !!a[k];
    });
    if (a.minVotes !== undefined) out.minVotes = clamp(num(a.minVotes, 0), 0, 100);
    return out;
  }

  function applySettings(s) {
    if (!s || typeof s !== 'object') return;
    var st = state.settings;

    if (s.volume !== undefined) {
      var v = num(s.volume, st.volume);
      st.volume = clamp(v > 1 ? v / 100 : v, 0, 1);
    }
    if (s.speed !== undefined) st.speed = clamp(num(s.speed, st.speed), 0.25, 4);
    if (s.autoPlay !== undefined) st.autoPlay = !!s.autoPlay;
    if (s.skipOpEd !== undefined) st.skipOpEd = !!s.skipOpEd;
    if (s.roundedCorners !== undefined) st.roundedCorners = !!s.roundedCorners;
    if (s.muted !== undefined) st.muted = !!s.muted;
    if (s.danmaku && typeof s.danmaku === 'object') Object.assign(st.danmaku, sanitizeDanmaku(s.danmaku));
    if (s.assist && typeof s.assist === 'object') Object.assign(st.assist, sanitizeAssist(s.assist));

    state.volume = st.volume;
    state.rate = state.isLive ? 1 : st.speed;
    el.stage.classList.toggle('no-round', !st.roundedCorners);

    try { video.volume = st.volume; } catch (e) { /* noop */ }
    if (s.muted !== undefined) { try { video.muted = st.muted; } catch (e) { /* noop */ } }
    if (state.loaded && s.speed !== undefined) {
      try { video.playbackRate = state.isLive ? 1 : st.speed; } catch (e) { /* noop */ }
    }

    Danmaku.refresh();
    Danmaku.setEnabled(st.danmaku.enabled);
    syncDmControls();
    updateVolumeUI();
    updateRateUI();
    renderSpeeds();
    renderQualities();
    updateAssistUI();
    scheduleLayout();
  }

  /* ---- 10. ui ------------------------------------------------------------ */

  var lastCurLabel = '', lastBufPct = -1, lastPct = -1;

  function paintProgress(t, d) {
    if (state.isLive) return;
    var pct = d > 0 ? clamp(t / d, 0, 1) * 100 : 0;
    if (Math.abs(pct - lastPct) > 0.02) {
      el.playedFill.style.width = pct.toFixed(3) + '%';
      el.seekThumb.style.left = pct.toFixed(3) + '%';
      el.seekArea.setAttribute('aria-valuenow', String(Math.round(pct)));
      lastPct = pct;
    }
    var label = fmtTime(t);
    if (label !== lastCurLabel) { el.curTime.textContent = label; lastCurLabel = label; }
    var b = bufferedEnd();
    var bp = d > 0 ? clamp(b / d, 0, 1) * 100 : 0;
    if (Math.abs(bp - lastBufPct) > 0.15) { el.bufferedFill.style.width = bp.toFixed(3) + '%'; lastBufPct = bp; }
    state.buffered = b;
  }

  function updateDurationUI() {
    if (state.isLive) {
      el.durTime.textContent = '直播中';
      el.seekArea.setAttribute('aria-valuemax', '100');
      return;
    }
    var d = mediaDuration();
    el.durTime.textContent = d > 0 ? fmtTime(d) : '00:00';
    el.seekArea.setAttribute('aria-valuemax', '100');
  }

  function updateTransportUI() {
    var playing = !video.paused && !video.ended;
    state.playing = playing;
    el.playBtn.dataset.state = playing ? 'pause' : 'play';
    el.playBtn.setAttribute('aria-label', playing ? '暂停' : '播放');
    el.stage.classList.toggle('is-playing', playing);
    showCenterPlay(!playing && state.loaded && !state.error);
  }

  function showCenterPlay(on) {
    el.centerPlay.classList.toggle('show', !!on);
    el.centerPlay.setAttribute('aria-hidden', String(!on));
    el.centerPlay.setAttribute('aria-label', video.paused ? '播放' : '暂停');
  }

  function setBuffering(on, text) {
    state.buffering = !!on;
    if (on) {
      if (text) el.loadingText.textContent = text;
      el.loading.hidden = false;
      if (!video.paused) armStallWatchdog();
    } else {
      el.loading.hidden = true;
      clearStallWatchdog();
    }
  }

  function fail(message) {
    var msg = message || '播放失败';
    state.error = msg;
    state.buffering = false;
    el.loading.hidden = true;
    clearStallWatchdog();
    el.errorMsg.textContent = msg;
    el.errorOverlay.hidden = false;
    showCenterPlay(false);
    Bridge.send('error', { message: msg });
    wake();
    if (DEBUG) log('error', msg);
  }

  function hideError() { state.error = null; el.errorOverlay.hidden = true; }

  function retry() {
    if (!state.url) { fail('缺少播放地址'); return; }
    var at = isFinite(video.currentTime) ? video.currentTime : state.startTime;
    var wasPlaying = !video.paused;
    hideError();
    teardownMedia();
    state.loaded = false;
    state.pendingStart = Math.max(0, at);
    state.autoPlayPending = wasPlaying || !!state.settings.autoPlay;
    state.autoStarted = false;
    if (state.switching) { state.switching = false; el.loadingText.textContent = '加载中…'; }
    Danmaku.seekTo(Math.max(0, at));
    setBuffering(true, '重新连接…');
    setupSource();
  }

  function updateVolumeUI() {
    var muted = !!video.muted;
    var v = muted ? 0 : (isFinite(video.volume) ? video.volume : state.volume);
    var pct = Math.round(clamp(v, 0, 1) * 100);
    if (el.volRange.value !== String(pct)) el.volRange.value = String(pct);
    el.volRange.style.setProperty('--fill', pct + '%');
    el.volTip.textContent = pct + '%';
    el.muteBtn.classList.toggle('muted', muted || pct === 0);
    el.muteBtn.setAttribute('aria-label', muted ? '取消静音' : '静音');
    el.muteBtn.setAttribute('aria-pressed', String(muted));
  }

  function updateRateUI() { el.settingsBtn.title = '播放设置 · ' + rateLabel(state.rate) + 'x'; }

  function syncDmControls() {
    var d = state.settings.danmaku;
    el.dmEnabled.setAttribute('aria-checked', String(!!d.enabled));
    el.dmBtn.classList.toggle('on', !!d.enabled);
    el.dmBtn.classList.toggle('off', !d.enabled);
    el.dmBtn.setAttribute('aria-pressed', String(!!d.enabled));

    var op = Math.round(d.opacity * 100);
    el.dmOpacity.value = String(op);
    el.dmOpacity.style.setProperty('--fill', op + '%');
    el.dmOpacityVal.textContent = op + '%';

    el.dmSize.value = String(Math.round(d.fontSize));
    el.dmSize.style.setProperty('--fill', Math.round(((d.fontSize - 12) / 28) * 100) + '%');
    el.dmSizeVal.textContent = String(Math.round(d.fontSize));

    el.dmSpeed.value = String(Math.round(d.speed));
    el.dmSpeed.style.setProperty('--fill', Math.round(((d.speed - 1) / 9) * 100) + '%');
    el.dmSpeedVal.textContent = String(Math.round(d.speed));
  }

  function renderSpeeds() {
    if (!el.speedList) return;
    el.speedList.textContent = '';
    if (state.isLive) return;
    SPEEDS.forEach(function (s) {
      var active = Math.abs(state.rate - s) < 0.01;
      var b = document.createElement('button');
      b.type = 'button';
      b.className = 'opt' + (active ? ' active' : '');
      b.textContent = rateLabel(s) + 'x';
      b.setAttribute('aria-pressed', String(active));
      b.addEventListener('click', function () { setRate(s, true); closePops(); wake(); });
      el.speedList.appendChild(b);
    });
  }

  function renderQualities() {
    if (!el.qualityList) return;
    el.qualityList.textContent = '';
    var has = state.qualities.length > 0;
    el.qualityNote.hidden = has;
    var currentDesc = '';
    state.qualities.forEach(function (q) {
      var active = q.qn === state.qn;
      if (active) currentDesc = q.desc;
      var b = document.createElement('button');
      b.type = 'button';
      b.className = 'opt' + (active ? ' active' : '');
      b.setAttribute('aria-pressed', String(active));
      var label = document.createElement('span');
      label.textContent = q.desc || ('画质 ' + q.qn);
      var tag = document.createElement('span');
      tag.className = 'opt-qn';
      tag.textContent = String(q.qn);
      b.appendChild(label);
      b.appendChild(tag);
      b.insertAdjacentHTML('beforeend', CHECK_SVG);
      b.addEventListener('click', function () { requestQuality(q.qn); });
      el.qualityList.appendChild(b);
    });
    el.qualityHint.textContent = currentDesc || '';
  }

  function renderTicks() {
    el.ticks.textContent = '';
    var d = mediaDuration();
    if (state.isLive || !(d > 0)) return;
    var seen = {};
    state.chapters.forEach(function (c) {
      if (!c) return;
      var type = num(c.type, 0);
      if (type !== 1 && type !== 2) return;
      var from = num(c.from, 0);
      if (!(from > 0) || from >= d) return;
      var key = Math.round(from * 10);
      if (seen[key]) return;
      seen[key] = 1;
      var tick = document.createElement('i');
      tick.className = 'tick';
      tick.style.left = (from / d * 100).toFixed(3) + '%';
      el.ticks.appendChild(tick);
    });
  }

  function toast(message, ms) {
    if (!el.toasts) return;
    var d = document.createElement('div');
    d.className = 'toast';
    d.textContent = String(message == null ? '' : message);
    el.toasts.appendChild(d);
    requestAnimationFrame(function () { d.classList.add('in'); });
    setTimeout(function () {
      d.classList.remove('in');
      setTimeout(function () { if (d.parentNode) d.parentNode.removeChild(d); }, 220);
    }, ms || 1900);
    while (el.toasts.children.length > 3) {
      if (el.toasts.firstElementChild) el.toasts.removeChild(el.toasts.firstElementChild);
      else break;
    }
  }

  /* skip intro / outro ------------------------------------------------------ */

  function chapterAt(t) {
    var list = state.chapters;
    if (!Array.isArray(list) || !list.length) return null;
    for (var i = 0; i < list.length; i++) {
      var c = list[i];
      if (!c) continue;
      var from = num(c.from, NaN), to = num(c.to, NaN);
      if (!isFinite(from) || !isFinite(to)) continue;
      if (t >= from && t < to) {
        return { from: from, to: to, type: num(c.type, 0), content: c.content ? String(c.content) : '' };
      }
    }
    return null;
  }

  function updateAssistUI() {
    var ch = chapterAt(video.currentTime || 0);
    if (!ch || (ch.type !== 1 && ch.type !== 2)) hidePill(); else showPillFor(ch);
  }

  function showPillFor(ch) {
    if (!state.settings.assist.showButton) { hidePill(); return; }
    var t = video.currentTime || 0;
    el.skipLabel.textContent = ch.type === 1
      ? '跳过片头 ' + fmtTime(Math.ceil(Math.max(0, ch.to - t)))
      : '跳过片尾';
    el.skipPill.dataset.type = String(ch.type);
    el.skipPill.classList.add('show');
    el.skipPill.setAttribute('aria-hidden', 'false');
  }

  function hidePill() {
    el.skipPill.classList.remove('show');
    el.skipPill.setAttribute('aria-hidden', 'true');
  }

  function chapterKey(ch) { return ch.type + ':' + ch.from.toFixed(2) + ':' + ch.to.toFixed(2); }

  var assistTickAt = 0;

  function updateAssist(t) {
    var st = state.settings;
    if (!st.skipOpEd || !st.assist.enabled) { hidePill(); state.assist.key = null; return; }
    var ch = chapterAt(t);
    if (!ch || (ch.type !== 1 && ch.type !== 2)) { hidePill(); state.assist.key = null; return; }

    var key = chapterKey(ch);
    if (state.assist.key !== key) { state.assist.key = key; state.assist.since = t; }
    showPillFor(ch);

    /* auto-skip fires at most once per chapter range, one second in */
    var auto = (ch.type === 1) ? !!st.assist.autoSkipOp : !!st.assist.autoSkipEd;
    if (!auto || state.assist.skipped[key]) return;
    if (t - state.assist.since < 1) return;
    state.assist.skipped[key] = true;
    commitSeek(ch.to);
    hidePill();
    toast(ch.type === 1 ? '已自动跳过片头' : '已自动跳过片尾');
  }

  /* idle chrome ------------------------------------------------------------- */

  var idleTimer = 0;
  var liveChromeRevealed = false;

  function anyPopoverOpen() {
    return (el.settingsPop && el.settingsPop.classList.contains('open')) ||
      (el.dmPop && el.dmPop.classList.contains('open'));
  }

  function wake() {
    /* Live rooms drive the bottom toolbar from pointer proximity instead of
       transient activity. Incoming danmaku must not wake it, and it should
       stay hidden while the pointer is elsewhere in the picture. */
    if (state.isLive) return;
    el.stage.classList.remove('idle');
    if (idleTimer) clearTimeout(idleTimer);
    idleTimer = setTimeout(maybeIdle, 2500);
  }

  function renderViewerCount() {
    if (!el.viewerCount) return;
    var count = (state.loaded && !state.isLive) ? state.viewerCount : 0;
    el.viewerCount.textContent = count > 0 ? count + '人正在看' : '';
    el.viewerCount.hidden = count <= 0;
  }

  function setViewerCount(value) {
    var raw = (value && typeof value === 'object')
      ? (value.total != null ? value.total : value.count) : value;
    var count = (typeof raw === 'number' || typeof raw === 'string') ? Number(raw) : NaN;
    state.viewerCount = (isFinite(count) && count > 0) ? Math.floor(count) : 0;
    renderViewerCount();
  }

  function maybeIdle() {
    idleTimer = 0;
    if (!state.loaded || state.isLive || video.paused || state.seeking || anyPopoverOpen()) return;
    if (el.controls.matches && el.controls.matches(':hover')) { idleTimer = setTimeout(maybeIdle, 1500); return; }
    if (el.volWrap.matches && el.volWrap.matches(':hover')) { idleTimer = setTimeout(maybeIdle, 900); return; }
    el.stage.classList.add('idle');
  }

  /* A small reach from the bottom edge reveals the live toolbar. The slightly
     wider release zone (once visible) avoids flicker at the boundary. Controls
     themselves and any popover opened from them also keep it awake, so moving
     up into a menu never makes the toolbar disappear under the pointer. */
  function pointerNearLiveControls(clientY) {
    var rect = el.frame.getBoundingClientRect();
    if (!rect.height) return false;
    var reach = clamp(rect.height * 0.18, 76, 118) + (liveChromeRevealed ? 12 : 0);
    return clientY >= rect.top && clientY <= rect.bottom && clientY >= rect.bottom - reach;
  }

  function revealLiveChrome(show) {
    var on = !!show && state.isLive;
    el.stage.classList.toggle('live-chrome-away', state.isLive && !on);
    if (!on) {
      closePops();
      if (el.volWrap) el.volWrap.classList.remove('open');
    }
    liveChromeRevealed = on;
  }

  function syncLiveChrome(e) {
    if (!state.isLive || !e) return;
    var onOverlay = e.target && e.target.closest && e.target.closest('.controls, .popover');
    revealLiveChrome(!!onOverlay || pointerNearLiveControls(e.clientY));
  }

  function openPop(which) {
    if (which === 'settings' && state.isLive) return;
    var pop = which === 'settings' ? el.settingsPop : el.dmPop;
    var btn = which === 'settings' ? el.settingsBtn : el.dmSettingsBtn;
    var willOpen = !pop.classList.contains('open');
    closePops();
    if (!willOpen) return;
    if (which === 'settings') { renderSpeeds(); renderQualities(); } else syncDmControls();
    pop.classList.add('open');
    pop.setAttribute('aria-hidden', 'false');
    btn.setAttribute('aria-expanded', 'true');
    wake();
  }

  function closePops() {
    [el.settingsPop, el.dmPop].forEach(function (p) {
      if (!p) return;
      p.classList.remove('open');
      p.setAttribute('aria-hidden', 'true');
    });
    if (el.settingsBtn) el.settingsBtn.setAttribute('aria-expanded', 'false');
    if (el.dmSettingsBtn) el.dmSettingsBtn.setAttribute('aria-expanded', 'false');
  }

  var layoutRaf = 0;

  function scheduleLayout() {
    if (layoutRaf) return;
    layoutRaf = requestAnimationFrame(function () {
      layoutRaf = 0;
      Danmaku.resize();
      Heat.draw();
    });
  }

  /* ---- 11. transport state out ------------------------------------------ */

  var lastStateAt = 0, stateTimer = 0;

  function snapshotState() {
    return {
      playing: !video.paused && !video.ended && video.readyState > 2,
      time: round3(video.currentTime || 0),
      duration: round3(mediaDuration()),
      buffered: round3(bufferedEnd()),
      volume: round3(video.volume),
      muted: !!video.muted,
      rate: round3(video.playbackRate || 1),
      qn: state.qn,
      theater: state.theater,
      fullscreen: state.fullscreen,
    };
  }

  function sendState(force) {
    var t = nowMs();
    if (!force && t - lastStateAt < 260) {
      if (!stateTimer) {
        stateTimer = setTimeout(function () { stateTimer = 0; sendState(true); }, 260);
      }
      return;
    }
    lastStateAt = t;
    if (stateTimer) { clearTimeout(stateTimer); stateTimer = 0; }
    Bridge.send('state', snapshotState());
  }

  var lastBeatAt = 0;

  function heartbeat(t, d) {
    var n = nowMs();
    if (n - lastBeatAt < 5000) return;
    if (video.paused || !state.loaded) return;
    lastBeatAt = n;
    Bridge.send('progress', { time: round3(t), duration: round3(d) });
  }

  /* ---- 12. video events -------------------------------------------------- */

  function onMeta() {
    state.loaded = true;
    renderViewerCount();
    hideError();
    if (isFinite(video.duration) && video.duration > 0) state.duration = video.duration;
    updateDurationUI();
    renderTicks();
    if (state.pendingStart > 0.2) {
      var d = mediaDuration();
      var target = d > 0 ? Math.min(state.pendingStart, Math.max(0, d - 0.15)) : state.pendingStart;
      try { video.currentTime = target; } catch (e) { /* noop */ }
      state.pendingStart = 0;
    }
    try { video.volume = state.settings.volume; } catch (e) { /* noop */ }
    try { video.muted = !!state.settings.muted; } catch (e) { /* noop */ }
    try { video.playbackRate = state.rate; } catch (e) { /* noop */ }
    Danmaku.resize();
    setBuffering(false);
    updateTransportUI();
    updateVolumeUI();
    maybeAutoStart();
    sendState(true);
    Heat.draw();
  }

  function onPlay() {
    state.playing = true;
    state.autoStarted = true;
    updateTransportUI();
    setBuffering(false);
    sendState(true);
    wake();
  }

  function onPause() {
    state.playing = false;
    updateTransportUI();
    updateVolumeUI();
    sendState(true);
    wake();
  }

  function onEnded() {
    state.playing = false;
    updateTransportUI();
    showCenterPlay(true);
    Bridge.send('ended');
    sendState(true);
    hidePill();
    wake();
  }

  function onVideoError() {
    if (!state.url) return;
    var since = state.teardownAt ? nowMs() - state.teardownAt : 1e9;
    if (since < 600) {
      /* the error may belong to the source we just discarded: re-check once the switch settles */
      clearTimeout(errorRecheck);
      errorRecheck = setTimeout(function () {
        var e = video.error;
        if (e && state.url) fail(MEDIA_ERRORS[e.code] || '视频播放出错');
      }, 620 - since);
      return;
    }
    var err = video.error;
    fail((err && MEDIA_ERRORS[err.code]) ? MEDIA_ERRORS[err.code] : '视频播放出错');
  }

  function bindVideo() {
    video.addEventListener('loadedmetadata', onMeta);
    video.addEventListener('durationchange', function () {
      if (isFinite(video.duration) && video.duration > 0) state.duration = video.duration;
      updateDurationUI();
      renderTicks();
      Heat.draw();
    });
    video.addEventListener('play', onPlay);
    video.addEventListener('pause', onPause);
    video.addEventListener('ended', onEnded);
    video.addEventListener('error', onVideoError);
    video.addEventListener('waiting', function () { setBuffering(true); });
    video.addEventListener('stalled', function () { setBuffering(true); });
    video.addEventListener('canplay', function () {
      setBuffering(false);
      if (state.autoPlayPending) maybeAutoStart();
    });
    video.addEventListener('playing', function () { setBuffering(false); clearStallWatchdog(); });
    video.addEventListener('seeking', function () { Danmaku.seekTo(video.currentTime || 0); });
    video.addEventListener('seeked', function () { Danmaku.seekTo(video.currentTime || 0); sendState(true); });
    video.addEventListener('volumechange', function () {
      state.volume = video.volume;
      state.muted = video.muted;
      updateVolumeUI();
      sendState();
    });
    video.addEventListener('ratechange', function () {
      state.rate = video.playbackRate || 1;
      updateRateUI();
      sendState();
    });
    video.addEventListener('resize', scheduleLayout);
    video.addEventListener('loadeddata', function () { setBuffering(false); });
  }

  /* ---- 13. controls ------------------------------------------------------ */

  var lastDragSeekAt = 0;

  function ratioFromClientX(clientX) {
    var rect = el.track.getBoundingClientRect();
    if (!rect.width) return 0;
    return clamp((clientX - rect.left) / rect.width, 0, 1);
  }

  function onSeekDown(e) {
    if (state.isLive || !state.loaded) return;
    if (typeof e.button === 'number' && e.button !== 0) return;
    state.seeking = true;
    el.stage.classList.add('seeking');
    try { el.seekArea.setPointerCapture(e.pointerId); } catch (err) { /* noop */ }
    onSeekMove(e);
    e.preventDefault();
  }

  function onSeekMove(e) {
    if (state.isLive) return;
    var d = mediaDuration();
    if (!(d > 0)) return;
    var t = ratioFromClientX(e.clientX) * d;
    if (state.seeking) {
      state.seekTarget = t;
      paintProgress(t, d);
      Danmaku.seekTo(t);
      var n = nowMs();
      if (n - lastDragSeekAt > 110) {
        lastDragSeekAt = n;
        try { video.currentTime = t; } catch (err) { /* noop */ }
      }
    }
    updatePreview(e.clientX, t);
  }

  function onSeekUp(e) {
    if (!state.seeking) return;
    state.seeking = false;
    el.stage.classList.remove('seeking');
    try { el.seekArea.releasePointerCapture(e.pointerId); } catch (err) { /* noop */ }
    var t = state.seekTarget;
    state.seekTarget = null;
    if (isFinite(t)) commitSeek(t);
    hidePreview();
    sendState(true);
    wake();
  }

  function bindSeek() {
    el.seekArea.addEventListener('pointerdown', onSeekDown);
    el.seekArea.addEventListener('pointermove', onSeekMove);
    el.seekArea.addEventListener('pointerup', onSeekUp);
    el.seekArea.addEventListener('pointercancel', onSeekUp);
    el.seekArea.addEventListener('pointerleave', function () { if (!state.seeking) hidePreview(); });
  }

  var dmSendTimer = 0;

  function queueDanmakuSettings() {
    if (dmSendTimer) return;
    dmSendTimer = setTimeout(function () {
      dmSendTimer = 0;
      Bridge.send('danmaku-settings', { settings: cloneDanmaku() });
    }, 240);
  }

  function bindControls() {
    el.playBtn.addEventListener('click', function () { toggle(); wake(); });
    el.centerPlay.addEventListener('click', function () { toggle(); wake(); });
    el.muteBtn.addEventListener('click', function () { setMuted(); wake(); });

    el.volRange.addEventListener('input', function () { setVolume(num(el.volRange.value, 0) / 100); });
    el.volWrap.addEventListener('pointerenter', function () { el.volWrap.classList.add('open'); });
    el.volWrap.addEventListener('pointerleave', function () { el.volWrap.classList.remove('open'); });

    el.dmBtn.addEventListener('click', function () {
      setDanmakuEnabled(!state.settings.danmaku.enabled);
      wake();
    });
    el.dmSettingsBtn.addEventListener('click', function (e) { e.stopPropagation(); openPop('dm'); });
    el.settingsBtn.addEventListener('click', function (e) { e.stopPropagation(); openPop('settings'); });

    el.theaterBtn.addEventListener('click', function () { setTheater(); });
    el.fullscreenBtn.addEventListener('click', function () { toggleFullscreen(); });
    el.retryBtn.addEventListener('click', function () { retry(); });

    el.skipPill.addEventListener('click', function () {
      var ch = chapterAt(video.currentTime || 0);
      if (!ch) return;
      state.assist.skipped[chapterKey(ch)] = true;
      commitSeek(ch.to);
      hidePill();
      wake();
    });

    el.dmEnabled.addEventListener('click', function () {
      setDanmakuEnabled(!state.settings.danmaku.enabled);
      syncDmControls();
    });

    el.dmOpacity.addEventListener('input', function () {
      var v = clamp(num(el.dmOpacity.value, 90), 10, 100);
      state.settings.danmaku.opacity = v / 100;
      el.dmOpacity.style.setProperty('--fill', v + '%');
      el.dmOpacityVal.textContent = v + '%';
      Danmaku.refresh();
      queueDanmakuSettings();
    });
    el.dmSize.addEventListener('input', function () {
      var v = clamp(num(el.dmSize.value, 25), 12, 40);
      state.settings.danmaku.fontSize = v;
      el.dmSize.style.setProperty('--fill', Math.round(((v - 12) / 28) * 100) + '%');
      el.dmSizeVal.textContent = String(v);
      Danmaku.refresh();
      queueDanmakuSettings();
    });
    el.dmSpeed.addEventListener('input', function () {
      var v = clamp(num(el.dmSpeed.value, 6), 1, 10);
      state.settings.danmaku.speed = v;
      el.dmSpeed.style.setProperty('--fill', Math.round(((v - 1) / 9) * 100) + '%');
      el.dmSpeedVal.textContent = String(v);
      Danmaku.refresh();
      queueDanmakuSettings();
    });

    el.dmMore.addEventListener('click', function () {
      Bridge.send('open-danmaku-settings');
      closePops();
    });

    el.frame.addEventListener('click', function (e) {
      var t = e.target;
      if (t && t.closest && t.closest('.controls, .popover, .center-play, .skip-pill, .error-overlay, .loading')) return;
      if (anyPopoverOpen()) { closePops(); return; }
      if (!state.loaded) return;
      toggle();
      wake();
    });

    document.addEventListener('pointerdown', function (e) {
      if (!anyPopoverOpen()) return;
      var t = e.target;
      if (t && t.closest && (t.closest('.popover') || t.closest('#settings-btn') || t.closest('#dm-settings-btn'))) return;
      closePops();
    }, true);

    el.frame.addEventListener('pointermove', function (e) {
      if (state.isLive) syncLiveChrome(e);
      else wake();
    });
    el.frame.addEventListener('pointerleave', function () {
      if (!state.seeking) hidePreview();
      if (state.isLive) revealLiveChrome(false);
    });
    el.controls.addEventListener('pointermove', wake);
  }

  /* ---- 14. keyboard ------------------------------------------------------ */

  function isTypingTarget(t) {
    if (!t) return false;
    if (t.isContentEditable) return true;
    var tag = (t.tagName || '').toUpperCase();
    return tag === 'INPUT' || tag === 'TEXTAREA' || tag === 'SELECT';
  }

  function bindKeyboard() {
    document.addEventListener('keydown', function (e) {
      if (e.defaultPrevented) return;
      if (e.metaKey || e.ctrlKey || e.altKey) return;
      if (isTypingTarget(e.target)) return;
      if (state.isLive && (e.key === '[' || e.key === ']')) return;

      var handled = true;
      switch (e.key) {
        case ' ': case 'k': case 'K': toggle(); break;
        case 'ArrowLeft': seekBy(-5); break;
        case 'ArrowRight': seekBy(5); break;
        case 'ArrowUp': setVolume((video.muted ? 0 : video.volume) + 0.05); break;
        case 'ArrowDown': setVolume((video.muted ? 0 : video.volume) - 0.05); break;
        case 'm': case 'M': setMuted(); break;
        case 'f': case 'F': toggleFullscreen(); break;
        case 't': case 'T': setTheater(); break;
        case 'd': case 'D': setDanmakuEnabled(!state.settings.danmaku.enabled); break;
        case '[': stepRate(1); break;   /* SPEEDS is descending: +1 = slower */
        case ']': stepRate(-1); break;  /* faster */
        case 'Escape':
          if (anyPopoverOpen()) closePops();
          else if (isFullscreen()) exitFullscreen();
          break;
        default: handled = false;
      }
      if (handled) { e.preventDefault(); wake(); }
    });
  }

  /* ---- 15. boot / public api -------------------------------------------- */

  var rafId = 0;

  function loop() {
    rafId = requestAnimationFrame(loop);
    var t = video.currentTime || 0;
    if (!state.loaded) { Danmaku.tick(t, false); return; }
    var d = mediaDuration();
    if (!state.isLive && d > 0 && !state.seeking) paintProgress(t, d);
    var n = nowMs();
    if (n - assistTickAt > 200) { assistTickAt = n; updateAssist(t); }
    Danmaku.tick(t, !video.paused && !state.seeking);
    heartbeat(t, d);
  }

  function destroy() {
    if (rafId) { cancelAnimationFrame(rafId); rafId = 0; }
    clearStallWatchdog();
    teardownMedia();
    Danmaku.clear();
    LiveSuperChat.clear();
    state.loaded = false;
    state.playing = false;
    state.viewerCount = 0;
    renderViewerCount();
    el.loading.hidden = true;
    showCenterPlay(false);
    hidePreview();
    closePops();
  }

  function bindWindow() {
    document.addEventListener('fullscreenchange', onFullscreenChange);
    document.addEventListener('webkitfullscreenchange', onFullscreenChange);

    if (window.ResizeObserver) {
      var ro = new ResizeObserver(function () { scheduleLayout(); });
      ro.observe(el.frame);
      ro.observe(el.seekArea);
    } else {
      window.addEventListener('resize', scheduleLayout);
    }

    window.addEventListener('resize', function () { scheduleLayout(); sendState(); });

    document.addEventListener('visibilitychange', function () { if (document.hidden) sendState(true); });

    window.addEventListener('beforeunload', function () { Bridge.send('state', snapshotState()); });
  }

  function boot() {
    bindVideo();
    bindSeek();
    bindControls();
    bindKeyboard();
    bindWindow();
    Bridge.on(onNativeMessage);

    /* keep the initial chrome in sync with the received/persisted settings */
    try { video.volume = state.settings.volume; } catch (e) { /* noop */ }
    try { video.muted = !!state.settings.muted; } catch (e) { /* noop */ }

    Danmaku.resize();
    Danmaku.setEnabled(state.settings.danmaku.enabled);
    syncDmControls();
    updateVolumeUI();
    updateRateUI();
    updateTransportUI();
    renderSpeeds();
    renderQualities();
    renderTicks();
    el.stage.classList.toggle('no-round', !state.settings.roundedCorners);
    if (!Bridge.available) {
      el.idleHint.hidden = false;
      el.title.textContent = 'BiliAwA ' + Object.keys(window).filter(function (k) { return /awa|web|chrome|bridge/i.test(k); }).join(',');
    }

    rafId = requestAnimationFrame(loop);
    wake();
    Bridge.send('ready');
    if (DEBUG) log('ready (bridge=' + Bridge.available + ')');
  }

  window.player = {
    play: play,
    pause: pause,
    seek: seek,
    setVolume: setVolume,
    setRate: setRate,
    setQn: requestQuality,
    setDanmakuEnabled: setDanmakuEnabled,
    pushLiveDanmaku: function (list) { Danmaku.pushLive(list); wake(); },
    pushLiveSuperChat: function (list) { LiveSuperChat.push(list); },
    /* extras for native EvaluateScript / debugging */
    toggle: toggle,
    setMuted: setMuted,
    setTheater: setTheater,
    load: handleLoad,
    command: handleCommand,
    getState: function () {
      return {
        playing: !video.paused,
        time: round3(video.currentTime || 0),
        duration: round3(mediaDuration()),
        volume: round3(video.volume),
        muted: !!video.muted,
        rate: round3(video.playbackRate || 1),
        qn: state.qn,
        kind: state.kind,
        theater: state.theater,
        fullscreen: state.fullscreen,
        danmaku: Danmaku.count(),
        superChat: LiveSuperChat.count(),
      };
    },
    destroy: destroy,
  };

  boot();
})();
