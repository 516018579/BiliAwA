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
  /* Quality ids that require a Bilibili Big Membership (大会员). */
  var VIP_QUALITIES = { 127: 1, 126: 1, 125: 1, 120: 1, 116: 1, 112: 1, 100: 1, 74: 1 };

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
      volume: 0.8, muted: false, speed: 1, autoPlay: true, skipOpEd: true, rememberTime: true, roundedCorners: true, motion: true,
      mirror: false, loopSingle: false, loopList: false, playMode: 'pause', aspectRatio: 'auto',
      playStrategy: 'default', volumeBalance: 'standard',
      superResolution: 'off', superResolutionModel: 'auto', superResolutionScale: 2, frameInterpolation: 'off', frameInterpolationFps: 120,
      hdr: false,
      danmaku: {
        enabled: true, opacity: 0.9, fontSize: 25, speed: 6, density: 75, area: 60,
        showScroll: true, showTop: true, showBottom: true, bold: false, stroke: 1.2, mergeSame: true,
        autoSimplify: false, thirdParty: false,
      },
      assist: {
        enabled: true, showButton: true, sponsorBlock: true, sponsorMarkers: true, danmakuSkip: true, danmakuAuto: false,
        sponsorCategories: [],
      },
      subtitle: {
        enabled: false, lan: '', bilingual: false, secondLan: '', fontScale: 100, opacity: 87,
        color: '16777215', shadow: 0, position: 'bottom-center', scale: true, bold: false, fade: false,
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
    kind: 'dash', url: '', audioUrl: null, title: '', subtitle: '', poster: '', cdnNode: '自动选择', cdnHost: '', bvid: '', aid: 0, page: 1, liveStart: 0,
    cdn: { currentKey: 'auto', currentLabel: '自动选择', nodes: [], results: [], testing: '', error: '', status: '', overseasOpen: false },
    duration: 0, qualities: [], qn: 0, chapters: [], sponsors: [], heat: null, storyboard: null,
    isLive: false, roomId: null, startTime: 0, pendingStart: 0, danmakuList: [], animeHint: false,
    // Super resolution / frame interpolation chosen from the play popover apply to the
    // current video only: they never go back to the host (global) settings and are
    // kept while the same video reloads (quality switch, retry, part reload).
    videoOverrides: null, videoOverrideKey: '',
    // True only after an explicit user pause; a live stream that pauses on its own
    // resumes automatically unless the viewer chose to pause it.
    liveUserPaused: false,

    loaded: false, playing: false, buffering: false, error: null, switching: false, quietLoad: false,
    viewerCount: 0, resumeSeekPending: false, retryScheduled: false, loadToken: 0,
    refreshPending: false, refreshTimer: 0, refreshResume: false,
    teardownAt: 0, recoveries: 0, liveAutoRecovering: false, liveRefreshPending: false, codecFallbackPending: false,
    liveRefreshTimer: 0, liveRetryTimer: 0,
    autoStarted: false, autoPlayPending: false, startedAt: 0,

    volume: 0.8, muted: false, rate: 1, buffered: 0,
    theater: false, fullscreen: false, seeking: false, seekTarget: null, sidebarCollapsed: false,
    assist: { key: null, since: 0, skipped: {}, active: null, undo: null },
    dmSkip: { seen: {}, pending: null },
  };

  var media = { dash: null, flv: null, hls: false, hlsJs: null };

  /* ---- 3. dom ----------------------------------------------------------- */

  var el = {
    stage: $('stage'), frame: $('frame'), video: $('video'), danmaku: $('danmaku'),
    topbar: $('topbar'), title: $('title'), subtitle: $('subtitle'), viewerCount: $('viewer-count'),
    viewerCountText: $('viewer-count-text'),
    centerPlay: $('center-play'), idleHint: $('idle-hint'), sideToggle: $('side-toggle'),
    loading: $('loading'), loadingText: $('loading-text'), loadingSpeed: $('loading-speed'),
    boot: $('player-boot'), bootText: $('player-boot-text'), bootSpeed: $('boot-speed'),
    errorOverlay: $('error-overlay'), errorMsg: $('error-msg'), retryBtn: $('retry-btn'),
    skipPill: $('skip-pill'), skipLabel: $('skip-label'), toasts: $('toasts'),
    skipUndo: $('skip-undo'), skipUndoLabel: $('skip-undo-label'), skipUndoCount: $('skip-undo-count'),

    controls: $('controls'), seekArea: $('seek-area'), track: $('track'), heat: $('heat'),
    bufferedFill: $('buffered-fill'), playedFill: $('played-fill'), ticks: $('ticks'), sponsorMarks: $('sponsor-marks'),
    idleProgressPlayed: $('idle-progress-played'),
    chapterRow: $('chapter-row'), chapterLabels: $('chapter-labels'), chapterBtn: $('chapter-menu-btn'), chapterPop: $('chapter-pop'),
    seekThumb: $('seek-thumb'),
    preview: $('preview'), previewImg: $('preview-img'),
    previewTime: $('preview-time'), previewChapter: $('preview-chapter'),
    previewSponsor: $('preview-sponsor'), previewSponsorText: $('preview-sponsor-text'), previewSponsorDot: $('preview-sponsor-dot'),

    playBtn: $('play-btn'), curTime: $('cur-time'), durTime: $('dur-time'),
    volWrap: $('vol-wrap'), muteBtn: $('mute-btn'), volRange: $('vol-range'), volTip: $('vol-tip'),
    controlTip: $('control-tip'),
    refreshCover: $('live-refresh-cover'),
    dmSendBtn: $('dm-send-btn'), dmSendComposer: $('dm-composer'), dmSendPop: $('dm-send-pop'), dmSendInput: $('dm-send-input'),
    dmSendPreview: $('dm-send-preview'), dmSendStatus: $('dm-send-status'),
    dmSendSubmit: $('dm-send-submit'),
    dmSendModes: Array.prototype.slice.call(document.querySelectorAll('#dm-send-pop [data-dm-mode]')),
    dmSendSizes: Array.prototype.slice.call(document.querySelectorAll('#dm-send-pop [data-dm-size]')),
    dmSendColors: Array.prototype.slice.call(document.querySelectorAll('#dm-send-pop [data-dm-color]')),

    dmBtn: $('dm-btn'), dmSettingsBtn: $('dm-settings-btn'),
    qualityBtn: $('quality-btn'), rateBtn: $('rate-btn'), hdrBtn: $('hdr-btn'), playSettingsBtn: $('play-settings-btn'),
    theaterBtn: $('theater-btn'), fullscreenBtn: $('fullscreen-btn'),

    qualityPop: $('quality-pop'), ratePop: $('rate-pop'), speedList: $('speed-list'),
    playSettingsPop: $('play-settings-pop'),
    setAutoplay: $('set-autoplay'), setMirror: $('set-mirror'), setLoopSingle: $('set-loop-single'),
    setLoopList: $('set-loop-list'), setRounded: $('set-rounded'),
    playAdvanced: $('play-advanced'), playMoreSettings: $('play-more-settings'), playMoreLabel: $('play-more-label'),
    playCdnNode: $('play-cdn-node'), playCdnNodeLabel: $('play-cdn-node-label'),
    playCdnPanel: $('play-cdn-panel'), playCdnCurrent: $('play-cdn-current'),
    playCdnList: $('play-cdn-list'), playCdnNote: $('play-cdn-note'),
    playCdnBack: $('play-cdn-back'),
    playCdnTestDomestic: $('play-cdn-test-domestic'), playCdnTestOverseas: $('play-cdn-test-overseas'),
    qualityList: $('quality-list'), qualityNote: $('quality-note'),

    dmPop: $('dm-pop'), dmEnabled: $('dm-enabled'),
    dmOpacity: $('dm-opacity'), dmOpacityVal: $('dm-opacity-val'),
    dmSize: $('dm-size'), dmSizeVal: $('dm-size-val'),
    dmSpeed: $('dm-speed'), dmSpeedVal: $('dm-speed-val'), dmMore: $('dm-more'),
    dmMoreLabel: $('dm-more-label'), dmAdvanced: $('dm-advanced'),
    dmDensity: $('dm-density'), dmDensityVal: $('dm-density-val'),
    dmArea: $('dm-area'), dmAreaVal: $('dm-area-val'),
    dmStroke: $('dm-stroke'), dmStrokeVal: $('dm-stroke-val'),
    dmShowScroll: $('dm-show-scroll'), dmShowTop: $('dm-show-top'), dmShowBottom: $('dm-show-bottom'),
    dmBold: $('dm-bold'), dmMerge: $('dm-merge'), dmSimplify: $('dm-simplify'), dmSimplifyRow: $('dm-simplify-row'),
    dmThirdParty: $('dm-thirdparty'), dmThirdPartyRow: $('dm-thirdparty-row'),

    subtitleLayer: $('subtitle-layer'), subPrimary: $('sub-primary'), subSecondary: $('sub-secondary'),
    ccBtn: $('cc-btn'), ccPop: $('cc-pop'), ccEnabled: $('cc-enabled'), ccList: $('cc-list'),
    ccEmpty: $('cc-empty'), ccBilingual: $('cc-bilingual'), ccSecond: $('cc-second'), ccSecondList: $('cc-second-list'),
    ccAdvanced: $('cc-advanced'), ccMore: $('cc-more'), ccMoreLabel: $('cc-more-label'),
    ccMain: $('cc-main'), ccSizes: $('cc-sizes'), ccColors: $('cc-colors'), ccShadows: $('cc-shadows'),
    ccPositions: $('cc-positions'), ccScale: $('cc-scale'), ccBold: $('cc-bold'), ccFade: $('cc-fade'), ccReset: $('cc-reset'),
    ccOpacity: $('cc-opacity'), ccOpacityVal: $('cc-opacity-val'),
  };

  var video = el.video;

  /* Outgoing danmaku style is independent of the display preferences in the settings
     popover. Keep the chosen style after sending; only the draft clears on success. */
  var dmSend = { mode: 1, fontSize: 25, color: 0xFFFFFF, requestId: 0, pending: '' };

  /* ---- 3a. measured network throughput for the native loading surfaces --- */
  /* DASH publishes only finished requests through its metrics facade. Each request's
     last trace entry is its cumulative byte count, so parallel audio/video requests
     are summed over the wall-clock span they shared rather than over per-request
     rates. FLV reports its own sampled KB/s; HLS falls back to Resource Timing. */
  var SpeedMeter = (function () {
    var POLL_MS = 180, WINDOW_MS = 2000, MIN_SPAN_MS = 20;
    var HISTORY_MS = 60000, HISTORY_STEP_MS = 500, HISTORY_MAX = 240;
    var timer = 0, active = false, kind = '', dash = null;
    var seen = { video: 0, audio: 0 }, samples = [], resourceSeen = null;
    var flvBps = 0, flvAt = 0, shownBps = 0, shownAt = 0, caption = '';
    var history = [], historyAt = 0;
    var bootValue = el.bootSpeed ? el.bootSpeed.querySelector('.net-speed-text') : null;
    var loadingValue = el.loadingSpeed ? el.loadingSpeed.querySelector('.net-speed-text') : null;

    function perfNow() {
      return (window.performance && typeof performance.now === 'function') ? performance.now() : Date.now();
    }
    function formatSpeed(bps) {
      if (!isFinite(bps) || bps <= 0) return '测速中…';
      var units = ['B/s', 'KB/s', 'MB/s', 'GB/s'], value = bps, unit = 0;
      while (value >= 1024 && unit < units.length - 1) { value /= 1024; unit += 1; }
      var digits = unit <= 1 ? String(Math.round(value)) : (value >= 100 ? value.toFixed(0) : value.toFixed(1));
      return digits + ' ' + units[unit];
    }
    // Same decimal-bitrate shape Bilibili Live uses in its own stats panel
    // ("Download Bitrate:  1.26Mbps"): two decimals, 1 Mbps = 1e6 bit/s.
    function formatBitrate(bps) {
      return (Math.max(0, Number(bps) || 0) * 8 / 1e6).toFixed(2) + 'Mbps';
    }
    function hide() {
      if (el.bootSpeed) el.bootSpeed.hidden = true;
      if (el.loadingSpeed) el.loadingSpeed.hidden = true;
    }
    function render(force) {
      var bootOpen = active && !!el.bootSpeed && !!el.boot && !el.boot.hidden;
      var loadingOpen = active && !!el.loadingSpeed && !!el.loading && !el.loading.hidden;
      if (el.bootSpeed) el.bootSpeed.hidden = !bootOpen;
      if (el.loadingSpeed) el.loadingSpeed.hidden = !loadingOpen;
      var next = active ? formatSpeed(shownBps) : '测速中…';
      if (!force && next === caption) return;
      caption = next;
      if (bootValue) bootValue.textContent = next;
      if (loadingValue) loadingValue.textContent = next;
    }
    function resourceKey(entry) { return entry.name + '|' + entry.startTime; }

    function stop() {
      active = false; kind = '';
      if (timer) { clearInterval(timer); timer = 0; }
      dash = null; seen = { video: 0, audio: 0 }; samples = []; resourceSeen = null;
      flvBps = 0; flvAt = 0; shownBps = 0; shownAt = 0; caption = '';
      history = []; historyAt = 0;
      hide();
    }
    function begin(nextKind) {
      stop();
      kind = nextKind || 'dash';
      active = true;
      if (kind === 'hls' || kind === 'mp4') {
        resourceSeen = new Set();
        try {
          // Chromium keeps only 250 Resource Timing entries by default, which a
          // live stream exhausts within minutes. Raise the cap and clear the
          // buffer periodically so completed segments keep being sampled.
          if (window.performance && typeof performance.setResourceTimingBufferSize === 'function')
            performance.setResourceTimingBufferSize(4096);
          var existing = performance.getEntriesByType('resource') || [];
          if (existing.length >= 2048 && typeof performance.clearResourceTimings === 'function') {
            performance.clearResourceTimings();
            existing = [];
          }
          for (var i = 0; i < existing.length; i++) resourceSeen.add(resourceKey(existing[i]));
        } catch (e) { /* Resource Timing not available */ }
      }
      timer = setInterval(tick, POLL_MS);
      render(true);
    }
    function useDash(player) { if (active && kind === 'dash') dash = player; }
    function reportFlv(kilobytesPerSecond) {
      if (!active || kind !== 'flv') return;
      var value = Number(kilobytesPerSecond);
      if (!isFinite(value) || value <= 0) return;
      var now = perfNow(), instant = value * 1024;
      flvBps = flvAt > 0 && now - flvAt < 3200 ? flvBps * 0.5 + instant * 0.5 : instant;
      flvAt = now;
    }
    function sampleDash(now) {
      if (!dash) return false;
      var fresh = false;
      try {
        var metrics = typeof dash.getDashMetrics === 'function' ? dash.getDashMetrics() : null;
        if (!metrics || typeof metrics.getHttpRequests !== 'function') return false;
        ['video', 'audio'].forEach(function (type) {
          var list = metrics.getHttpRequests(type);
          if (!list || typeof list.length !== 'number') return;
          if (list.length < seen[type]) seen[type] = 0; // a new stream reset the metrics
          for (var i = seen[type]; i < list.length; i++) {
            var request = list[i], trace = request && request.trace;
            if (!trace || !trace.length) continue;
            var last = trace[trace.length - 1];
            var bytes = last && last.b && last.b.length ? Number(last.b[last.b.length - 1]) : 0;
            var duration = 0;
            for (var j = 0; j < trace.length; j++) duration += Number(trace[j].d) || 0;
            if (!isFinite(bytes) || bytes <= 0 || !(duration > 0)) continue;
            samples.push({ bytes: bytes, start: now - duration, end: now });
            fresh = true;
          }
          seen[type] = list.length;
        });
      } catch (e) { return false; /* never let measurement affect playback */ }
      return fresh;
    }
    function sampleResources() {
      var fresh = false;
      if (!resourceSeen) return false;
      try {
        var entries = performance.getEntriesByType('resource') || [];
        for (var i = 0; i < entries.length; i++) {
          var entry = entries[i], key = resourceKey(entry);
          if (resourceSeen.has(key)) continue;
          resourceSeen.add(key);
          var type = entry.initiatorType;
          if (type !== 'xmlhttprequest' && type !== 'fetch' && type !== 'other' && type !== 'video') continue;
          // Segments proxied through the local media server carry no file extension
          // (/m/<id>), so match that route as well as direct extension URLs.
          if (!/\.(m3u8|ts|m4s|mp4|flv|fmp4)(?:$|[?#])/i.test(entry.name) && !/\/m\/[0-9a-f]{32}(?:$|[?#])/i.test(entry.name)) continue;
          var bytes = Number(entry.transferSize) || 0, start = Number(entry.startTime) || 0, end = Number(entry.responseEnd) || 0;
          if (bytes <= 0 || !(end > start)) continue;
          samples.push({ bytes: bytes, start: start, end: end });
          fresh = true;
        }
      } catch (e) { return false; }
      if (resourceSeen.size > 2048 && typeof performance.clearResourceTimings === 'function') {
        try { performance.clearResourceTimings(); resourceSeen = new Set(); } catch (e) { /* keep collecting */ }
      }
      return fresh;
    }
    function aggregate() {
      var bytes = 0, first = Infinity, last = -Infinity;
      for (var i = 0; i < samples.length; i++) {
        var sample = samples[i];
        bytes += sample.bytes;
        if (sample.start < first) first = sample.start;
        if (sample.end > last) last = sample.end;
      }
      return bytes / (Math.max(last - first, MIN_SPAN_MS) / 1000);
    }
    function tick() {
      if (!active) return;
      var now = perfNow(), instant = 0, fresh = false;
      try {
        if (kind === 'dash') {
          fresh = sampleDash(now);
          while (samples.length && now - samples[0].end > WINDOW_MS) samples.shift();
          if (samples.length) instant = aggregate();
        } else if (kind === 'hls' || kind === 'mp4') {
          fresh = sampleResources();
          while (samples.length && now - samples[0].end > WINDOW_MS) samples.shift();
          if (samples.length) instant = aggregate();
        } else if (kind === 'flv') {
          if (flvAt > 0 && now - flvAt < 3200) { instant = flvBps; fresh = true; }
        }
      } catch (e) { instant = 0; }
      if (instant > 0 && fresh) {
        if (kind === 'flv') shownBps = instant;
        else shownBps = shownBps > 0 ? shownBps * 0.4 + instant * 0.6 : instant;
        shownAt = now;
      } else if (shownAt > 0 && now - shownAt > (kind === 'flv' ? 3200 : 2400)) {
        shownBps = 0;
      }
      if (!historyAt || now - historyAt >= HISTORY_STEP_MS) {
        history.push({ t: now, bps: shownBps });
        historyAt = now;
        while (history.length > HISTORY_MAX || (history.length > 1 && now - history[0].t > HISTORY_MS + HISTORY_STEP_MS * 2)) history.shift();
      }
      render(false);
    }
    /* Visibility follows the native overlays; sampling continues while playing so a
       later rebuffering overlay already has a current reading ready to display. */
    function currentText() {
      if (!active) return '—';
      return shownBps > 0 ? formatSpeed(shownBps) : '0 B/s';
    }
    function bitrateText() {
      if (!active) return '—';
      return formatBitrate(shownBps);
    }
    function historySeries() { return history.slice(); }
    return {
      begin: begin, stop: stop, useDash: useDash, reportFlv: reportFlv,
      currentText: currentText, bitrateText: bitrateText, history: historySeries,
      sync: function () { render(true); }
    };
  })();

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
    // Official Super Chat colors: light header, coloured body, price pill. The socket's
    // API colors (forwarded by the app) win; otherwise fall back to the CNY tier table.
    function hexOr(raw, fallback) {
      return typeof raw === 'string' && /^#[0-9a-f]{3,8}$/i.test(raw.trim()) ? raw.trim() : fallback;
    }
    function scColors(m, price) {
      var tier = price <= 30 ? ['#edf5ff', '#2a60b2', '#7497cd', '#2a60b2']
        : price <= 50 ? ['#dbfffd', '#427d9e', '#7da4bd', '#427d9e']
        : price <= 100 ? ['#fff1c5', '#e2b52b', '#e2b52b', '#9a7500']
        : price <= 500 ? ['#ffead2', '#e09443', '#e09443', '#9a5a10']
        : price <= 1000 ? ['#ffe7e4', '#e54d4d', '#e54d4d', '#a32020']
        : ['#ffd8d8', '#ab1a32', '#ab1a32', '#8a1026'];
      return {
        head: hexOr(m.bgHead, tier[0]),
        body: hexOr(m.bgBody, tier[1]),
        price: hexOr(m.bgPrice, tier[2]),
        ink: tier[3],
        text: hexOr(m.textColor, '#ffffff')
      };
    }
    function makeCard(m, lifetime) {
      var card = document.createElement('article');
      var price = Math.max(0, Math.floor(num(m.price, 0)));
      card.className = 'live-sc-card';
      card.style.setProperty('--sc-duration', lifetime + 'ms');
      var colors = scColors(m, price);
      card.style.setProperty('--sc-head', colors.head);
      card.style.setProperty('--sc-body', colors.body);
      card.style.setProperty('--sc-price', colors.price);
      card.style.setProperty('--sc-ink', colors.ink);
      card.style.setProperty('--sc-text', colors.text);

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

  /* ---- 3.5 live lottery (天选福袋) --------------------------------------- */

  var LiveLottery = (function () {
    var layer = $('lottery-layer');
    var pop = $('lottery-pop');
    var tagEl = $('lottery-tag');
    var subEl = $('lottery-sub');
    var liveEl = $('lottery-live');
    var resultEl = $('lottery-result');
    var imgEl = $('lottery-img');
    var fallbackEl = $('lottery-fallback');
    var nameEl = $('lottery-name');
    var numEl = $('lottery-num');
    var condBox = $('lottery-conditions');
    var condList = $('lottery-cond-list');
    var countEl = $('lottery-count');
    var countLabelEl = $('lottery-count-label');
    var joinBtn = $('lottery-join');
    var knowBtn = $('lottery-know');
    var closeBtn = $('lottery-close');
    var resultTitleEl = $('lottery-result-title');
    var resultSubEl = $('lottery-result-sub');
    var winnersEl = $('lottery-winners');
    var moreEl = $('lottery-more');
    var current = null;
    var open = false;
    var tickTimer = 0;

    function active() { return !!(current && current.active !== false); }
    function expired() {
      if (!active()) return false;
      if (current.awarded || current.ended) return true;
      var endsAt = num(current.endsAt, 0);
      return endsAt > 0 && Date.now() >= endsAt;
    }
    function fmtLeft(ms) {
      var sec = Math.max(0, Math.ceil(ms / 1000));
      var h = Math.floor(sec / 3600);
      var m = Math.floor((sec % 3600) / 60);
      var s = sec % 60;
      var pad = function (n) { return n < 10 ? '0' + n : '' + n; };
      return h > 0 ? h + ':' + pad(m) + ':' + pad(s) : pad(m) + ':' + pad(s);
    }
    function setText(node, text) {
      if (node && node.textContent !== text) node.textContent = text;
    }
    function setShown(node, on) { if (node) node.hidden = !on; }
    function showLayer(on) {
      if (!layer) return;
      if (on === !layer.hidden) return;
      layer.hidden = !on;
    }
    function ensureTick() {
      if (tickTimer) return;
      tickTimer = setInterval(function () {
        if (!active()) {
          clearInterval(tickTimer);
          tickTimer = 0;
          return;
        }
        if (open && !current.awarded) renderLive();
      }, 500);
    }
    function conditionItems() {
      var items = [];
      if (Math.floor(num(current.requireType, 0)) !== 0) {
        var req = String(current.requireText == null ? '' : current.requireText);
        if (req) items.push({ text: req });
      }
      var joinType = Math.floor(num(current.joinType, 0));
      if (joinType === 0) {
        if (Math.floor(num(current.danmuType, 0)) === 1 && current.danmuView) {
          items.push({ text: '发送表情弹幕', emoji: String(current.danmuView) });
        } else {
          var list = Array.isArray(current.danmuList) ? current.danmuList : [];
          if (!list.length && current.danmu) list = [String(current.danmu)];
          for (var i = 0; i < list.length; i++) {
            if (list[i]) items.push({ text: '发送弹幕 “' + list[i] + '”' });
          }
        }
      } else if (joinType === 1) {
        var gname = String(current.giftName == null ? '' : current.giftName);
        var gnum = Math.floor(num(current.giftNum, 0));
        if (gname && gnum > 0) items.push({ text: '投喂' + gname + '*' + gnum });
      } else if (joinType === 2) {
        var jt = String(current.joinTypeText == null ? '' : current.joinTypeText);
        if (jt) items.push({ text: jt });
      }
      return items;
    }
    function renderConditions() {
      if (!condBox || !condList) return;
      var items = conditionItems();
      condList.textContent = '';
      for (var i = 0; i < items.length; i++) {
        var row = document.createElement('div');
        row.className = 'll-cond-item';
        var star = document.createElement('span');
        star.className = 'll-cond-star';
        star.innerHTML = '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M12 2.6l2.7 6.3 6.7.6-5.1 4.4 1.6 6.6L12 17.2l-5.9 3.5 1.6-6.6L2.6 9.5l6.7-.6z" fill="currentColor"/></svg>';
        row.appendChild(star);
        var text = document.createElement('span');
        text.textContent = items[i].text;
        if (items[i].emoji) {
          var em = document.createElement('img');
          em.alt = '表情';
          em.src = items[i].emoji;
          em.addEventListener('error', function () { if (this.parentNode) this.parentNode.removeChild(this); });
          text.appendChild(em);
        }
        row.appendChild(text);
        condList.appendChild(row);
      }
      setShown(condBox, items.length > 0);
    }
    function renderLive() {
      var ended = expired();
      var joined = !!current.joined;
      var busy = !!current.busy;
      var awardName = String(current.awardName == null ? '' : current.awardName) || '天选福袋';
      var awardNum = Math.max(0, Math.floor(num(current.awardNum, 0)));
      setText(nameEl, awardName);
      setText(numEl, '×' + awardNum);
      renderConditions();

      var art = typeof current.awardImage === 'string' ? current.awardImage : '';
      if (imgEl) {
        if (art) {
          if (imgEl.getAttribute('src') !== art) imgEl.src = art;
          imgEl.hidden = false;
        } else {
          imgEl.hidden = true;
        }
      }
      setShown(fallbackEl, !art);

      var endsAt = num(current.endsAt, 0);
      if (ended && !current.awarded) {
        setText(countLabelEl, '正在开奖');
        setText(countEl, '开奖中…');
      } else if (endsAt > 0) {
        setText(countLabelEl, '距离开奖');
        setText(countEl, fmtLeft(endsAt - Date.now()));
      } else {
        setText(countLabelEl, '活动状态');
        setText(countEl, '进行中');
      }

      var label = '一键参与';
      var disabled = false;
      if (ended) { label = '已结束'; disabled = true; }
      else if (joined) { label = '已参与'; disabled = true; }
      else if (busy) { label = '参与中…'; disabled = true; }
      setText(joinBtn, label);
      if (joinBtn) {
        joinBtn.disabled = disabled;
        joinBtn.classList.toggle('is-done', joined && !ended);
      }
    }
    function renderResult() {
      var winners = Array.isArray(current.winners) ? current.winners : [];
      var count = Math.max(Math.floor(num(current.winnerCount, 0)), winners.length);
      var title = current.iWon ? '恭喜你中奖了！' : (current.joined ? '很遗憾，未中奖' : '已开奖');
      setText(resultTitleEl, title);
      if (resultTitleEl) resultTitleEl.classList.toggle('won', !!current.iWon);
      setText(resultSubEl, count > 0 ? ('共 ' + count + ' 位中奖者') : '本次暂无中奖者');
      if (winnersEl) {
        winnersEl.textContent = '';
        for (var i = 0; i < winners.length; i++) {
          var w = winners[i] || {};
          var wname = String(w.name == null ? '' : w.name);
          var chip = document.createElement('span');
          chip.className = 'll-winner';
          if (typeof w.face === 'string' && w.face) {
            var face = document.createElement('img');
            face.alt = '';
            face.src = w.face;
            face.addEventListener('error', function () { if (this.parentNode) this.parentNode.removeChild(this); });
            chip.appendChild(face);
          }
          var label = document.createElement('span');
          label.textContent = wname || '匿名用户';
          chip.appendChild(label);
          winnersEl.appendChild(chip);
        }
        setShown(winnersEl, winners.length > 0);
      }
      var rest = count - winners.length;
      if (moreEl) {
        setText(moreEl, rest > 0 ? ('等 ' + count + ' 人') : '');
        setShown(moreEl, rest > 0);
      }
    }
    function render() {
      if (!active()) { showLayer(false); return; }
      var awarded = !!current.awarded;
      setText(tagEl, awarded ? '已开奖' : '天选福袋');
      setText(subEl, awarded ? '感谢参与，快来看看结果' : '主播发福利啦，快来参与吧');
      setShown(liveEl, !awarded);
      setShown(resultEl, awarded);
      if (awarded) renderResult();
      else renderLive();
      showLayer(open);
      ensureTick();
    }
    function set(value) {
      if (!value || value.active === false || !state.isLive) {
        current = null;
        open = false;
        showLayer(false);
        return;
      }
      current = value;
      open = !!value.open;
      render();
    }
    function reset() {
      current = null;
      open = false;
      if (tickTimer) { clearInterval(tickTimer); tickTimer = 0; }
      showLayer(false);
    }
    function closePopup() {
      if (!open) return;
      open = false;
      showLayer(false);
      Bridge.send('lottery', { action: 'close' });
    }
    function dismiss() {
      open = false;
      showLayer(false);
      Bridge.send('lottery', { action: 'dismiss' });
    }
    function join() {
      if (!active() || expired() || current.joined || current.busy) return;
      Bridge.send('lottery', { action: 'join', id: current.id });
    }

    if (joinBtn) joinBtn.addEventListener('click', function (e) { e.stopPropagation(); join(); });
    if (knowBtn) knowBtn.addEventListener('click', function (e) { e.stopPropagation(); dismiss(); });
    if (closeBtn) closeBtn.addEventListener('click', function (e) { e.stopPropagation(); closePopup(); });
    if (layer) layer.addEventListener('click', function (e) {
      e.stopPropagation();
      if (e.target === layer) closePopup();
    });
    window.addEventListener('keydown', function (e) {
      if (!open || (e.key !== 'Escape' && e.key !== 'Esc')) return;
      e.stopPropagation();
      e.preventDefault();
      closePopup();
    }, true);

    return {
      set: set, reset: reset,
      isOpen: function () { return open; },
      count: function () { return active() ? 1 : 0; },
    };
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
    var liveQueue = [], MAX_LIVE_QUEUE = 240, LIVE_MAX_SPAWN_PER_FRAME = 4;
    var lastT = -1, dirty = true, cleared = true;
    /* Paint pacing state for high-refresh displays; see paintAllowed(). */
    var frameGapMs = 16.7, lastTickAt = -1, lastPaintAt = -1e9, jankUntil = 0;
    var lanes = { scroll: [], top: [], bottom: [] };
    var widths = new Map(), merged = new Map();
    /* Comment text is rasterised once into an offscreen sprite and then blitted on every
       frame. Stroking glyph outlines is by far the most expensive canvas operation in the
       software-composited player: re-stroking every comment each frame saturates the
       renderer main thread (8-30ms per frame once 25+ comments are on screen), while
       cached sprites keep the identical stroke + fill look for a fraction of the cost. */
    var sprites = new Map(), spritePixels = 0, SPRITE_MAX = 360, SPRITE_PIXELS = 12e6;
    function clearSprites() { sprites.clear(); spritePixels = 0; }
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

    /* canvas covers the whole player frame, including any letterbox/pillarbox bars around
       the picture, so danmaku travel edge to edge like the official player. */
    function contentRect() {
      var fr = el.frame.getBoundingClientRect();
      return { left: 0, top: 0, width: Math.max(1, Math.round(fr.width || 1)), height: Math.max(1, Math.round(fr.height || 1)) };
    }

    function resize() {
      var r = contentRect();
      var nextDpr = clamp(window.devicePixelRatio || 1, 1, 3);
      var cw = Math.max(1, Math.round(r.width * nextDpr)), ch = Math.max(1, Math.round(r.height * nextDpr));
      // handleLoad()/onMeta() call resize() on every quality switch and refresh. When the
      // canvas geometry did not change, keep the in-flight comments alive instead of
      // wiping `active` (live danmaku cannot be replayed from a timeline).
      if (W === r.width && H === r.height && dpr === nextDpr &&
          canvas.width === cw && canvas.height === ch &&
          canvas.style.left === r.left + 'px' && canvas.style.top === r.top + 'px') return;
      if (nextDpr !== dpr) clearSprites();
      var oldW = W;
      dpr = nextDpr;
      W = r.width; H = r.height;
      canvas.style.left = r.left + 'px';
      canvas.style.top = r.top + 'px';
      canvas.style.width = W + 'px';
      canvas.style.height = H + 'px';
      if (canvas.width !== cw) canvas.width = cw;
      if (canvas.height !== ch) canvas.height = ch;
      ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
      buildLanes();
      // Window resizing changes the canvas geometry on every frame. Keep comments already
      // in flight on screen: re-anchor scrolling items to the same pixel position and
      // reserve their rows in the rebuilt lane grid, like the settings refresh path.
      if (active.length) {
        var now = state.isLive ? nowMs() / 1000 : (lastT >= 0 ? lastT : (video.currentTime || 0));
        for (var a = 0; a < active.length; a++) {
          var it = active[a];
          if (it.scroll) {
            if (oldW !== W && it.vx > 0) {
              var x = oldW - (now - it.born) * it.vx;
              it.born = now - (W - x) / it.vx;
            }
          } else {
            it.x = Math.max(4, (W - it.w) / 2);
            if (!it.fixedTop) it.y = Math.max(6, Math.min(it.y, Math.max(6, H - it.h - 6)));
          }
          var until = it.scroll
            ? it.born + (W + it.w + 60) / Math.max(it.vx, 0.000001)
            : it.born + it.hold + 0.2;
          if (!(until > now)) continue;
          var topEdge = it.y, bottomEdge = it.y + it.h;
          for (var i = 0; i < lanes.scroll.length; i++) {
            var topStart = 6 + i * laneH;
            if (topEdge < topStart + laneH && bottomEdge > topStart) {
              lanes.scroll[i].freeAt = Math.max(lanes.scroll[i].freeAt, until);
              lanes.scroll[i].exitAt = Math.max(lanes.scroll[i].exitAt, until);
              lanes.top[i].freeAt = Math.max(lanes.top[i].freeAt, until);
            }
            var bottomStart = H - 6 - (i + 1) * laneH;
            if (topEdge < bottomStart + laneH && bottomEdge > bottomStart) {
              lanes.bottom[i].freeAt = Math.max(lanes.bottom[i].freeAt, until);
            }
          }
        }
      }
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
          text: text, color: color, px: px, w: w, h: h, y: y, x: Math.max(4, (W - w) / 2), fixedTop: isTop,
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
            /* free after the rider ahead is fully on screen; a faster newcomer must wait until it exits.
               A slower/newcomer that overtakes the previous tail before it leaves is the same
               check expressed as a catch-up time, so a fast lane cannot slip through. */
            var mustWaitForCatchUp = L.vx > 0.001 && t < L.exitAt && vx > L.vx + 0.001 &&
              t + w / (vx - L.vx) < L.exitAt;
            if (!(t >= L.exitAt || (L.freeAt <= t && vx <= L.vx + 0.001 && !mustWaitForCatchUp))) { open = false; break; }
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
      /* Canvas state survives between items, so only assign a font / fill / stroke
         when it actually changes. Most items share the default size and colour. */
      var curFont = '', curFill = '', curStroke = -1;
      /* One immutable bitmap per (size, colour, text): rgba premultiplied, already stroked.
         Padded so the outline is never clipped, and cached at device resolution so the
         blit stays 1:1 pixel crisp. Returns null for oversized comments, which fall back
         to direct text drawing. */
      function spriteOf(text, px, color) {
        var key = px + '|' + color + '|' + text;
        var rec = sprites.get(key);
        if (rec) return rec;
        var pad = cfg.stroke > 0.05 ? Math.ceil(cfg.stroke / 2) + 1 : 1;
        var w = Math.ceil(measure(text, px)) + pad * 2, h = px + pad * 2;
        var cw = Math.ceil(w * dpr), ch = Math.ceil(h * dpr);
        if (!(cw > 0) || !(ch > 0) || cw * ch > 8e6) return null;
        var cv = document.createElement('canvas');
        cv.width = cw; cv.height = ch;
        var c2 = cv.getContext('2d');
        c2.setTransform(dpr, 0, 0, dpr, 0, 0);
        c2.textBaseline = 'top';
        c2.lineJoin = 'round';
        c2.miterLimit = 2;
        c2.font = fontOf(px);
        if (cfg.stroke > 0.05) {
          c2.lineWidth = cfg.stroke;
          c2.strokeStyle = 'rgba(0,0,0,0.78)';
          c2.strokeText(text, pad, pad);
        }
        c2.fillStyle = color;
        c2.fillText(text, pad, pad);
        rec = { canvas: cv, w: w, h: h, pad: pad, px: cw * ch };
        sprites.set(key, rec); spritePixels += rec.px;
        while (sprites.size > SPRITE_MAX || spritePixels > SPRITE_PIXELS) {
          var oldest = sprites.keys().next().value;
          var gone = sprites.get(oldest);
          if (!gone || gone === rec) break;
          spritePixels -= gone.px; sprites.delete(oldest);
        }
        return rec;
      }
      function paintText(text, x, y, px, color) {
        var sp = spriteOf(text, px, color);
        if (sp) {
          /* Device-pixel aligned blit (identity transform) keeps cached text as sharp as
             directly drawn text; the fractional scroll position snaps to 1/dpr px. */
          ctx.save();
          ctx.setTransform(1, 0, 0, 1, 0, 0);
          ctx.drawImage(sp.canvas, Math.round((x - sp.pad) * dpr), Math.round((y - sp.pad) * dpr));
          ctx.restore();
          return;
        }
        var font = fontOf(px);
        if (font !== curFont) { ctx.font = font; curFont = font; }
        if (cfg.stroke > 0.05) {
          if (cfg.stroke !== curStroke) { ctx.lineWidth = cfg.stroke; ctx.strokeStyle = 'rgba(0,0,0,0.78)'; curStroke = cfg.stroke; }
          ctx.strokeText(text, x, y);
        }
        if (color !== curFill) { ctx.fillStyle = color; curFill = color; }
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

    /* On a 120 Hz (or faster) panel requestAnimationFrame fires twice per frame of the
       60 fps video. Painting the full-size 4K canvas on every tick costs twice the GPU
       raster work for little visible gain, but dropping to 60 fps permanently would
       waste the panel while the machine is idle and smooth. So: paint every tick by
       default; once tick() sees a late callback (the compositor missed vsync, e.g.
       another program is hogging CPU/GPU) hold repaints to roughly every second tick
       for two seconds. Motion follows the wall clock, so speed is unaffected and the
       lighter overlay frees GPU time while the rest of the page recovers.
       Time-based rather than frame-parity: a late callback is already past the interval
       and is painted at once; only on-time ticks are skipped. */
    function paintAllowed() {
      var n = nowMs();
      if (frameGapMs < 9.5 && n < jankUntil && n - lastPaintAt < frameGapMs * 1.5) return false;
      lastPaintAt = n;
      return true;
    }

    function tickLive(t) {
      if (!cfg.enabled) {
        liveQueue.length = 0;
        if (!cleared) { active = []; ctx.clearRect(0, 0, W, H); cleared = true; }
        return;
      }
      cleared = false;
      if (!W || !H) return;
      /* A live burst can deliver dozens of messages in one socket batch. Spawn at most
         a few per frame so rows fill evenly instead of piling every item on the first
         frame and dropping the overflow. */
      var spawned = 0;
      while (liveQueue.length > 0 && spawned < LIVE_MAX_SPAWN_PER_FRAME) {
        spawn(liveQueue.shift(), t);
        spawned++;
      }
      for (var i = active.length - 1; i >= 0; i--) {
        var it = active[i];
        if (it.scroll) {
          if ((t - it.born) * it.vx > W + it.w + 60) active.splice(i, 1);
        } else if (t > it.born + it.hold + 0.2) {
          active.splice(i, 1);
        }
      }
      /* Overlay motion follows the wall clock even while a live stream buffers or is paused. */
      if ((active.length || dirty) && paintAllowed()) { draw(t); dirty = false; }
    }

    function tick(t, playing) {
      var n = nowMs();
      if (lastTickAt >= 0) {
        var gap = n - lastTickAt;
        if (gap > 1 && gap < 25) frameGapMs += (gap - frameGapMs) * 0.1;
        /* A late tick on a fast panel means the compositor missed one or more vsyncs. */
        if (gap > frameGapMs * 1.6 && gap < 120) jankUntil = n + 2000;
      }
      lastTickAt = n;
      if (state.isLive) { tickLive(n / 1000); return; }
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
      /* While playing, pace repaints like live; paused/seek repaints (dirty) go out at once. */
      if (playing && !paintAllowed()) return;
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
    /* Settings changes update the live overlay in place. Existing comments keep their
       position and motion; only a category the user explicitly hid stops being shown.
       If font size or display area changes the lane grid, comments already in flight
       temporarily reserve the new rows they overlap until they finish their own run. */
    function refresh() {
      active = active.filter(function (it) {
        if (it.scroll) return cfg.showScroll !== false;
        return it.fixedTop ? cfg.showTop !== false : cfg.showBottom !== false;
      });
      var nextLaneH = Math.round(clamp(cfg.fontSize, 12, 40) * 1.52) + 3;
      var usable = Math.max(nextLaneH, H * (clamp(cfg.area, 10, 100) / 100));
      var nextCount = Math.max(1, Math.min(40, Math.floor(usable / nextLaneH)));
      if (!lanes.scroll.length || nextLaneH !== laneH || nextCount !== lanes.scroll.length) {
        var kept = active.slice();
        var now = state.isLive ? nowMs() / 1000 : lastT;
        buildLanes();
        for (var a = 0; a < kept.length; a++) {
          var it = kept[a];
          var until = it.scroll
            ? it.born + (W + it.w + 60) / Math.max(it.vx, 0.000001)
            : it.born + it.hold + 0.2;
          if (!(until > now)) continue;
          var topEdge = it.y, bottomEdge = it.y + it.h;
          for (var i = 0; i < lanes.scroll.length; i++) {
            var topStart = 6 + i * laneH;
            if (topEdge < topStart + laneH && bottomEdge > topStart) {
              lanes.scroll[i].freeAt = Math.max(lanes.scroll[i].freeAt, until);
              lanes.scroll[i].exitAt = Math.max(lanes.scroll[i].exitAt, until);
              lanes.top[i].freeAt = Math.max(lanes.top[i].freeAt, until);
            }
            var bottomStart = H - 6 - (i + 1) * laneH;
            if (topEdge < bottomStart + laneH && bottomEdge > bottomStart) {
              lanes.bottom[i].freeAt = Math.max(lanes.bottom[i].freeAt, until);
            }
          }
        }
      }
      widths.clear();
      clearSprites();
      dirty = true;
    }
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

  /* ---- 4b. official subtitles (CC) ------------------------------------- */
  /* Bilibili's official subtitle tracks arrive with the load payload (or a late
     subtitles command). Each track carries a signed CDN URL; the page fetches a
     track lazily the first time it is selected, then renders cues against the
     video clock (including a second language for 双语字幕). */

  var Subtitles = (function () {
    var tracks = [];
    var cues = {};        // lan -> sorted [{from, to, text}]
    var loading = {};     // lan -> in-flight token
    var failed = {};      // lan -> true after a failed fetch
    var primary = '';     // resolved language currently shown
    var secondary = '';   // resolved second language for 双语字幕
    var token = 0;
    var sendTimer = 0;
    var lastA = '', lastB = '';
    var controllers = {};
    var SIZES = [60, 80, 100, 130, 160];

    /* The five official 字幕大小 choices (最小/较小/适中/较大/最大). */
    function snapSize(v) {
      var n = num(v, 100), best = SIZES[0];
      for (var i = 0; i < SIZES.length; i++)
        if (Math.abs(SIZES[i] - n) < Math.abs(best - n)) best = SIZES[i];
      return best;
    }

    function colorHex(v) {
      var n = Number(v);
      if (!isFinite(n) || n < 0 || n > 0xffffff) n = 0xffffff;
      n = Math.floor(n);
      var h = n.toString(16);
      while (h.length < 6) h = '0' + h;
      return '#' + h;
    }

    function validPosition(p) {
      return /^(top|bottom)-(left|center|right)$/.test(String(p || '')) ? String(p) : 'bottom-center';
    }

    function markGroup(container, attr, value) {
      if (!container) return;
      var kids = container.children;
      for (var i = 0; i < kids.length; i++) {
        var on = String(kids[i].getAttribute(attr)) === String(value);
        kids[i].classList.toggle('on', on);
        kids[i].setAttribute('aria-checked', on ? 'true' : 'false');
      }
    }

    function cfg() { return state.settings.subtitle; }
    function find(lan) {
      for (var i = 0; i < tracks.length; i++) if (tracks[i].lan === lan) return tracks[i];
      return null;
    }

    /* Fetches are cancelled when a new video starts or the language list is replaced. */
    function abortAll() {
      Object.keys(controllers).forEach(function (k) {
        try { controllers[k].abort(); } catch (e) { /* noop */ }
      });
      controllers = {};
    }

    function sanitize(list) {
      var out = [], seen = {};
      if (!Array.isArray(list)) return out;
      for (var i = 0; i < list.length; i++) {
        var t = list[i];
        if (!t || typeof t !== 'object') continue;
        var lan = typeof t.lan === 'string' ? t.lan.trim() : '';
        var url = typeof t.url === 'string' ? t.url.trim() : '';
        if (!lan || !url || seen[lan]) continue;
        if (url.indexOf('//') === 0) url = 'https:' + url;
        if (url.indexOf('http://') === 0) url = 'https://' + url.slice(7);
        seen[lan] = true;
        out.push({
          lan: lan,
          lanDoc: (typeof t.lanDoc === 'string' && t.lanDoc) ? t.lanDoc : lan,
          url: url,
          ai: !!t.ai,
        });
      }
      return out;
    }

    /* Default: simplified Chinese first, then any Chinese, then the browser's
       language, then the first track Bilibili lists. except skips the primary. */
    function autoPick(except) {
      var prefs = ['zh-Hans', 'zh-CN', 'ai-zh', 'zh-Hant', 'zh-TW', 'zh-HK'];
      var locale = '';
      try { locale = String(navigator.language || '').replace('_', '-'); } catch (e) { /* noop */ }
      if (locale) prefs.push(locale);
      var i;
      for (i = 0; i < prefs.length; i++) {
        var p = find(prefs[i]);
        if (p && p.lan !== except) return p.lan;
      }
      for (i = 0; i < tracks.length; i++) if (tracks[i].lan !== except) return tracks[i].lan;
      return '';
    }

    /* 双语字幕 second-line default: English for a Chinese primary, Chinese for
       anything else. Falls back to any other available language. */
    function autoPickSecond(except) {
      var prefs = /^zh/i.test(except || '')
        ? ['en-US', 'en', 'en-GB', 'ja', 'ko']
        : ['zh-Hans', 'zh-CN', 'ai-zh', 'zh-Hant'];
      var i;
      for (i = 0; i < prefs.length; i++) {
        var p = find(prefs[i]);
        if (p && p.lan !== except) return p.lan;
      }
      return autoPick(except);
    }

    function resolve() {
      if (!tracks.length) { primary = ''; secondary = ''; return; }
      var s = cfg();
      primary = (s.lan && find(s.lan)) ? s.lan : autoPick('');
      secondary = '';
      if (s.bilingual && tracks.length > 1) {
        if (s.secondLan && s.secondLan !== primary && find(s.secondLan)) secondary = s.secondLan;
        else secondary = autoPickSecond(primary);
      }
      if (secondary === primary) secondary = '';
    }

    function parseCues(json) {
      var body = json && Array.isArray(json.body) ? json.body : [];
      var out = [];
      for (var i = 0; i < body.length; i++) {
        var it = body[i];
        if (!it) continue;
        var from = Number(it.from), to = Number(it.to);
        var text = typeof it.content === 'string' ? it.content.replace(/^\s+|\s+$/g, '') : '';
        if (!isFinite(from) || !isFinite(to) || !(to > from) || !text) continue;
        out.push({ from: from, to: to, text: text });
      }
      out.sort(function (a, b) { return a.from - b.from || a.to - b.to; });
      return out;
    }

    function load(lan) {
      var track = find(lan);
      if (!track || loading[lan]) return;
      var mine = ++token;
      loading[lan] = mine;
      delete failed[lan];
      var ac = null;
      try { ac = (typeof AbortController === 'function') ? new AbortController() : null; } catch (e) { ac = null; }
      if (ac && ac.signal) controllers[lan] = ac;
      renderLists();
      var opts = { method: 'GET', mode: 'cors', credentials: 'omit' };
      if (ac && ac.signal) opts.signal = ac.signal;
      fetch(track.url, opts).then(function (res) {
        if (!res.ok) throw new Error('HTTP ' + res.status);
        return res.json();
      }).then(function (json) {
        if (loading[lan] !== mine) return;
        delete loading[lan];
        cues[lan] = parseCues(json);
        if (DEBUG) log('subtitle loaded', lan, cues[lan].length);
        renderLists();
        tick(video.currentTime || 0, true);
      }).catch(function (err) {
        if (loading[lan] !== mine) return; // cancelled or superseded
        delete loading[lan];
        failed[lan] = true;
        if (DEBUG) warn('subtitle load failed', lan, err);
        renderLists();
        if ((lan === primary || lan === secondary) && cfg().enabled)
          toast('字幕「' + track.lanDoc + '」加载失败，点击语言可重试');
      });
    }

    function loadNeeded() {
      if (!cfg().enabled) return;
      if (primary && !cues[primary] && !loading[primary] && !failed[primary]) load(primary);
      if (secondary && secondary !== primary && !cues[secondary] && !loading[secondary] && !failed[secondary]) load(secondary);
    }

    function activeAt(list, t) {
      if (!list || !list.length) return '';
      var lo = 0, hi = list.length - 1, idx = -1;
      while (lo <= hi) {
        var mid = (lo + hi) >> 1;
        if (list[mid].from <= t) { idx = mid; lo = mid + 1; } else hi = mid - 1;
      }
      if (idx < 0) return '';
      var parts = [];
      for (var i = idx; i >= 0 && i > idx - 8; i--) {
        var c = list[i];
        if (t >= c.from && t < c.to) parts.unshift(c.text);
      }
      return parts.join('\n');
    }

    function paint(a, b) {
      if (!el.subtitleLayer) return;
      a = a || ''; b = b || '';
      if (a !== lastA) {
        lastA = a;
        el.subPrimary.textContent = a;
        el.subPrimary.hidden = !a;
        if (a) restartFade(el.subPrimary);
      }
      if (b !== lastB) {
        lastB = b;
        el.subSecondary.textContent = b;
        el.subSecondary.hidden = !b;
        if (b) restartFade(el.subSecondary);
      }
      el.subtitleLayer.hidden = !(a || b);
    }

    function restartFade(line) {
      if (!cfg().fade || !line) return;
      line.style.animation = 'none';
      void line.offsetWidth;
      line.style.animation = '';
    }

    function hide() {
      lastA = ''; lastB = '';
      if (el.subPrimary) { el.subPrimary.textContent = ''; el.subPrimary.hidden = true; }
      if (el.subSecondary) { el.subSecondary.textContent = ''; el.subSecondary.hidden = true; }
      if (el.subtitleLayer) el.subtitleLayer.hidden = true;
    }

    function tick(t, force) {
      var s = cfg();
      if (!s.enabled || state.isLive || !tracks.length) { if (force || lastA || lastB) hide(); return; }
      var a = activeAt(cues[primary], t);
      var b = secondary ? activeAt(cues[secondary], t) : '';
      paint(a, b);
    }

    function applyStyle() {
      var s = cfg();
      if (!el.subtitleLayer) return;
      var scale = snapSize(num(s.fontScale, 100)) / 100;
      var opacity = clamp(num(s.opacity, 87), 10, 100) / 100;
      el.subtitleLayer.style.setProperty('--sub-scale', String(scale));
      el.subtitleLayer.style.setProperty('--sub-bg-opacity', String(opacity));
      el.subtitleLayer.style.setProperty('--sub-color', colorHex(s.color));
      el.subtitleLayer.style.setProperty('--sub-weight', s.bold ? '700' : '400');
      el.subtitleLayer.setAttribute('data-shadow', String(Math.round(clamp(num(s.shadow, 0), 0, 3))));
      el.subtitleLayer.setAttribute('data-position', validPosition(s.position));
      el.subtitleLayer.setAttribute('data-fade', s.fade ? '1' : '0');
      layout();
    }

    /* Base font size tracks the frame height; the control-row height tells the
       layer how far to lift while the toolbar is visible. */
    function layout() {
      if (!el.frame) return;
      var h = el.frame.getBoundingClientRect().height || 0;
      if (h > 0) {
        // 等比缩放: on follows the frame height, off keeps a fixed 24px base.
        var scaled = cfg().scale !== false;
        el.frame.style.setProperty('--sub-base', (scaled ? clamp(h * 0.048, 15, 52) : 24).toFixed(2) + 'px');
      }
      // Clear the chapter labels and the seek row only. Parking the line above
      // the whole control panel left it far too high in the picture.
      var fr = el.frame.getBoundingClientRect();
      var seek = el.seekArea ? el.seekArea.getBoundingClientRect() : null;
      if (fr.height > 0 && seek && seek.height > 0) {
        el.frame.style.setProperty('--sub-controls',
          Math.max(40, fr.bottom - seek.top + 26).toFixed(1) + 'px');
      }
    }

    function optionRow(track, active, second) {
      var b = document.createElement('button');
      b.type = 'button';
      b.className = 'opt' + (active ? ' active' : '');
      b.setAttribute('role', 'menuitemradio');
      b.setAttribute('aria-checked', active ? 'true' : 'false');
      var main = document.createElement('span');
      main.className = 'opt-main';
      var name = document.createElement('span');
      name.className = 'opt-name';
      name.textContent = track.lanDoc || track.lan;
      main.appendChild(name);
      if (track.ai) {
        var ai = document.createElement('span');
        ai.className = 'opt-ai';
        ai.textContent = 'AI';
        main.appendChild(ai);
      }
      if (loading[track.lan]) {
        var ld = document.createElement('span');
        ld.className = 'opt-note';
        ld.textContent = '加载中';
        main.appendChild(ld);
      } else if (failed[track.lan]) {
        var fl = document.createElement('span');
        fl.className = 'opt-note opt-note-fail';
        fl.textContent = '加载失败';
        main.appendChild(fl);
      }
      b.appendChild(main);
      b.insertAdjacentHTML('beforeend', CHECK_SVG);
      b.addEventListener('click', function (e) {
        if (e) e.stopPropagation();
        if (second) chooseSecond(track.lan); else choose(track.lan);
      });
      return b;
    }

    function renderLists() {
      if (!el.ccList) return;
      var s = cfg();
      el.ccEmpty.hidden = tracks.length > 0;
      el.ccList.textContent = '';
      for (var i = 0; i < tracks.length; i++) {
        el.ccList.appendChild(optionRow(tracks[i], tracks[i].lan === primary, false));
      }
      var secondOn = !!(s.bilingual && tracks.length > 1);
      el.ccSecond.hidden = !secondOn;
      el.ccSecondList.textContent = '';
      if (secondOn) {
        for (var j = 0; j < tracks.length; j++) {
          if (tracks[j].lan === primary) continue;
          el.ccSecondList.appendChild(optionRow(tracks[j], tracks[j].lan === secondary, true));
        }
      }
    }

    function syncControls() {
      if (!el.ccBtn) return;
      var s = cfg();
      var has = tracks.length > 0;
      var multi = tracks.length > 1;
      el.ccBtn.classList.toggle('cc-on', !!s.enabled && has);
      el.ccBtn.classList.toggle('unavailable', !has);
      el.ccBtn.setAttribute('data-tip', has ? ('字幕 · ' + (s.enabled ? '已开启' : '已关闭')) : '本视频暂无字幕');
      el.ccEnabled.setAttribute('aria-checked', String(!!s.enabled));
      el.ccEnabled.disabled = !has;
      el.ccBilingual.setAttribute('aria-checked', String(!!s.bilingual && multi));
      el.ccBilingual.disabled = !multi;

      markGroup(el.ccSizes, 'data-font-scale', String(snapSize(num(s.fontScale, 100))));
      markGroup(el.ccColors, 'data-color', String(s.color || '16777215'));
      markGroup(el.ccShadows, 'data-shadow', String(Math.round(clamp(num(s.shadow, 0), 0, 3))));
      markGroup(el.ccPositions, 'data-position', validPosition(s.position));
      if (el.ccScale) el.ccScale.setAttribute('aria-checked', String(s.scale !== false));
      if (el.ccBold) el.ccBold.setAttribute('aria-checked', String(!!s.bold));
      if (el.ccFade) el.ccFade.setAttribute('aria-checked', String(!!s.fade));

      var op = Math.round(clamp(num(s.opacity, 87), 10, 100));
      el.ccOpacity.value = String(op);
      el.ccOpacity.style.setProperty('--fill', Math.round(((op - 10) / 90) * 100) + '%');
      el.ccOpacityVal.textContent = op + '%';
    }

    function refresh() {
      resolve();
      loadNeeded();
      renderLists();
      syncControls();
      applyStyle();
      tick(video.currentTime || 0, true);
    }

    function setTracks(list) {
      abortAll();
      token++;
      loading = {};
      failed = {};
      cues = {};
      primary = ''; secondary = '';
      tracks = sanitize(list);
      hide();
      refresh();
    }

    function clear() {
      abortAll();
      token++;
      tracks = []; cues = {}; loading = {}; failed = {};
      primary = ''; secondary = '';
      hide();
      renderLists();
      syncControls();
    }

    function choose(lan) {
      if (!find(lan)) return;
      var s = cfg();
      s.enabled = true;
      s.lan = lan;
      delete failed[lan];
      queueSettings();
      refresh();
      wake();
    }

    function chooseSecond(lan) {
      if (!find(lan) || lan === primary) return;
      var s = cfg();
      s.bilingual = true;
      s.secondLan = lan;
      delete failed[lan];
      queueSettings();
      refresh();
      wake();
    }

    function setEnabled(on) {
      var s = cfg();
      s.enabled = !!on;
      queueSettings();
      refresh();
      wake();
    }

    function setBilingual(on) {
      var s = cfg();
      if (on && tracks.length < 2) {
        toast('本视频没有可用的第二字幕');
        syncControls();
        return;
      }
      s.bilingual = !!on;
      if (on && (!s.secondLan || s.secondLan === primary || !find(s.secondLan))) {
        s.secondLan = autoPickSecond(primary) || '';
      }
      queueSettings();
      refresh();
      wake();
    }

    function queueSettings() {
      if (sendTimer) return;
      sendTimer = setTimeout(function () {
        sendTimer = 0;
        var s = cfg();
        Bridge.send('subtitle-settings', {
          settings: {
            enabled: !!s.enabled,
            lan: s.lan || '',
            bilingual: !!s.bilingual,
            secondLan: s.secondLan || '',
            fontScale: snapSize(num(s.fontScale, 100)),
            opacity: Math.round(clamp(num(s.opacity, 87), 10, 100)),
            color: String(s.color || '16777215'),
            shadow: Math.round(clamp(num(s.shadow, 0), 0, 3)),
            position: validPosition(s.position),
            scale: s.scale !== false,
            bold: !!s.bold,
            fade: !!s.fade,
          },
        });
      }, 260);
    }

    /* One official style field changed from the settings panel. */
    function setStyle(field, value) {
      cfg()[field] = value;
      queueSettings();
      refresh();
      wake();
    }

    /* 恢复默认设置: the official subtitle style defaults. */
    function resetStyle() {
      var s = cfg();
      s.fontScale = 100;
      s.opacity = 87;
      s.color = '16777215';
      s.shadow = 0;
      s.position = 'bottom-center';
      s.scale = true;
      s.bold = false;
      s.fade = false;
      queueSettings();
      refresh();
      wake();
    }

    function settingsChanged() { refresh(); }

    return {
      setTracks: setTracks, clear: clear, refresh: refresh, tick: tick, layout: layout,
      applyStyle: applyStyle, syncControls: syncControls, renderLists: renderLists,
      setEnabled: setEnabled, setBilingual: setBilingual, choose: choose, queueSettings: queueSettings,
      chooseSecond: chooseSecond, setStyle: setStyle, resetStyle: resetStyle,
      settingsChanged: settingsChanged,
      count: function () { return tracks.length; },
      state: function () { return { primary: primary, secondary: secondary, tracks: tracks.length, loaded: Object.keys(cues).length }; },
    };
  })();

  /* ---- 5. high-energy curve -------------------------------------------- */

  var Heat = (function () {
    var canvas = el.heat;
    var ctx = canvas.getContext('2d');
    var data = null;
    // Watched ranges are added only while frames are really playing forward.
    // They are kept separately from the playhead: seeking never colours the gap or
    // erases a range that has already been watched.
    var watched = [];
    var RANGE_GAP = 0.001;
    var lastObserved = NaN, observedAt = 0, lastObservedRate = 1;
    var lastPaintAt = 0;

    function heatNow() {
      return (window.performance && typeof performance.now === 'function') ? performance.now() : Date.now();
    }

    function addRange(a, b) {
      a = Math.max(0, a); b = Math.max(0, b);
      if (!(b > a + 0.00001)) return false;
      var covered = false;
      for (var i = 0; i < watched.length; i++) {
        if (watched[i][0] <= a + RANGE_GAP && watched[i][1] >= b - RANGE_GAP) { covered = true; break; }
      }
      var merged = [], cur = [a, b];
      for (var j = 0; j < watched.length; j++) {
        var r = watched[j];
        if (r[1] < cur[0] - RANGE_GAP) merged.push(r);
        else if (r[0] > cur[1] + RANGE_GAP) { merged.push(cur); cur = [r[0], r[1]]; }
        else { cur[0] = Math.min(cur[0], r[0]); cur[1] = Math.max(cur[1], r[1]); }
      }
      merged.push(cur);
      watched = merged;
      return !covered;
    }

    function resetMark() { lastObserved = NaN; }

    // Called on every animation frame, including paused/seeking frames so the
    // baseline follows the playhead without crediting skipped time.
    function observe(t, seeking) {
      if (state.isLive || !(t >= 0) || !isFinite(t)) { resetMark(); return; }
      var now = heatNow();
      var ready = !seeking && !video.seeking && !video.paused && video.readyState >= 2 && isFinite(video.duration) && video.currentTime < video.duration;
      if (video.ended) {
        if (!seeking && isFinite(lastObserved)) finish();
        resetMark();
        return;
      }
      if (!ready) { lastObserved = t; observedAt = now; lastObservedRate = 1; return; }
      var rate = Math.abs(Number(video.playbackRate));
      if (!(rate > 0) || !isFinite(rate)) rate = 1;
      if (isFinite(lastObserved)) {
        var dt = t - lastObserved, wall = Math.max(0, (now - observedAt) / 1000);
        // Normal playback advances at most playbackRate * elapsed wall time.
        // A larger forward jump is a seek, not watched video.
        if (dt > 0 && dt <= wall * rate + 0.3) {
          lastObservedRate = rate;
          if (addRange(lastObserved, t) && now - lastPaintAt >= 70) { draw(); }
        }
      }
      lastObserved = t; observedAt = now; lastObservedRate = rate;
    }

    // onEnded can arrive before the next frame; account for the final stretch
    // only when it is consistent with the elapsed playback time.
    function finish() {
      if (state.isLive || !isFinite(lastObserved)) return;
      var t = Number(video.currentTime);
      if (!(t >= 0) || !isFinite(t)) { resetMark(); return; }
      var now = heatNow(), wall = Math.max(0, (now - observedAt) / 1000);
      if (t > lastObserved && t - lastObserved <= wall * Math.max(1, lastObservedRate) + 0.3) addRange(lastObserved, t);
      resetMark();
      if (data) draw();
    }

    function set(h, keepWatched) {
      data = (h && Array.isArray(h.values) && h.values.length) ? h : null;
      if (!keepWatched) watched = [];
      resetMark();
      draw();
    }

    function draw(progressSeconds) {
      if (!canvas) return;
      var rect = canvas.getBoundingClientRect();
      var W = Math.round(rect.width), Hh = Math.round(rect.height);
      if (!W || !Hh) return;
      var dpr = clamp(window.devicePixelRatio || 1, 1, 3);
      canvas.width = Math.round(W * dpr);
      canvas.height = Math.round(Hh * dpr);
      ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
      ctx.clearRect(0, 0, W, Hh);
      lastPaintAt = heatNow();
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

      function paintArea(color) {
        ctx.beginPath();
        ctx.moveTo(pts[0][0], pts[0][1]);
        for (var p = 1; p < pts.length; p++) {
          var px = pts[p - 1], cx = pts[p];
          ctx.quadraticCurveTo(px[0], px[1], (px[0] + cx[0]) / 2, (px[1] + cx[1]) / 2);
        }
        ctx.lineTo(pts[pts.length - 1][0], pts[pts.length - 1][1]);
        ctx.lineTo(W, Hh);
        ctx.lineTo(0, Hh);
        ctx.closePath();
        ctx.fillStyle = color;
        ctx.fill();
      }

      // Bilibili's energy graph is a flat, evenly translucent silhouette (not a
      // bright outlined curve over a fading gradient). Its colours are white for
      // the unplayed area and the app accent for genuinely watched intervals.
      // Keep the whole silhouette at one raised opacity; no stroke, glow or fade.
      paintArea('rgba(255,255,255,0.44)');
      if (watched.length) {
        ctx.save();
        ctx.beginPath();
        var any = false;
        for (var w = 0; w < watched.length; w++) {
          var x1 = clamp(watched[w][0] / dur, 0, 1) * W;
          var x2 = clamp(watched[w][1] / dur, 0, 1) * W;
          if (x2 - x1 > 0.01) { ctx.rect(x1, 0, x2 - x1, Hh); any = true; }
        }
        if (!any) { ctx.restore(); return; }
        ctx.clip();
        // Replace, rather than stack on top of, the white base in watched spans.
        // This keeps the official flat overlay shape without a milky cast and uses
        // the same live accent as the rest of the player chrome.
        ctx.clearRect(0, 0, W, Hh);
        var accentRgb = '251, 114, 153';
        try {
          var resolved = getComputedStyle(document.documentElement).getPropertyValue('--accent-rgb').trim();
          if (/^\d{1,3}(,\s*\d{1,3}){2}$/.test(resolved)) accentRgb = resolved;
        } catch (err) { /* keep the default accent when computed styles are unavailable */ }
        paintArea('rgba(' + accentRgb + ',0.56)');
        ctx.restore();
      }
    }

    function clear() { data = null; watched = []; resetMark(); draw(); }
    return { set: set, draw: draw, clear: clear, observe: observe, resetMark: resetMark, finish: finish };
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

    /* The videoshot index lists the time (seconds) of every thumbnail cell in order,
       across all sprite sheets: cell k lives in sheet floor(k / (xLen*yLen)) at
       cell k % (xLen*yLen), i.e. column k % xLen and row floor(k / xLen) within it.
       Picking the sheet from index[] directly (as if index were per image) showed the
       wrong sheet/cell, so the preview image never matched the hovered time. */
    var cell = 0;
    if (idx.length) {
      var lo = 0, hi = idx.length - 1, best = 0;
      while (lo <= hi) {
        var mid = (lo + hi) >> 1;
        if (num(idx[mid], 0) <= t) { best = mid; lo = mid + 1; } else { hi = mid - 1; }
      }
      cell = best;
      if (num(idx[cell], 0) > t) cell = 0;
    } else {
      cell = Math.max(0, Math.floor(t));
    }
    var total = idx.length ? idx.length : sb.images.length * perSprite;
    if (!(total > 0)) return null;
    if (cell > total - 1) cell = total - 1;
    if (cell < 0) cell = 0;

    var s = Math.floor(cell / perSprite);
    if (s > sb.images.length - 1) s = sb.images.length - 1;
    if (s < 0) s = 0;
    var within = cell - s * perSprite;
    if (within < 0) within = 0;
    if (within > perSprite - 1) within = perSprite - 1;
    var image = sb.images[s] || sb.images[0];
    if (!image) return null;

    return {
      image: image, col: within % xLen, row: Math.floor(within / xLen),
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
    var sp = (state.settings.assist.enabled && state.settings.assist.sponsorBlock
      && state.settings.assist.sponsorMarkers) ? sponsorAt(time) : null;
    if (el.previewSponsor) {
      el.previewSponsor.hidden = !sp;
      if (sp) {
        var spMeta = SPONSOR_META[sp.category];
        el.previewSponsorText.textContent = spMeta ? spMeta.label : sp.category;
        el.previewSponsorDot.style.background = SPONSOR_COLORS[sp.category] || 'var(--accent)';
      }
    }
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
    cancelSeekWait();
    SpeedMeter.stop();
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
    var hlsJs = media.hlsJs;
    media.hlsJs = null;
    if (hlsJs) {
      try { hlsJs.destroy(); } catch (e) { /* noop */ }
    }
    media.hls = false;
    try { video.pause(); } catch (e) { /* noop */ }
    try { video.removeAttribute('src'); video.load(); } catch (e) { /* noop */ }
    clearStallWatchdog();
    // A new source starts fresh; only a painted VOD position may reveal this line.
    el.stage.classList.remove('has-idle-progress');
    el.idleProgressPlayed.style.width = '0%';
    lastPct = -1;
    lastBufPct = -1;
  }

  function setupSource() {
    if (!state.url) { fail('缺少播放地址'); return; }
    setBuffering(true, '加载中…');
    SpeedMeter.begin(state.kind);
    try {
      if (state.kind === 'flv') setupFlv();
      else if (state.kind === 'hls' || state.kind === 'mp4') setupHls();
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
    SpeedMeter.useDash(p);

    var ev = dashjs.MediaPlayer.events;
    if (ev) {
      if (ev.ERROR) p.on(ev.ERROR, function (e) { onDashError(e, p); });
      if (ev.PLAYBACK_WAITING) p.on(ev.PLAYBACK_WAITING, function () { setBuffering(true); });
      if (ev.PLAYBACK_PLAYING) p.on(ev.PLAYBACK_PLAYING, function () { setBuffering(false); clearStallWatchdog(); });
      if (ev.PLAYBACK_PAUSED) p.on(ev.PLAYBACK_PAUSED, function () { sendState(true); });
      if (ev.STREAM_INITIALIZED) p.on(ev.STREAM_INITIALIZED, function () { setBuffering(false); maybeAutoStart(); });
      if (ev.BUFFER_EMPTY) p.on(ev.BUFFER_EMPTY, function () { armStallWatchdog(); });
      if (ev.BUFFER_LOADED) p.on(ev.BUFFER_LOADED, function () { setBuffering(false); });
    }
    p.attachSource(state.url);
  }

  function onDashError(e, source) {
    /* A torn-down instance can emit a late error after the next video loaded. */
    if (source && media.dash !== source) return;
    var err = (e && e.error) ? e.error : {};
    var msg = err.message || err.error || (typeof e.error === 'string' ? e.error : '');
    if (typeof msg !== 'string') msg = msg ? String(msg) : '';
    // Keep technical details (including signed stream URLs) in the dev console,
    // and show the viewer an actionable message instead.
    if (msg) warn('dash error:', msg, e);
    // A paused VOD can outlive its signed stream address; recover from an error at any
    // point instead of only before the first frame. retry() now asks the host for a
    // fresh address. Live keeps its own refresh loop and only retries here before load.
    if ((!state.isLive || !state.loaded || state.resumeSeekPending) && state.recoveries < 2 && !state.retryScheduled) {
      state.recoveries += 1;
      state.retryScheduled = true;
      toast('视频连接中断，正在重试…');
      setTimeout(function () {
        state.retryScheduled = false;
        retry();
      }, 450);
      return;
    }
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

    var token = state.loadToken;
    var ev = flvjs.Events;
    if (ev && ev.ERROR) {
      p.on(ev.ERROR, function (type, detail) {
        // A torn-down player can emit a late error (e.g. CodecUnsupported while its
        // MediaSource is being detached) after a quality switch already replaced it
        // with the native HLS pipeline; never let that stale error cover the new stream.
        if (media.flv !== p || token !== state.loadToken) return;
        if (live && detail === 'HttpStatusCodeInvalid') {
          var firstFailure = !state.liveAutoRecovering;
          state.liveAutoRecovering = true;
          if (!firstFailure) fail('直播地址异常，将自动重试');
          scheduleLiveRefresh(firstFailure ? 0 : LIVE_AUTO_RETRY_MS);
          return;
        }
        var tail = detail || type || '';
        fail('FLV 播放出错' + (tail ? '：' + tail : ''));
      });
    }
    if (ev && ev.MEDIA_INFO) p.on(ev.MEDIA_INFO, function () {
      if (media.flv !== p || token !== state.loadToken) return;
      stopLiveRecovery();
      setBuffering(false);
    });
    if (ev && ev.STATISTICS_INFO) {
      p.on(ev.STATISTICS_INFO, function (info) {
        if (info && info.speed > 0) { clearStallWatchdog(); SpeedMeter.reportFlv(info.speed); }
      });
    }
    p.load();
    maybeAutoStart();
  }

  function setupHls() {
    // Native HLS (WKWebView on macOS) lets the media element fetch the playlist itself.
    // Chromium/WebView2 has no native HLS, so play it through hls.js + MSE; that is also
    // the only path that decodes the HEVC fMP4 live tiers (4K) there.
    var native = !!(video.canPlayType && video.canPlayType('application/vnd.apple.mpegurl'));
    if (state.kind === 'hls' && !native && typeof window.Hls !== 'undefined' &&
        typeof window.Hls.isSupported === 'function' && window.Hls.isSupported()) {
      setupHlsJs();
      return;
    }
    media.hls = true;
    video.src = state.url;
    try { video.load(); } catch (e) { /* noop */ }
    maybeAutoStart();
  }

  function setupHlsJs() {
    var Hls = window.Hls;
    var live = !!state.isLive;
    var token = state.loadToken;
    var p = new Hls({
      enableWorker: true,
      lowLatencyMode: false,
      backBufferLength: 30,
      maxBufferLength: live ? 30 : 60,
      maxMaxBufferLength: live ? 60 : 120,
      liveSyncDurationCount: 3,
      liveMaxLatencyDurationCount: 10,
      manifestLoadingTimeOut: 10000,
      manifestLoadingMaxRetry: 2,
      manifestLoadingRetryDelay: 800,
      levelLoadingTimeOut: 10000,
      levelLoadingMaxRetry: 4,
      fragLoadingTimeOut: 20000,
      fragLoadingMaxRetry: 4,
      fragLoadingRetryDelay: 800,
    });
    media.hlsJs = p;
    var ev = Hls.Events || {};
    var errors = Hls.ErrorTypes || {};
    function isCurrent() { return media.hlsJs === p && token === state.loadToken; }

    if (ev.MEDIA_ATTACHED) p.on(ev.MEDIA_ATTACHED, function () {
      if (!isCurrent()) return;
      try { p.loadSource(state.url); } catch (e) { fail('HLS 播放出错：' + (e && e.message ? e.message : String(e))); }
    });
    if (ev.MANIFEST_PARSED) p.on(ev.MANIFEST_PARSED, function () {
      if (!isCurrent()) return;
      maybeAutoStart();
    });
    if (ev.FRAG_BUFFERED) p.on(ev.FRAG_BUFFERED, function () {
      if (!isCurrent()) return;
      stopLiveRecovery();
      setBuffering(false);
    });
    if (ev.ERROR) p.on(ev.ERROR, function (event, data) {
      if (!isCurrent()) return;
      if (!(data && data.fatal)) {
        if (data && data.details) warn('hls error (non-fatal):', data.details);
        return;
      }
      var detail = String((data && (data.details || data.type)) || '');
      var type = String((data && data.type) || '');
      warn('hls error (fatal):', type, detail, data);
      // HEVC can be advertised by the API but not decodable by this GPU/driver (MSE codec
      // rejection, SourceBuffer error, media error on the first append). Hand the choice
      // back to the room page so it falls back to the next compatible tier instead of
      // retrying this same stream every few seconds.
      var codecFailure = /codec/i.test(detail) || /bufferappend/i.test(detail) ||
        type === (errors.MEDIA_ERROR || 'mediaError') || type === 'mediaError';
      if (live && codecFailure && !state.loaded && !state.codecFallbackPending) {
        triggerLiveCodecFallback();
        return;
      }
      fail('HLS 播放出错' + (detail ? '：' + detail : ''));
    });
    p.attachMedia(video);
  }

  function maybeAutoStart() {
    if (state.resumeSeekPending) return;
    if (!state.autoPlayPending) return;
    state.autoPlayPending = false;
    state.autoStarted = true;
    var p = video.play();
    if (p && typeof p.catch === 'function') {
      p.catch(function (err) {
        log('autoplay rejected', err && err.name);
        state.autoStarted = false;
        dismissBoot();
        if (state.loaded) showCenterPlay(true);
      });
    }
  }

  /* The native host keeps its web view hidden behind a loading gate until this
     event. Reveal it as soon as the native entry surface has painted: from then on
     that surface (not an opaque native overlay above AwAUI) owns every loading state. */
  var presentTimer = 0;
  var firstFrameCallback = 0;
  /* Continue the AwAUI entry spinner's angle rather than starting this one at 12 o'clock.
     Drive the native ring from the same 850 ms turn referenced to the wall clock. */
  var bootSpinner = el.boot ? el.boot.querySelector('.spinner') : null;
  var bootSpinShown = true;
  function syncBootSpinner() {
    if (!bootSpinner || !el.boot) return;
    var visible = !el.boot.hidden;
    if (visible) {
      var phase = Date.now() % 850;
      bootSpinner.style.transform = 'rotate(' + (phase * 360 / 850).toFixed(2) + 'deg)';
    }
    if (visible !== bootSpinShown) {
      bootSpinShown = visible;
      bootSpinner.style.visibility = visible ? '' : 'hidden';
    }
  }
  syncBootSpinner();
  function schedulePresent(mode, delay) {
    if (presentTimer) clearTimeout(presentTimer);
    var token = state.loadToken;
    presentTimer = setTimeout(function () {
      presentTimer = 0;
      if (token !== state.loadToken || (mode !== 'boot' && !state.loaded) || state.error) return;
      Bridge.send('present', { mode: mode });
    }, delay);
  }
  /* Once the first real frame is on screen, the old translucent loading layer must not
     resurface underneath it when `playing` races the frame callback or DASH emits a
     transient wait during startup. It stays suppressed until the stream genuinely stalls. */
  var bufferUiTimer = 0;
  var BUFFER_UI_DELAY = 320;
  var STARTUP_GRACE_MS = 1400;
  var SEEK_UI_MIN_MS = 180;
  var seekWaitToken = 0, seekWaitTimer = 0, seekFallbackTimer = 0;
  var seekWaitActive = false, seekWaitObserved = false, seekWaitPresented = false;
  var seekWaitShownAt = 0;
  var seekGestureOrigin = 0;
  /* Seek loading is tied to the user jump, not the debounced stall loader. It is
     visible immediately, survives seeked/canplay/playing, and retires once the
     destination frame has been presented (or the seeked fallback settles). */
  function clearSeekWaitTimers() {
    if (seekWaitTimer) { clearTimeout(seekWaitTimer); seekWaitTimer = 0; }
    if (seekFallbackTimer) { clearTimeout(seekFallbackTimer); seekFallbackTimer = 0; }
  }
  function cancelSeekWait() {
    seekWaitToken += 1;
    seekWaitActive = false;
    el.stage.classList.remove('seek-loading');
    seekWaitObserved = false;
    seekWaitPresented = false;
    clearSeekWaitTimers();
  }
  function beginSeekWait() {
    if (!state.loaded || state.isLive || state.error || (el.boot && !el.boot.hidden)) return 0;
    clearSeekWaitTimers();
    if (bufferUiTimer) { clearTimeout(bufferUiTimer); bufferUiTimer = 0; }
    seekWaitToken += 1;
    seekWaitActive = true;
    seekWaitObserved = false;
    seekWaitPresented = false;
    seekWaitShownAt = nowMs();
    state.buffering = false;
    clearStallWatchdog();
    el.loading.classList.add('seek-loading');
    el.stage.classList.add('seek-loading');
    el.loadingText.textContent = '跳转中…';
    el.loading.hidden = false;
    SpeedMeter.sync();
    var token = seekWaitToken;
    // Paused or already-buffered seeks may not deliver a fresh frame callback.
    // Keep the spinner while WebKit is still seeking, then retire it safely.
    function seatFallback(delay) {
      seekFallbackTimer = setTimeout(function () {
        seekFallbackTimer = 0;
        if (token !== seekWaitToken || !seekWaitActive) return;
        if (video.seeking) { seatFallback(250); return; }
        seekWaitObserved = true;
        seekWaitPresented = true;
        settleSeekWait(token);
      }, delay);
    }
    seatFallback(900);
    return seekWaitToken;
  }
  function armSeekWaitFrame(token) {
    if (!token || token !== seekWaitToken || !seekWaitActive) return;
    if (typeof video.requestVideoFrameCallback !== 'function') return;
    video.requestVideoFrameCallback(function () {
      if (token !== seekWaitToken || !seekWaitActive) return;
      // A freshly presented destination frame supersedes the transient stall.
      seekWaitObserved = true;
      seekWaitPresented = true;
      state.buffering = false;
      clearStallWatchdog();
      settleSeekWait(token);
    });
  }
  function onSeekWaitSeeked() {
    if (!seekWaitActive) return;
    var token = seekWaitToken;
    seekWaitObserved = true;
    if (typeof video.requestVideoFrameCallback !== 'function') seekWaitPresented = true;
    if (!seekWaitPresented && !seekFallbackTimer) {
      // WebKit normally delivers rVFC right after seeked; do not strand the
      // spinner if a paused/audio-only destination never produces one.
      seekFallbackTimer = setTimeout(function () {
        seekFallbackTimer = 0;
        if (token !== seekWaitToken || !seekWaitActive || seekWaitPresented) return;
        seekWaitPresented = true;
        settleSeekWait(token);
      }, 320);
    }
    settleSeekWait(token);
  }
  function settleSeekWait(token) {
    if (token !== seekWaitToken || !seekWaitActive || !seekWaitObserved || !seekWaitPresented) return;
    if (seekWaitTimer) return;
    var remain = SEEK_UI_MIN_MS - Math.max(0, nowMs() - seekWaitShownAt);
    if (remain > 0) {
      seekWaitTimer = setTimeout(function () {
        seekWaitTimer = 0;
        finishSeekWait(token);
      }, remain);
      return;
    }
    finishSeekWait(token);
  }
  function finishSeekWait(token) {
    if (token !== seekWaitToken || !seekWaitActive) return;
    seekWaitActive = false;
    clearSeekWaitTimers();
    el.stage.classList.remove('seek-loading');
    el.loading.classList.remove('seek-loading');
    if (!state.buffering) {
      el.loading.hidden = true;
    }
    SpeedMeter.sync();
  }
  function hideRefreshCover() {
    if (!el.refreshCover) return;
    el.refreshCover.hidden = true;
    el.refreshCover.removeAttribute('src');
  }
  function dismissBoot() {
    if (state.quietLoad) {
      try { video.removeAttribute('poster'); } catch (e) { /* noop */ }
      hideRefreshCover();
    }
    state.quietLoad = false;
    if (el.boot) el.boot.hidden = true;
    syncBootSpinner();
    cancelSeekWait();
    if (bufferUiTimer) { clearTimeout(bufferUiTimer); bufferUiTimer = 0; }
    el.loading.hidden = true;
    el.loading.classList.remove('seek-loading');
    state.buffering = false;
    state.startedAt = nowMs();
    clearStallWatchdog();
    SpeedMeter.sync();
  }
  /* A decoded frame is not necessarily a painted one (especially across the native
     view reveal). Wait for WebKit to hand a real frame to the compositor before
     lifting the entry surface, so the viewer sees one direct gate -> picture swap. */
  function armFirstFrame(token) {
    if (typeof video.requestVideoFrameCallback !== 'function') return;
    firstFrameCallback = video.requestVideoFrameCallback(function () {
      firstFrameCallback = 0;
      if (token !== state.loadToken || state.error) return;
      if (state.settings.autoPlay && video.paused && state.loadToken === token) {
        armFirstFrame(token);
        return;
      }
      dismissBoot();
    });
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
      if (!state.isLive) toast('连接中断，正在重试…');
      retry();
    }, 9000);
  }
  function clearStallWatchdog() { if (stallTimer) { clearTimeout(stallTimer); stallTimer = 0; } }

  /* ---- 8. transport api ------------------------------------------------- */

  function play() {
    if (!state.loaded) return;
    state.liveUserPaused = false;
    var p = video.play();
    resumeAudioGraph();
    if (p && typeof p.catch === 'function') {
      p.catch(function (err) {
        if (err && err.name === 'NotAllowedError') showCenterPlay(true);
        else log('play failed', err && err.message);
      });
    }
  }
  function pause() { state.liveUserPaused = true; try { video.pause(); } catch (e) { /* noop */ } }
  function toggle() { if (video.paused || video.ended) play(); else pause(); }

  // Live playback is meant to run continuously. If the media element pauses on its own
  // (system sleep, focus change, a transient decoder stall), resume unless the viewer
  // pressed pause explicitly. Returns true when a resume was requested.
  function resumeLiveIfNeeded() {
    if (!state.isLive || state.liveUserPaused || state.error || !state.loaded) return false;
    if (!video.paused || video.ended) return false;
    var p = video.play();
    if (p && typeof p.catch === 'function') p.catch(function () { /* next user gesture can retry */ });
    return true;
  }

  // One resume attempt can be rejected while the page is still coming back from the
  // background, or the decoder can pause again right after. Live rooms therefore keep
  // nudging themselves back to playing until they play, the viewer pauses them, or a
  // load/error takes over.
  var liveResumeWatch = 0;
  function armLiveResumeWatch() {
    if (liveResumeWatch) return;
    liveResumeWatch = setInterval(function () {
      if (!state.isLive || !state.loaded || state.liveUserPaused || state.error) return;
      if (video.paused && !video.ended) resumeLiveIfNeeded();
    }, 1500);
  }

  function replayFromStart() {
    try { video.currentTime = 0; } catch (e) { /* noop */ }
    Heat.resetMark();
    Danmaku.seekTo(0);
    play();
  }

  function commitSeek(t, forceWait, resumeIfPaused) {
    var wasPaused = video.paused && !video.ended;
    var d = mediaDuration();
    if (d > 0) t = clamp(t, 0, Math.max(0, d - 0.08));
    else t = Math.max(0, t);
    var here = isFinite(video.currentTime) ? video.currentTime : 0;
    // Pointer seeking already wrote currentTime while dragging, so the final
    // release must still own the loading surface when the destination changed.
    var waitToken = (forceWait || Math.abs(here - t) > 0.05) ? beginSeekWait() : 0;
    try { video.currentTime = t; } catch (e) { if (waitToken) cancelSeekWait(); }
    if (waitToken) armSeekWaitFrame(waitToken);
    Heat.resetMark();
    Danmaku.seekTo(t);
    paintProgress(t, d);
    sendState(true);
    // Seeking invalidates the pending undo (its old position no longer matches the
    // user's new spot) and re-arms danmaku jump hints for the new timestamp.
    hideSkipUndo();
    state.dmSkip = { seen: {}, pending: null };
    // Bilibili resumes playback when the viewer seeks while paused. Only explicit user
    // seek paths pass resumeIfPaused; auto-skip / undo leave the paused state alone.
    if (resumeIfPaused && wasPaused && state.loaded && !state.isLive) play();
  }
  function seek(t) { t = num(t, NaN); if (isFinite(t)) commitSeek(t, undefined, true); }
  function seekBy(delta) {
    var d = mediaDuration();
    var t = (video.currentTime || 0) + delta;
    if (d > 0) t = clamp(t, 0, Math.max(0, d - 0.1));
    commitSeek(t, undefined, true);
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
    queueVolumeChanged();
  }

  /* 直播音量记忆: report the user's volume choice to the host. Dragging the slider fires
     an input event per step, so coalesce consecutive reports into ~130ms batches. */
  var volumeChangedAt = 0, volumeChangedTimer = 0;
  function queueVolumeChanged() {
    var t = nowMs();
    if (t - volumeChangedAt >= 120) {
      volumeChangedAt = t;
      Bridge.send('volume-changed', { volume: round3(state.volume) });
      return;
    }
    if (volumeChangedTimer) return;
    volumeChangedTimer = setTimeout(function () {
      volumeChangedTimer = 0;
      volumeChangedAt = nowMs();
      Bridge.send('volume-changed', { volume: round3(state.volume) });
    }, 130);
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
      try { video.defaultPlaybackRate = 1; video.playbackRate = 1; } catch (e) { /* noop */ }
      return;
    }
    var val = clamp(num(r, 1), 0.25, 4);
    state.rate = val;
    try { video.defaultPlaybackRate = val; video.playbackRate = val; } catch (e) { /* noop */ }
    updateRateUI();
    renderSpeeds();
    sendState(true);
    Bridge.send('rate-changed', { rate: val });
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
    syncHdrButton();
    if (window.PlayerEnhance) window.PlayerEnhance.apply(video, enhanceSettings(), state.isLive, state.animeHint);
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
    el.dmBtn.setAttribute('data-tip', enabled ? '关闭弹幕' : '开启弹幕');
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
      autoSimplify: !!d.autoSimplify, thirdParty: !!d.thirdParty,
    };
  }

  function setTheater(on) {
    var val = (typeof on === 'boolean') ? on : !state.theater;
    if (val === state.theater) return;
    state.theater = val;
    document.body.classList.toggle('theater', val);
    el.theaterBtn.classList.toggle('on', val);
    el.theaterBtn.setAttribute('aria-pressed', String(val));
    el.theaterBtn.setAttribute('data-tip', val ? '退出剧场模式' : '剧场模式');
    Bridge.send('theater-change', { value: val });
    sendState(true);
    wake();
    setTimeout(scheduleLayout, 240);
  }

  /* Fullscreen is owned by the native shell: WKWebView refuses DOM element
     fullscreen, so the page mirrors the host state and asks the shell to enter
     or leave its immersive player mode through the bridge. */
  function setFullscreen(on) {
    on = !!on;
    if (on === state.fullscreen) return;
    state.fullscreen = on;
    el.stage.classList.toggle('fullscreen-on', on);
    el.fullscreenBtn.setAttribute('aria-label', on ? '退出全屏' : '全屏');
    el.fullscreenBtn.setAttribute('data-tip', on ? '退出全屏' : '全屏');
    Bridge.send('fullscreen-change', { value: on });
    sendState(true);
    wake();
    setTimeout(scheduleLayout, 200);
  }

  function toggleFullscreen() { setFullscreen(!state.fullscreen); }

  /* ---- 9. native messages ----------------------------------------------- */

  // The native view changes video/comments before the new playurl resolves. Detach the
  // previous stream at once so it cannot keep playing under the new video's information;
  // the normal load message will replace this neutral boot state when it arrives.
  function prepareVideoLoad() {
    hideRefreshCover();
    teardownMedia();
    stopLiveRecovery();
    clearTimeout(state.liveRefreshTimer);
    state.liveRefreshTimer = 0;
    state.liveRefreshPending = false;
    Danmaku.clear();
    Subtitles.clear();
    Heat.clear();
    hideError();
    hidePreview();
    closePops();
    hideCtxMenu();
    closeToolPanels();
    try { video.removeAttribute('poster'); } catch (e) { /* noop */ }
    state.loadToken += 1;
    state.loaded = false;
    state.buffering = false;
    state.switching = false;
    state.resumeSeekPending = false;
    state.retryScheduled = false;
    state.autoPlayPending = false;
    state.autoStarted = false;
    state.startedAt = 0;
    state.isLive = false;
    state.quietLoad = false;
    state.url = '';
    state.audioUrl = null;
    state.title = '';
    state.subtitle = '';
    state.poster = '';
    state.duration = 0;
    state.startTime = 0;
    state.pendingStart = 0;
    state.chapters = [];
    state.sponsors = [];
    state.storyboard = null;
    state.heat = null;
    state.danmakuList = [];
    state.viewerCount = 0;
    renderViewerCount();
    el.stage.classList.remove('is-live');
    el.loading.hidden = true;
    el.loading.classList.remove('seek-loading');
    showCenterPlay(false);
    if (el.title) el.title.textContent = '正在加载视频…';
    if (el.subtitle) el.subtitle.textContent = '';
    if (el.boot) {
      el.bootText.textContent = '正在加载视频…';
      el.boot.hidden = false;
    }
    syncBootSpinner();
    scheduleLayout();
  }

  function handleLoad(p) {
    if (!p || typeof p !== 'object') return;

    /* A stream refresh requested by retry() must keep the automatic-retry budget (else a
       dead address loops forever) and the intent to resume playing. Any other load is a
       new playback episode with a fresh budget. */
    if (state.refreshTimer) { clearTimeout(state.refreshTimer); state.refreshTimer = 0; }
    var streamRefresh = !!state.refreshPending;
    state.refreshPending = false;
    var refreshResume = !!state.refreshResume;
    state.refreshResume = false;

    clearLiveAutoRetry();
    clearTimeout(state.liveRefreshTimer);
    state.liveRefreshTimer = 0;
    state.liveRefreshPending = false;

    var wasLive = state.isLive;
    var previousRoomId = state.roomId;
    var quiet = !!p.quiet && state.isLive && wasLive && state.loaded && !state.error;
    state.quietLoad = quiet;
    // Keep the current frame on screen while a quiet live refresh swaps the source:
    // grab it as a poster so tearing the media down never flashes black.
    var quietFrame = '';
    if (quiet) {
      try {
        if (video.readyState >= 2 && video.videoWidth > 0 && video.videoHeight > 0) {
          var snap = document.createElement('canvas');
          snap.width = video.videoWidth;
          snap.height = video.videoHeight;
          snap.getContext('2d').drawImage(video, 0, 0, snap.width, snap.height);
          quietFrame = snap.toDataURL('image/jpeg', 0.82);
        }
      } catch (e) { quietFrame = ''; }
    }
    hideRefreshCover();
    if (quiet && quietFrame && el.refreshCover) {
      el.refreshCover.src = quietFrame;
      el.refreshCover.hidden = false;
    }
    // A quality switch reloads the same video; keep what was already watched.
    var keepHeatProgress = state.switching && !state.isLive;
    teardownMedia();
    Subtitles.clear();
    hideError();
    hidePreview();
    try { video.removeAttribute('poster'); } catch (e) { /* noop */ }
    // Every load (including another video opened from the same host) starts on the
    // opaque boot surface, never on the legacy translucent loading overlay.
    state.startedAt = 0;
    state.buffering = false;
    cancelSeekWait();
    el.loading.hidden = true;
    el.loading.classList.remove('seek-loading');
    if (el.boot && !quiet) el.boot.hidden = false;
    setBuffering(true, '加载中…');
    closePops();
    hideCtxMenu();
    closeToolPanels();
    state.switching = false;
    state.loaded = false;
    state.resumeSeekPending = false;
    state.retryScheduled = false;
    state.codecFallbackPending = false;
    state.loadToken += 1;
    if (firstFrameCallback && typeof video.cancelVideoFrameCallback === 'function') {
      video.cancelVideoFrameCallback(firstFrameCallback);
      firstFrameCallback = 0;
    }
    state.viewerCount = 0;
    renderViewerCount();
    state.error = null;
    if (!streamRefresh) state.recoveries = 0;
    state.autoStarted = false;
    state.assist.key = null;
    state.assist.since = 0;
    state.assist.skipped = {};
    state.assist.active = null;
    state.dmSkip = { seen: {}, pending: null };
    endForwardHold(true);
    hideSkipUndo();
    state.isLive = !!p.isLive;
    state.liveUserPaused = false;
    state.liveStart = num(p.liveStart, 0);
    state.cdnHost = typeof p.cdnHost === 'string' ? p.cdnHost : '';
    if (state.roomId !== (p.roomId == null ? null : num(p.roomId, null))) stopLiveRecovery();
    state.roomId = p.roomId == null ? null : num(p.roomId, null);
    state.bvid = (typeof p.bvid === 'string') ? p.bvid : '';
    state.aid = Math.max(0, num(p.aid, 0));
    state.page = Math.max(1, Math.round(num(p.page, 1)));
    var videoKey = state.isLive ? '' : state.bvid + '|' + state.page;
    if (videoKey !== state.videoOverrideKey) {
      state.videoOverrideKey = videoKey;
      state.videoOverrides = null;
    }
    // A reconnect of the same live room keeps its pinned SC history; every other
    // load (another room or back to VOD) starts with an empty dock.
    var keepLiveState = state.isLive && wasLive && state.roomId === previousRoomId;
    if (!keepLiveState) LiveSuperChat.clear();
    // The lottery state is owned by the native room view and re-sent after every load.
    LiveLottery.reset();

    state.kind = (typeof p.kind === 'string' && p.kind) ? p.kind : 'dash';
    state.url = (typeof p.url === 'string') ? p.url : '';
    state.audioUrl = (typeof p.audioUrl === 'string' && p.audioUrl) ? p.audioUrl : null;
    state.title = (typeof p.title === 'string') ? p.title : '';
    applyCdnPayload(p);
    state.subtitle = (typeof p.subtitle === 'string') ? p.subtitle : '';
    state.poster = (typeof p.poster === 'string') ? p.poster : '';
    state.duration = Math.max(0, num(p.duration, 0));
    state.startTime = Math.max(0, num(p.startTime, 0));
    state.pendingStart = state.startTime;
    state.chapters = Array.isArray(p.chapters) ? p.chapters : [];
    state.sponsors = sanitizeSponsor(p.sponsors);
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
    state.qn = resolveQuality(num(p.currentQn, 0), state.qualities);
    state.animeHint = !!p.anime;
    if (p.settings && typeof p.settings === 'object') {
      // Refreshing the stream (or switching its quality) in the same live room only swaps
      // the URL; keep the volume the viewer set in the room even when 直播音量记忆 is off,
      // otherwise the freshly built payload would put the playback default back.
      if (keepLiveState) p.settings = Object.assign({}, p.settings, { volume: state.volume });
      applySettings(p.settings, true);
    }

    el.title.textContent = state.title || '视频';
    el.subtitle.textContent = state.subtitle || '';
    el.stage.classList.toggle('is-live', state.isLive);
    syncLiveComposer();
    if (!quiet) revealLiveChrome(false);
    if (state.isLive) {
      if (idleTimer) { clearTimeout(idleTimer); idleTimer = 0; }
      el.stage.classList.remove('idle');
    } else {
      wake();
    }
    el.idleHint.hidden = true;
    if (quiet && quietFrame) video.setAttribute('poster', quietFrame);
    else if (state.poster) video.setAttribute('poster', state.poster);
    else video.removeAttribute('poster');

    state.danmakuList = Array.isArray(p.danmaku) ? p.danmaku : [];
    // Live danmaku live on the canvas (not in the timeline list). A refresh or quality
    // switch of the same room must keep the overlay and its queued arrivals instead of
    // clearing them with the empty timeline payload.
    if (!keepLiveState) Danmaku.load(state.danmakuList);
    Danmaku.setEnabled(state.settings.danmaku.enabled);
    Subtitles.setTracks(Array.isArray(p.subtitles) ? p.subtitles : []);

    Heat.set(state.heat, keepHeatProgress);
    renderTicks();
    renderQualities();
    renderSpeeds();
    updateDurationUI();
    updateAssistUI();

    state.volume = state.settings.volume;
    state.rate = state.isLive ? 1 : state.settings.speed;
    // A live stream has no paused resting state: always start/reconnect it playing.
    state.autoPlayPending = state.isLive || !!state.settings.autoPlay || refreshResume;
    // A media element resets playbackRate to defaultPlaybackRate whenever a new source is
    // loaded, so the remembered rate must also become the default.
    try { video.defaultPlaybackRate = state.rate; video.playbackRate = state.rate; } catch (e) { /* noop */ }

    Danmaku.resize();
    applyPlaybackPresentation();
    scheduleLayout();
    syncDmSendKind();
    updateVolumeUI();
    updateTransportUI();
    sendState(true);

    if (!state.url) { fail('缺少播放地址'); return; }
    if (el.boot && !quiet) {
      el.bootText.textContent = state.isLive ? '正在连接直播间…' : '正在加载视频…';
      schedulePresent('boot', 40);
    }
    armFirstFrame(state.loadToken);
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
    var vars = { tl: '--surface-tl', tr: '--surface-tr', bl: '--surface-bl', br: '--surface-br' };
    Object.keys(vars).forEach(function (k) {
      var v = p[k];
      if (typeof v === 'string' && /^#[0-9a-fA-F]{6}$/.test(v)) root.style.setProperty(vars[k], v);
    });
    if (typeof p.accent === 'string' && /^#[0-9a-fA-F]{6}$/.test(p.accent)) {
      var r = parseInt(p.accent.slice(1, 3), 16), g = parseInt(p.accent.slice(3, 5), 16), b = parseInt(p.accent.slice(5, 7), 16);
      var channel = function (v) { return Math.max(0, Math.min(255, Math.round(v))).toString(16).padStart(2, '0'); };
      var blend = function (tr, tg, tb, amount) {
        return '#' + channel(r + (tr - r) * amount) + channel(g + (tg - g) * amount) + channel(b + (tb - b) * amount);
      };
      root.style.setProperty('--accent', p.accent);
      root.style.setProperty('--accent-rgb', r + ', ' + g + ', ' + b);
      root.style.setProperty('--accent-hi', blend(255, 255, 255, 0.34));
      root.style.setProperty('--accent-hover', blend(255, 255, 255, 0.18));
      root.style.setProperty('--accent-active', blend(0, 0, 0, 0.12));
      root.style.setProperty('--accent-dim', 'rgba(' + r + ', ' + g + ', ' + b + ', 0.18)');
      root.style.setProperty('--accent-line', 'rgba(' + r + ', ' + g + ', ' + b + ', 0.45)');
      root.style.setProperty('--accent-ink', 0.2126 * r + 0.7152 * g + 0.0722 * b > 186 ? '#14151b' : '#ffffff');
      // The energy graph is painted into a canvas, so it cannot resolve CSS variables
      // itself. Repaint its current watched ranges immediately with the new accent.
      if (typeof Heat !== 'undefined') Heat.draw();
    }
    if (typeof p.dark === 'boolean') {
      root.dataset.theme = p.dark ? 'dark' : 'light';
      root.classList.toggle('theme-light', !p.dark);
    }
  }

  function handleCommand(name, value) {
    if (typeof name !== 'string') return;
    switch (name) {
      case 'prepare-video-load': prepareVideoLoad(); return;
      case 'stream-refresh-failed':
        if (state.refreshPending) {
          state.refreshPending = false;
          if (state.refreshTimer) { clearTimeout(state.refreshTimer); state.refreshTimer = 0; }
          fail(typeof value === 'string' && value ? value : '获取播放地址失败，请重试');
        }
        return;
      case 'play': play(); break;
      case 'pause': pause(); break;
      case 'toggle': toggle(); break;
      case 'replay': replayFromStart(); break;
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
      case 'sponsor-segments':
        state.sponsors = sanitizeSponsor(value);
        renderSponsorMarks(mediaDuration());
        updateAssistUI();
        break;
      case 'sidebar': state.sidebarCollapsed = !!value; renderSideToggle(); syncLiveComposer(); break;
      case 'danmaku-append':
        if (Array.isArray(value)) appendDanmaku(value);
        else if (value && Array.isArray(value.list)) appendDanmaku(value.list);
        break;
      case 'danmaku-replace':
        if (Array.isArray(value)) {
          state.danmakuList = value;
          Danmaku.load(state.danmakuList);
          Danmaku.setEnabled(state.settings.danmaku.enabled);
          if (!state.isLive) Danmaku.seekTo(video.currentTime || 0);
        }
        break;
      case 'danmaku-send-result': finishDmSend(value); break;
      case 'live-danmaku':
        if (Array.isArray(value)) Danmaku.pushLive(value);
        else if (value && Array.isArray(value.list)) Danmaku.pushLive(value.list);
        else if (value && typeof value === 'object') Danmaku.pushLive(value);
        break;
      case 'live-superchat': LiveSuperChat.push(value); break;
      case 'live-superchat-clear': LiveSuperChat.clear(); break;
      case 'live-lottery': LiveLottery.set(value); break;
      // Panels belong to the player surface; a press anywhere in the host shell dismisses them.
      case 'dismiss-popovers': closePops(); return;
      // An audience refresh is passive: return before wake() so it never brings
      // back hidden controls. The chip lives in the topbar and fades with it.
      case 'viewer-count': setViewerCount(value); return;
      case 'storyboard': setStoryboard(value); break;
      case 'heat':
        if (value && typeof value === 'object' && Array.isArray(value.values) && value.values.length) {
          state.heat = value;
          // Keep anything already watched while the new video's curve was in flight.
          Heat.set(value, true);
        }
        break;
      case 'chapters':
        state.chapters = Array.isArray(value) ? value : [];
        renderTicks();
        break;
      case 'subtitles':
        Subtitles.setTracks(Array.isArray(value) ? value : (value && Array.isArray(value.tracks) ? value.tracks : []));
        break;
      case 'cdn-results': handleCdnResults(value); break;
      case 'fullscreen':
        if (typeof value === 'boolean') setFullscreen(value);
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
    ['showScroll', 'showTop', 'showBottom', 'bold', 'mergeSame', 'autoSimplify', 'thirdParty'].forEach(function (k) {
      if (d[k] !== undefined) out[k] = !!d[k];
    });
    return out;
  }

  function sanitizeAssist(a) {
    var out = {};
    ['enabled', 'showButton', 'sponsorBlock', 'sponsorMarkers', 'danmakuSkip', 'danmakuAuto'].forEach(function (k) {
      if (a[k] !== undefined) out[k] = !!a[k];
    });
    if (Array.isArray(a.sponsorCategories)) out.sponsorCategories = a.sponsorCategories.map(String);
    return out;
  }

  function sanitizeSponsor(list) {
    var out = [];
    if (!Array.isArray(list)) return out;
    for (var i = 0; i < list.length; i++) {
      var s = list[i];
      if (!s || typeof s !== 'object') continue;
      var a = num(s.start, NaN), b = num(s.end, NaN);
      if (!isFinite(a) || !isFinite(b) || b <= a + 0.1) continue;
      var cat = String(s.category || '');
      if (!SPONSOR_META[cat]) continue;
      out.push({ start: a, end: b, category: cat });
    }
    out.sort(function (x, y) { return x.start - y.start; });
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
    if (s.rememberTime !== undefined) st.rememberTime = !!s.rememberTime;
    if (s.roundedCorners !== undefined) st.roundedCorners = !!s.roundedCorners;
    if (s.motion !== undefined) st.motion = !!s.motion;
    if (s.mirror !== undefined) st.mirror = !!s.mirror;
    if (s.loopSingle !== undefined) st.loopSingle = !!s.loopSingle;
    if (s.loopList !== undefined) st.loopList = !!s.loopList;
    if (s.playMode === 'auto' || s.playMode === 'pause') st.playMode = s.playMode;
    if (s.aspectRatio === 'auto' || s.aspectRatio === '4:3' || s.aspectRatio === '16:9') st.aspectRatio = s.aspectRatio;
    if (s.playStrategy === 'default' || s.playStrategy === 'av1' || s.playStrategy === 'hevc' || s.playStrategy === 'avc') st.playStrategy = s.playStrategy;
    if (s.volumeBalance === 'standard' || s.volumeBalance === 'high' || s.volumeBalance === 'off') st.volumeBalance = s.volumeBalance;
    if (s.superResolution === 'off' || s.superResolution === 'performance' || s.superResolution === 'quality') st.superResolution = s.superResolution;
    if (s.superResolutionModel === 'auto' || s.superResolutionModel === 'general' || s.superResolutionModel === 'anime') st.superResolutionModel = s.superResolutionModel;
    if (s.superResolutionScale !== undefined) st.superResolutionScale = Math.round(clamp(num(s.superResolutionScale, 2), 2, 3));
    if (s.frameInterpolation === 'off' || s.frameInterpolation === 'flow') st.frameInterpolation = s.frameInterpolation;
    if (s.frameInterpolationFps === 60 || s.frameInterpolationFps === 120 || s.frameInterpolationFps === 144) st.frameInterpolationFps = s.frameInterpolationFps;
    if (s.hdr !== undefined) st.hdr = !!s.hdr;
    if (state.videoOverrides) {
      if (state.videoOverrides.superResolution) st.superResolution = state.videoOverrides.superResolution;
      if (state.videoOverrides.frameInterpolation) st.frameInterpolation = state.videoOverrides.frameInterpolation;
      if (state.videoOverrides.frameInterpolationFps) st.frameInterpolationFps = state.videoOverrides.frameInterpolationFps;
    }
    if (s.muted !== undefined) st.muted = !!s.muted;
    if (s.danmaku && typeof s.danmaku === 'object') Object.assign(st.danmaku, sanitizeDanmaku(s.danmaku));
    if (s.assist && typeof s.assist === 'object') Object.assign(st.assist, sanitizeAssist(s.assist));
    if (s.subtitle && typeof s.subtitle === 'object') {
      var sb = s.subtitle;
      if (sb.enabled !== undefined) st.subtitle.enabled = !!sb.enabled;
      if (sb.lan !== undefined && typeof sb.lan === 'string') st.subtitle.lan = sb.lan;
      if (sb.bilingual !== undefined) st.subtitle.bilingual = !!sb.bilingual;
      if (sb.secondLan !== undefined && typeof sb.secondLan === 'string') st.subtitle.secondLan = sb.secondLan;
      if (sb.fontScale !== undefined) st.subtitle.fontScale = Math.round(clamp(num(sb.fontScale, 100), 60, 160));
      if (sb.opacity !== undefined) st.subtitle.opacity = Math.round(clamp(num(sb.opacity, 87), 10, 100));
      if (sb.color !== undefined) {
        var cnum = Number(String(sb.color).replace(/[^0-9]/g, ''));
        if (isFinite(cnum) && cnum >= 0 && cnum <= 0xffffff) st.subtitle.color = String(Math.floor(cnum));
      }
      if (sb.shadow !== undefined) st.subtitle.shadow = Math.round(clamp(num(sb.shadow, 0), 0, 3));
      if (typeof sb.position === 'string' && /^(top|bottom)-(left|center|right)$/.test(sb.position))
        st.subtitle.position = sb.position;
      if (sb.scale !== undefined) st.subtitle.scale = !!sb.scale;
      if (sb.bold !== undefined) st.subtitle.bold = !!sb.bold;
      if (sb.fade !== undefined) st.subtitle.fade = !!sb.fade;
    }

    state.volume = st.volume;
    state.rate = state.isLive ? 1 : st.speed;
    el.stage.classList.toggle('no-round', !st.roundedCorners);
    document.documentElement.classList.toggle('motion-off', !st.motion);
    applyPlaybackPresentation();

    try { video.volume = st.volume; } catch (e) { /* noop */ }
    if (s.muted !== undefined) { try { video.muted = st.muted; } catch (e) { /* noop */ } }
    if (state.loaded && s.speed !== undefined) {
      try { video.defaultPlaybackRate = state.isLive ? 1 : st.speed; video.playbackRate = state.isLive ? 1 : st.speed; } catch (e) { /* noop */ }
    }

    Danmaku.refresh();
    Danmaku.setEnabled(st.danmaku.enabled);
    syncDmControls();
    syncPlaySettingsUI();
    updateVolumeUI();
    updateRateUI();
    renderSpeeds();
    renderQualities();
    updateAssistUI();
    renderSponsorMarks(mediaDuration());
    scheduleLayout();
    Subtitles.settingsChanged();
    if (window.PlayerEnhance) window.PlayerEnhance.apply(video, enhanceSettings(), state.isLive, state.animeHint);
  }

  /* ---- 10. ui ------------------------------------------------------------ */

  var lastCurLabel = '', lastBufPct = -1, lastPct = -1;
  // Chapters from view_points type 2: one segment per chapter (with a small break at every
  // boundary) plus the DOM fill elements of each segment. Empty when there are no chapters.
  var chapterSegs = [], chapterSegEls = [], hotChapIndex = -1;
  var sponsorMarkEls = [], hotSponsorIndex = -1, lastSponsorBuf = -1;

  function paintSegmentFills(t, b, d) {
    for (var i = 0; i < chapterSegEls.length; i++) {
      var seg = chapterSegEls[i];
      var span = seg.to - seg.from;
      if (!(span > 0)) continue;
      seg.play.style.width = (clamp((t - seg.from) / span, 0, 1) * 100).toFixed(3) + '%';
      seg.buf.style.width = (clamp((b - seg.from) / span, 0, 1) * 100).toFixed(3) + '%';
    }
  }

  function paintProgress(t, d) {
    if (state.isLive) return;
    if (!el.stage.classList.contains('has-idle-progress')) el.stage.classList.add('has-idle-progress');
    var pct = d > 0 ? clamp(t / d, 0, 1) * 100 : 0;
    var segs = chapterSegEls.length > 0;
    if (Math.abs(pct - lastPct) > 0.02) {
      if (!segs) el.playedFill.style.width = pct.toFixed(3) + '%';
      // Always use the whole-video percentage here, including chaptered videos.
      el.idleProgressPlayed.style.width = pct.toFixed(3) + '%';
      el.seekThumb.style.left = pct.toFixed(3) + '%';
      el.seekArea.setAttribute('aria-valuenow', String(Math.round(pct)));
      if (segs) paintSegmentFills(t, bufferedEnd(), d);
      Heat.draw(t, d);
      updateSponsorPlayedClip(t);
      lastPct = pct;
    }
    var label = fmtTime(t);
    if (label !== lastCurLabel) { el.curTime.textContent = label; lastCurLabel = label; }
    var b = bufferedEnd();
    var bp = d > 0 ? clamp(b / d, 0, 1) * 100 : 0;
    if (Math.abs(bp - lastBufPct) > 0.15) {
      if (segs) paintSegmentFills(t, b, d);
      else el.bufferedFill.style.width = bp.toFixed(3) + '%';
      lastBufPct = bp;
    }
    if (Math.abs(b - lastSponsorBuf) > 0.05) { lastSponsorBuf = b; paintSponsorBuffers(b); }
    state.buffered = b;
  }

  function fmtLiveDuration(totalSec) {
    totalSec = Math.max(0, Math.floor(totalSec));
    var h = Math.floor(totalSec / 3600);
    var m = Math.floor((totalSec % 3600) / 60);
    var s2 = totalSec % 60;
    var pad = function (n) { return n < 10 ? '0' + n : '' + n; };
    return h > 0 ? (h + ':' + pad(m) + ':' + pad(s2)) : (pad(m) + ':' + pad(s2));
  }

  // 直播时长 = now − room.live_time（开播时间），未知时退回「直播中」。
  function liveDurationText() {
    if (!(state.liveStart > 0)) return '直播中';
    return fmtLiveDuration(Date.now() / 1000 - state.liveStart);
  }

  function updateLiveClock() {
    if (!state.isLive || !state.loaded) return;
    var text = liveDurationText();
    if (el.durTime.textContent !== text) el.durTime.textContent = text;
  }

  function updateDurationUI() {
    if (state.isLive) {
      el.durTime.textContent = liveDurationText();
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
    el.playBtn.setAttribute('data-tip', playing ? '暂停' : '播放');
    el.stage.classList.toggle('is-playing', playing);
    showCenterPlay(!playing && state.loaded && !state.error);
    if (state.isLive && !playing && state.loaded) revealLiveChrome(true);
    // Resuming a paused live room must let the toolbar hide again after idle.
    else if (state.isLive && playing && !el.stage.classList.contains('live-chrome-away')) armLiveIdle();
  }

  function showCenterPlay(on) {
    el.centerPlay.classList.toggle('show', !!on);
    el.centerPlay.setAttribute('aria-hidden', String(!on));
    el.centerPlay.setAttribute('aria-label', video.paused ? '播放' : '暂停');
  }

    function setBuffering(on, text) {
    state.buffering = !!on;
    if (bufferUiTimer) { clearTimeout(bufferUiTimer); bufferUiTimer = 0; }
    if (on && state.quietLoad) {
      if (!video.paused) armStallWatchdog();
      return;
    }
    if (on) {
      if (seekWaitActive) {
        if (!video.paused) armStallWatchdog();
        return;
      }
      if (text) el.loadingText.textContent = text;
      var bootVisible = !!(el.boot && !el.boot.hidden);
      if (!bootVisible && el.loading.hidden) {
        // Debounce ordinary waits. Right after the first frame, wait out the startup
        // grace period first so the entry surface only ever hands over to real video.
        var delay = BUFFER_UI_DELAY;
        if (state.startedAt > 0) {
          var sinceFirst = nowMs() - state.startedAt;
          if (sinceFirst < STARTUP_GRACE_MS) delay = Math.max(delay, STARTUP_GRACE_MS - sinceFirst);
        }
        var token = state.loadToken;
        bufferUiTimer = setTimeout(function () {
          bufferUiTimer = 0;
          if (token !== state.loadToken || !state.buffering) return;
          if (el.boot && !el.boot.hidden) return;
          el.loading.hidden = false;
          SpeedMeter.sync();
        }, delay);
      }
      if (!video.paused) armStallWatchdog();
    } else {
      if (!seekWaitActive) {
        el.loading.hidden = true;
        el.loading.classList.remove('seek-loading');
      }
      clearStallWatchdog();
      SpeedMeter.sync();
    }
  }

  /* A live room heals itself: the address is re-resolved and retried on fixed timers.
     A failure must not cover the stage with the error dialog or send a toast to the
     native page. Report it only in the unobtrusive buffering line (spinner + text)
     and keep the automatic recovery loop running. */
  /* The server listed a live tier this runtime cannot decode (for example HEVC fMP4
     on a machine without a HEVC decoder). Hand the choice back to the room page once
     so it drops to the next lower tier instead of retrying the same undecodable URL. */
  function triggerLiveCodecFallback() {
    if (state.codecFallbackPending) return;
    state.codecFallbackPending = true;
    state.error = null;
    teardownMedia();
    state.loaded = false;
    setBuffering(true, '正在切换兼容画质…');
    Bridge.send('live-fallback', {});
  }

  function failLive(msg) {
    state.error = msg;
    state.quietLoad = false;
    cancelSeekWait();
    dismissBoot();
    clearStallWatchdog();
    el.errorOverlay.hidden = true;
    el.errorMsg.textContent = msg;
    state.buffering = true;
    el.loadingText.textContent = msg;
    el.loading.hidden = false;
    el.loading.classList.remove('seek-loading');
    SpeedMeter.sync();
    showCenterPlay(false);
    if (!state.liveRefreshPending && !state.liveRetryTimer) scheduleLiveRefresh(LIVE_AUTO_RETRY_MS);
    wake();
    if (DEBUG) log('live error', msg);
  }

  function fail(message) {
    var msg = message || '播放失败';
    if (state.isLive) { failLive(msg); return; }
    state.error = msg;
    if (state.quietLoad) {
      try { video.removeAttribute('poster'); } catch (e) { /* noop */ }
      hideRefreshCover();
    }
    state.quietLoad = false;
    state.buffering = false;
    cancelSeekWait();
    dismissBoot();
    el.loading.hidden = true;
    el.loading.classList.remove('seek-loading');
    SpeedMeter.stop();
    clearStallWatchdog();
    el.errorMsg.textContent = msg;
    el.errorOverlay.hidden = false;
    showCenterPlay(false);
    Bridge.send('error', { message: msg });
    wake();
    if (DEBUG) log('error', msg);
  }

  function hideError() { state.error = null; el.errorOverlay.hidden = true; }

  var LIVE_REFRESH_TIMEOUT_MS = 8000;
  var LIVE_AUTO_RETRY_MS = 5000;

  function clearLiveAutoRetry() {
    if (state.liveRetryTimer) {
      clearTimeout(state.liveRetryTimer);
      state.liveRetryTimer = 0;
    }
  }

  /* A media handshake proves the fresh stream works and ends this recovery episode.
     A later address failure starts a new one. */
  function stopLiveRecovery() {
    clearLiveAutoRetry();
    if (state.liveRefreshTimer) {
      clearTimeout(state.liveRefreshTimer);
      state.liveRefreshTimer = 0;
    }
    state.liveRefreshPending = false;
    state.liveAutoRecovering = false;
  }

  /* Keep asking for a freshly signed URL on a fixed cadence while the live address is
     rejected. Cancelled by a successful handshake, a room change, or leaving live. */
  function scheduleLiveRefresh(delay) {
    if (!state.isLive) return;
    clearLiveAutoRetry();
    state.liveRetryTimer = setTimeout(function () {
      state.liveRetryTimer = 0;
      if (!state.isLive || state.liveRefreshPending) return;
      refreshLiveStream(delay > 0 ? '直播流刷新失败，正在自动重试…' : '直播地址异常，正在刷新直播流…', true);
    }, Math.max(0, num(delay, 0)));
  }

  /* A live FLV address is signed and can stop being accepted while it is still being
     used. Reopening that URL just fails again; ask the native room page for a freshly
     resolved address instead. Automatic attempts stay silent so the native toast does
     not repeat every interval. Any incoming load supersedes this pending refresh. */
  function refreshLiveStream(label, auto) {
    if (!state.isLive || state.liveRefreshPending) return;
    clearLiveAutoRetry();
    state.liveRefreshPending = true;
    teardownMedia();
    hideError();
    state.loaded = false;
    var token = state.loadToken;
    setBuffering(true, label || '正在刷新直播流…');
    clearTimeout(state.liveRefreshTimer);
    state.liveRefreshTimer = setTimeout(function () {
      state.liveRefreshTimer = 0;
      if (!state.liveRefreshPending || token !== state.loadToken) return;
      state.liveRefreshPending = false;
      state.liveAutoRecovering = true;
      fail('直播流刷新超时，将自动重试');
      scheduleLiveRefresh(LIVE_AUTO_RETRY_MS);
    }, LIVE_REFRESH_TIMEOUT_MS);
    Bridge.send('refresh-live', { auto: !!auto });
  }

  var STREAM_REFRESH_TIMEOUT_MS = 12000;

  /* A VOD address is signed and can expire while the video is paused. Reopening that
     URL fails forever, so ask the native page to resolve the current part again and
     hand back a complete load message (playback resumes from the same position). */
  function requestFreshStream(at) {
    if (state.refreshPending) return;
    state.refreshPending = true;
    clearTimeout(state.refreshTimer);
    state.refreshTimer = setTimeout(function () {
      state.refreshTimer = 0;
      if (!state.refreshPending) return;
      state.refreshPending = false;
      fail('获取播放地址超时，请重试');
    }, STREAM_REFRESH_TIMEOUT_MS);
    Bridge.send('refresh-stream', { time: Math.max(0, num(at, 0)) });
  }

  function retry() {
    if (!state.url) { fail('缺少播放地址'); return; }
    var at = state.pendingStart > 0 ? state.pendingStart
      : (isFinite(video.currentTime) ? video.currentTime : state.startTime);
    var wasPlaying = !video.paused;
    hideError();
    teardownMedia();
    state.loaded = false;
    state.resumeSeekPending = false;
    state.pendingStart = Math.max(0, at);
    state.autoPlayPending = state.isLive || wasPlaying || !!state.settings.autoPlay;
    state.autoStarted = false;
    if (state.switching) { state.switching = false; el.loadingText.textContent = '加载中…'; }
    Danmaku.seekTo(Math.max(0, at));
    setBuffering(true, '重新连接…');
    if (state.isLive) { setupSource(); return; }
    state.refreshResume = state.autoPlayPending;
    requestFreshStream(Math.max(0, at));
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
    el.muteBtn.setAttribute('data-tip', muted ? '取消静音' : '静音');
    el.muteBtn.setAttribute('aria-pressed', String(muted));
  }

  function updateRateUI() {
    if (!el.rateBtn) return;
    var label = rateLabel(state.rate) + 'x';
    el.rateBtn.textContent = label;
    el.rateBtn.setAttribute('data-tip', '播放倍速 · ' + label + '（- / + 调节）');
    el.rateBtn.setAttribute('aria-label', '播放倍速 ' + label);
  }

  /* Playback settings popover: mirrors the persisted player preferences. */
  function syncPlaySettingsUI() {
    var st = state.settings;
    if (el.setAutoplay) el.setAutoplay.setAttribute('aria-checked', String(!!st.autoPlay));
    if (el.setMirror) el.setMirror.setAttribute('aria-checked', String(!!st.mirror));
    if (el.setLoopSingle) el.setLoopSingle.setAttribute('aria-checked', String(!!st.loopSingle));
    if (el.setLoopList) el.setLoopList.setAttribute('aria-checked', String(!!st.loopList));
    if (el.setRounded) el.setRounded.setAttribute('aria-checked', String(!!st.roundedCorners));
    markPlayChoice('playMode', st.playMode);
    markPlayChoice('aspectRatio', st.aspectRatio);
    markPlayChoice('playStrategy', st.playStrategy);
    markPlayChoice('volumeBalance', st.volumeBalance);
    markPlayChoice('superResolution', st.superResolution);
    markPlayChoice('interp', st.frameInterpolation === 'flow' ? String(st.frameInterpolationFps) : 'off');
    syncHdrButton();
  }

  // HDR 真彩 / 杜比视界 already carry their own look: the enhancement is not applied and
  // its control-bar toggle is hidden for these qualities.
  function isHdrQuality() {
    return !state.isLive && (state.qn === 125 || state.qn === 126);
  }

  function enhanceSettings() {
    if (!isHdrQuality() || !state.settings.hdr) return state.settings;
    return Object.assign({}, state.settings, { hdr: false });
  }

  function syncHdrButton() {
    if (!el.hdrBtn) return;
    var hdrQuality = isHdrQuality();
    el.hdrBtn.hidden = hdrQuality;
    var on = !state.isLive && !hdrQuality && !!state.settings.hdr;
    el.hdrBtn.classList.toggle('on', on);
    el.hdrBtn.setAttribute('aria-pressed', String(on));
    el.hdrBtn.setAttribute('data-tip', on ? 'HDR 画面增强：开' : 'HDR 画面增强：关');
  }

  function toggleHdr() {
    if (state.isLive) return;
    var next = !state.settings.hdr;
    state.settings.hdr = next;
    syncHdrButton();
    if (window.PlayerEnhance) window.PlayerEnhance.apply(video, enhanceSettings(), state.isLive, state.animeHint);
    sendPlaySettings({ hdr: next });
    wake();
  }

  function markPlayChoice(group, value) {
    if (!el.playSettingsPop) return;
    var chips = el.playSettingsPop.querySelectorAll('.play-chip[data-group="' + group + '"]');
    for (var i = 0; i < chips.length; i++) {
      var on = chips[i].getAttribute('data-value') === value;
      chips[i].classList.toggle('on', on);
      chips[i].setAttribute('aria-checked', String(on));
    }
  }

  function setPlayExpanded(open) {
    if (!el.playSettingsPop || !el.playAdvanced || !el.playMoreSettings) return;
    var yes = !!open;
    if (yes && el.playSettingsPop.classList.contains('cdn-open')) setCdnOpen(false);
    el.playAdvanced.hidden = !yes;
    el.playSettingsPop.classList.toggle('expanded', yes);
    el.playMoreSettings.setAttribute('aria-expanded', String(yes));
    if (el.playMoreLabel) el.playMoreLabel.textContent = yes ? '收起设置' : '更多设置';
    if (!yes) {
      var body = el.playSettingsPop.querySelector('.pop-body');
      if (body) body.scrollTop = 0;
    }
  }

  /* ---- CDN test panel (in-place inside the playback settings popover) ---- */

  var CDN_GROUP_LABELS = { domestic: '国内节点', overseas: '海外节点' };

  function sanitizeCdnResults(list) {
    var out = [];
    for (var i = 0; i < list.length; i++) {
      var r = list[i];
      if (!r || typeof r.key !== 'string' || !r.key) continue;
      out.push({
        key: r.key,
        ok: !!r.ok,
        speed: Math.max(0, num(r.speed, 0)),
        latency: Math.max(0, num(r.latency, 0)),
        error: typeof r.error === 'string' ? r.error : '',
      });
    }
    return out;
  }

  function cdnLabelForKey(key, nodes) {
    if (!key || key === 'auto') return '自动选择';
    var list = nodes || state.cdn.nodes;
    for (var i = 0; i < list.length; i++) if (list[i].key === key) return list[i].label;
    return key;
  }

  function syncCdnLabels() {
    var label = state.cdn.currentLabel || state.cdnNode || '自动选择';
    if (el.playCdnNodeLabel) el.playCdnNodeLabel.textContent = label;
    if (el.playCdnCurrent) el.playCdnCurrent.textContent = label;
  }

  function applyCdnPayload(p) {
    var next = { currentKey: 'auto', currentLabel: '自动选择', nodes: [], results: [], testing: '', error: '', status: '', overseasOpen: false };
    if (p && p.cdn && typeof p.cdn === 'object') {
      var c = p.cdn;
      if (typeof c.currentKey === 'string' && c.currentKey) next.currentKey = c.currentKey;
      if (Array.isArray(c.nodes)) {
        for (var i = 0; i < c.nodes.length; i++) {
          var n = c.nodes[i];
          if (!n || typeof n.key !== 'string' || !n.key) continue;
          next.nodes.push({
            key: n.key,
            label: typeof n.label === 'string' && n.label ? n.label : n.key,
            provider: typeof n.provider === 'string' ? n.provider : '',
            host: typeof n.host === 'string' ? n.host : '',
            region: typeof n.region === 'string' && n.region ? n.region : 'domestic',
          });
        }
      }
      if (Array.isArray(c.results)) next.results = sanitizeCdnResults(c.results);
      next.currentLabel = cdnLabelForKey(next.currentKey, next.nodes);
    }
    if (typeof p.cdnNode === 'string' && p.cdnNode) next.currentLabel = p.cdnNode;
    state.cdn = next;
    state.cdnNode = next.currentLabel;
    syncCdnLabels();
  }

  function formatCdnSpeed(result) {
    return (result.speed / 1024).toFixed(2) + ' MB/s · ' + Math.round(result.latency) + ' ms';
  }

  function renderCdnPanel() {
    if (!el.playSettingsPop || !el.playCdnPanel) return;
    syncCdnLabels();
    var c = state.cdn;
    var testing = c.testing || '';
    if (el.playCdnTestDomestic) {
      el.playCdnTestDomestic.disabled = !!testing;
      el.playCdnTestDomestic.classList.toggle('busy', testing === 'domestic');
      el.playCdnTestDomestic.textContent = testing === 'domestic' ? '测速中…' : '测速国内';
    }
    if (el.playCdnTestOverseas) {
      el.playCdnTestOverseas.disabled = !!testing;
      el.playCdnTestOverseas.classList.toggle('busy', testing === 'overseas');
      el.playCdnTestOverseas.textContent = testing === 'overseas' ? '测速中…' : '测速海外';
    }
    if (el.playCdnNote) {
      var note = '按实测速度排序，测速完成后自动切换到最快节点';
      var isError = false;
      if (testing) note = '正在测速' + (testing === 'overseas' ? '海外' : '国内') + '节点，请稍候…';
      else if (c.error) { note = '测速失败：' + c.error; isError = true; }
      else if (c.status) note = c.status;
      el.playCdnNote.textContent = note;
      el.playCdnNote.classList.toggle('error', isError);
    }
    if (!el.playCdnList) return;
    while (el.playCdnList.firstChild) el.playCdnList.removeChild(el.playCdnList.firstChild);
    if (!c.nodes.length) {
      var empty = document.createElement('div');
      empty.className = 'play-cdn-empty';
      empty.textContent = '暂无节点数据';
      el.playCdnList.appendChild(empty);
      return;
    }
    var byKey = {};
    for (var i = 0; i < c.results.length; i++) byKey[c.results[i].key] = c.results[i];
    var maxSpeed = 0;
    for (var m = 0; m < c.results.length; m++) {
      if (c.results[m].ok && c.results[m].speed > maxSpeed) maxSpeed = c.results[m].speed;
    }
    var regions = ['domestic', 'overseas'];
    for (var g = 0; g < regions.length; g++) {
      var region = regions[g];
      var okNodes = [], pendingNodes = [], failedNodes = [];
      for (var j = 0; j < c.nodes.length; j++) {
        var node = c.nodes[j];
        if (node.region !== region) continue;
        var r = byKey[node.key];
        if (!r) pendingNodes.push(node);
        else if (r.ok) okNodes.push(node);
        else failedNodes.push(node);
      }
      okNodes.sort(function (a, b) { return byKey[b.key].speed - byKey[a.key].speed; });
      var ordered = okNodes.concat(pendingNodes, failedNodes);
      if (!ordered.length) continue;
      var target = el.playCdnList;
      var overseasClip = null;
      if (region === 'overseas') {
        var wrap = document.createElement('div');
        wrap.className = 'play-cdn-group-wrap';
        wrap.setAttribute('data-group', 'overseas');
        var toggle = document.createElement('button');
        toggle.type = 'button';
        toggle.className = 'play-cdn-group play-cdn-group-toggle';
        toggle.setAttribute('aria-expanded', String(!!c.overseasOpen));
        var label = document.createElement('span');
        label.textContent = CDN_GROUP_LABELS[region] || region;
        var count = document.createElement('span');
        count.className = 'play-cdn-group-count';
        count.textContent = String(ordered.length);
        var chevron = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
        chevron.setAttribute('viewBox', '0 0 24 24');
        chevron.setAttribute('fill', 'none');
        chevron.setAttribute('stroke', 'currentColor');
        chevron.setAttribute('stroke-width', '2');
        chevron.setAttribute('stroke-linecap', 'round');
        chevron.setAttribute('stroke-linejoin', 'round');
        chevron.setAttribute('aria-hidden', 'true');
        var chevPath = document.createElementNS('http://www.w3.org/2000/svg', 'path');
        chevPath.setAttribute('d', 'm6 9 6 6 6-6');
        chevron.appendChild(chevPath);
        toggle.appendChild(label);
        toggle.appendChild(count);
        toggle.appendChild(chevron);
        toggle.addEventListener('click', function (e) { e.stopPropagation(); toggleCdnOverseas(); });
        wrap.appendChild(toggle);
        overseasClip = document.createElement('div');
        overseasClip.className = 'play-cdn-group-clip';
        var groupBody = document.createElement('div');
        groupBody.className = 'play-cdn-group-body';
        overseasClip.appendChild(groupBody);
        wrap.appendChild(overseasClip);
        el.playCdnList.appendChild(wrap);
        target = groupBody;
      } else {
        var group = document.createElement('div');
        group.className = 'play-cdn-group';
        group.textContent = CDN_GROUP_LABELS[region] || region;
        el.playCdnList.appendChild(group);
      }
      for (var k = 0; k < ordered.length; k++) {
        var nd = ordered[k];
        var res = byKey[nd.key] || null;
        var row = document.createElement('div');
        row.className = 'play-cdn-row'
          + (nd.key === c.currentKey ? ' current' : '')
          + (res ? (res.ok ? ' ok' : ' fail') : ' pending');
        row.setAttribute('data-key', nd.key);
        var fillPct = (res && res.ok && res.speed > 0 && maxSpeed > 0)
          ? Math.max(0, Math.min(100, res.speed / maxSpeed * 100)) : 0;
        row.style.setProperty('--cdn-fill', fillPct.toFixed(1) + '%');
        var main = document.createElement('div');
        main.className = 'play-cdn-row-main';
        var name = document.createElement('span');
        name.className = 'play-cdn-row-name';
        name.textContent = nd.label;
        var host = document.createElement('span');
        host.className = 'play-cdn-row-host';
        host.textContent = nd.host;
        main.appendChild(name);
        main.appendChild(host);
        row.appendChild(main);
        var result = document.createElement('span');
        result.className = 'play-cdn-row-result';
        result.textContent = res ? (res.ok ? formatCdnSpeed(res) : (res.error || '不可用')) : '未测速';
        row.appendChild(result);
        if (nd.key === c.currentKey) {
          var tag = document.createElement('span');
          tag.className = 'play-cdn-row-tag';
          tag.textContent = '当前';
          row.appendChild(tag);
        }
        target.appendChild(row);
      }
      if (overseasClip) overseasClip.style.height = c.overseasOpen ? 'auto' : '0px';
    }
  }

  function toggleCdnOverseas() {
    if (!el.playCdnList) return;
    var wrap = el.playCdnList.querySelector('.play-cdn-group-wrap[data-group="overseas"]');
    if (!wrap) return;
    var clip = wrap.querySelector('.play-cdn-group-clip');
    var body = wrap.querySelector('.play-cdn-group-body');
    var toggle = wrap.querySelector('.play-cdn-group-toggle');
    if (!clip || !body || !toggle) return;
    var open = !state.cdn.overseasOpen;
    state.cdn.overseasOpen = open;
    toggle.setAttribute('aria-expanded', String(open));
    wrap.classList.toggle('open', open);
    var reduce = !!(window.matchMedia && window.matchMedia('(prefers-reduced-motion: reduce)').matches);
    if (state.settings.motion === false || reduce) {
      clip.style.height = open ? 'auto' : '0px';
      return;
    }
    if (wrap.__cdnOverseasTimer) clearTimeout(wrap.__cdnOverseasTimer);
    var startH = clip.getBoundingClientRect().height;
    var endH = open ? body.scrollHeight : 0;
    if (clip.style.height === 'auto') {
      clip.style.height = startH + 'px';
      void clip.offsetHeight;
    }
    requestAnimationFrame(function () {
      clip.style.height = endH + 'px';
    });
    wrap.__cdnOverseasTimer = setTimeout(function () {
      wrap.__cdnOverseasTimer = 0;
      clip.style.height = open ? 'auto' : '0px';
    }, 260);
  }

  function setCdnOpen(open) {
    if (!el.playSettingsPop || !el.playCdnPanel) return;
    var yes = !!open;
    if (yes) {
      setPlayExpanded(false);
      renderCdnPanel();
    }
    el.playCdnPanel.hidden = !yes;
    el.playSettingsPop.classList.toggle('cdn-open', yes);
    if (!yes) state.cdn.overseasOpen = false;
    if (!yes) {
      var body = el.playSettingsPop.querySelector('.pop-body');
      if (body) body.scrollTop = 0;
    }
  }

  function handleCdnResults(value) {
    if (!value || typeof value !== 'object') return;
    var c = state.cdn;
    c.testing = '';
    if (typeof value.error === 'string' && value.error) {
      c.error = value.error;
      c.status = '';
      renderCdnPanel();
      return;
    }
    c.error = '';
    var fresh = sanitizeCdnResults(Array.isArray(value.results) ? value.results : []);
    if (fresh.length) {
      var freshMap = {};
      for (var i = 0; i < fresh.length; i++) freshMap[fresh[i].key] = fresh[i];
      var merged = [];
      for (var j = 0; j < c.results.length; j++) {
        if (!freshMap[c.results[j].key]) merged.push(c.results[j]);
      }
      for (var k = 0; k < fresh.length; k++) merged.push(fresh[k]);
      c.results = merged;
    }
    if (typeof value.bestKey === 'string' && value.bestKey) {
      c.currentKey = value.bestKey;
      c.currentLabel = (typeof value.bestLabel === 'string' && value.bestLabel)
        ? value.bestLabel : cdnLabelForKey(value.bestKey, c.nodes);
      state.cdnNode = c.currentLabel;
      c.status = '测速完成，已自动切换到 ' + c.currentLabel;
    } else {
      var anyOk = false;
      for (var n = 0; n < fresh.length; n++) if (fresh[n].ok) { anyOk = true; break; }
      c.status = (!anyOk && fresh.length)
        ? ((value.region === 'overseas' ? '海外' : '国内') + '节点均不可用')
        : '';
    }
    renderCdnPanel();
  }

  function sendPlaySettings(patch) {
    Bridge.send('play-settings', { settings: patch });
    if (!state.isLive) wake();
  }

  function togglePlaySwitch(key) {
    var st = state.settings;
    st[key] = !st[key];
    if (key === 'roundedCorners') el.stage.classList.toggle('no-round', !st.roundedCorners);
    syncPlaySettingsUI();
    applyPlaybackPresentation();
    var patch = {};
    patch[key] = !!st[key];
    sendPlaySettings(patch);
  }

  function setPlayChoice(key, value) {
    var st = state.settings;
    if (key === 'superResolution') {
      if (state.isLive || (value !== 'off' && value !== 'performance' && value !== 'quality')) return;
      if (st.superResolution === value) return;
      st.superResolution = value;
      if (!state.videoOverrides) state.videoOverrides = {};
      state.videoOverrides.superResolution = value;
      syncPlaySettingsUI();
      if (window.PlayerEnhance) window.PlayerEnhance.apply(video, enhanceSettings(), state.isLive, state.animeHint);
      return;
    }
    if (key === 'interp') {
      if (state.isLive) return;
      var fps = value === 'off' ? 0 : Math.round(num(value, 0));
      if (value !== 'off' && fps !== 60 && fps !== 120 && fps !== 144) return;
      var mode = value === 'off' ? 'off' : 'flow';
      if (st.frameInterpolation === mode && (mode === 'off' || st.frameInterpolationFps === fps)) return;
      st.frameInterpolation = mode;
      if (mode === 'flow') st.frameInterpolationFps = fps;
      if (!state.videoOverrides) state.videoOverrides = {};
      state.videoOverrides.frameInterpolation = st.frameInterpolation;
      state.videoOverrides.frameInterpolationFps = st.frameInterpolationFps;
      syncPlaySettingsUI();
      if (window.PlayerEnhance) window.PlayerEnhance.apply(video, enhanceSettings(), state.isLive, state.animeHint);
      return;
    }
    if (st[key] === value) return;
    st[key] = value;
    syncPlaySettingsUI();
    applyPlaybackPresentation();
    var patch = {};
    patch[key] = value;
    sendPlaySettings(patch);
  }

  /* Visual playback preferences: mirror and forced ratio. The frame keeps its size;
     only the picture box changes, so danmaku and controls stay where they are. */
  function applyVideoPresentation() {
    var st = state.settings;
    var live = !!state.isLive;
    el.stage.classList.toggle('mirror', !!st.mirror && !live);
    var aspect = !live && (st.aspectRatio === '4:3' || st.aspectRatio === '16:9') ? st.aspectRatio : '';
    el.stage.classList.remove('aspect-4-3', 'aspect-16-9');
    if (!aspect) {
      video.style.width = '';
      video.style.height = '';
      return;
    }
    el.stage.classList.add(aspect === '4:3' ? 'aspect-4-3' : 'aspect-16-9');
    var fw = el.frame.clientWidth || 0, fh = el.frame.clientHeight || 0;
    if (!(fw > 0 && fh > 0)) return;
    var ratio = aspect === '4:3' ? 4 / 3 : 16 / 9;
    var vw = fw, vh = fw / ratio;
    if (vh > fh) { vh = fh; vw = fh * ratio; }
    video.style.width = Math.round(vw) + 'px';
    video.style.height = Math.round(vh) + 'px';
  }

  /* 音量均衡: 标准 / 高动态 route the element through a DynamicsCompressor; 关闭 hands
     the element straight back to the output. Web Audio is only created for the two
     levelling modes so turning it off never touches the native audio path. */
  var audioFx = { gain: 100 };
  var audioGraph = { ctx: null, source: null, compressor: null, gain: null, failed: false };

  function ensureAudioGraph() {
    if (audioGraph.failed) return null;
    if (audioGraph.ctx) return audioGraph;
    try {
      var AC = window.AudioContext || window.webkitAudioContext;
      if (!AC) { audioGraph.failed = true; return null; }
      var ctx = new AC();
      var source = ctx.createMediaElementSource(video);
      var compressor = ctx.createDynamicsCompressor();
      var gain = ctx.createGain();
      source.connect(compressor);
      compressor.connect(gain);
      gain.connect(ctx.destination);
      audioGraph.ctx = ctx;
      audioGraph.source = source;
      audioGraph.compressor = compressor;
      audioGraph.gain = gain;
      return audioGraph;
    } catch (e) {
      warn('volume balance unavailable', e);
      audioGraph.failed = true;
      return null;
    }
  }

  function resumeAudioGraph() {
    var g = audioGraph.ctx;
    if (!g) return;
    try { if (g.state === 'suspended') g.resume(); } catch (e) { /* noop */ }
  }

  function applyVolumeBalance(live) {
    var mode = live ? 'off' : (state.settings.volumeBalance || 'standard');
    var boost = clamp(num(audioFx.gain, 100), 100, 300) / 100;
    if (mode !== 'standard' && mode !== 'high' && boost <= 1.001) {
      var off = audioGraph.ctx && audioGraph.source;
      if (off) {
        try {
          audioGraph.source.disconnect();
          audioGraph.source.connect(audioGraph.ctx.destination);
        } catch (e) { /* noop */ }
      }
      return;
    }
    var g = ensureAudioGraph();
    if (!g) return;
    try {
      g.source.disconnect();
      g.source.connect(g.compressor);
      g.compressor.connect(g.gain);
      g.gain.connect(g.ctx.destination);
    } catch (e) { /* already wired */ }
    var c = g.compressor;
    if (mode === 'high') {
      // 高动态: gently rein in peaks only, keeping the quiet/loud contrast.
      c.threshold.value = -12; c.knee.value = 24; c.ratio.value = 2; c.attack.value = 0.01; c.release.value = 0.35;
      g.gain.gain.value = boost;
    } else if (mode === 'standard') {
      // 标准: firmer levelling for dialogue and quiet passages.
      c.threshold.value = -24; c.knee.value = 18; c.ratio.value = 6; c.attack.value = 0.005; c.release.value = 0.25;
      g.gain.gain.value = 1.3 * boost;
    } else {
      // 关闭均衡但开启了音量增益：保持音频图透明，只施加增益。
      c.threshold.value = 0; c.knee.value = 0; c.ratio.value = 1; c.attack.value = 0.003; c.release.value = 0.1;
      g.gain.gain.value = boost;
    }
    resumeAudioGraph();
  }

  function applyPlaybackPresentation() {
    applyVideoPresentation();
    applyVolumeBalance(!!state.isLive);
  }

  function syncDmControls() {
    var d = state.settings.danmaku;
    el.dmEnabled.setAttribute('aria-checked', String(!!d.enabled));
    el.dmBtn.classList.toggle('on', !!d.enabled);
    el.dmBtn.classList.toggle('off', !d.enabled);
    el.dmBtn.setAttribute('aria-pressed', String(!!d.enabled));
    el.dmBtn.setAttribute('data-tip', d.enabled ? '关闭弹幕' : '开启弹幕');
    markDmToggle(el.dmShowScroll, d.showScroll !== false, 'aria-pressed');
    markDmToggle(el.dmShowTop, d.showTop !== false, 'aria-pressed');
    markDmToggle(el.dmShowBottom, d.showBottom !== false, 'aria-pressed');
    markDmToggle(el.dmBold, !!d.bold, 'aria-checked');
    markDmToggle(el.dmMerge, d.mergeSame !== false, 'aria-checked');
    markDmToggle(el.dmSimplify, !!d.autoSimplify, 'aria-checked');
    markDmToggle(el.dmThirdParty, !!d.thirdParty, 'aria-checked');
    // Live danmaku are spawned as they arrive and never pass through the timeline script.
    if (el.dmSimplifyRow) el.dmSimplifyRow.style.display = state.isLive ? 'none' : '';
    if (el.dmThirdPartyRow) el.dmThirdPartyRow.style.display = state.isLive ? 'none' : '';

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

    var dens = Math.round(clamp(num(d.density, 75), 0, 100));
    el.dmDensity.value = String(dens);
    el.dmDensity.style.setProperty('--fill', dens + '%');
    el.dmDensityVal.textContent = dens + '%';

    var area = Math.round(clamp(num(d.area, 60), 20, 100));
    el.dmArea.value = String(area);
    el.dmArea.style.setProperty('--fill', Math.round(((area - 20) / 80) * 100) + '%');
    el.dmAreaVal.textContent = area + '%';

    // The native settings model stores stroke as an integer.
    var stroke = Math.round(clamp(num(d.stroke, 2), 0, 4));
    el.dmStroke.value = String(stroke);
    el.dmStroke.style.setProperty('--fill', Math.round((stroke / 4) * 100) + '%');
    el.dmStrokeVal.textContent = String(stroke);
  }

  /* Advanced danmaku settings live inside this popup: no native modal or settings-page visit. */
  function markDmToggle(btn, on, attribute) {
    if (!btn) return;
    btn.setAttribute(attribute, String(!!on));
    btn.classList.toggle('on', !!on);
  }

  function setDmExpanded(open) {
    if (!el.dmPop || !el.dmAdvanced || !el.dmMore) return;
    var yes = !!open;
    el.dmAdvanced.hidden = !yes;
    el.dmPop.classList.toggle('expanded', yes);
    el.dmMore.setAttribute('aria-expanded', String(yes));
    if (el.dmMoreLabel) el.dmMoreLabel.textContent = yes ? '收起设置' : '更多设置';
    if (!yes) {
      var body = el.dmPop.querySelector('.pop-body');
      if (body) body.scrollTop = 0;
    }
  }

  function setCcExpanded(open) {
    if (!el.ccPop || !el.ccAdvanced || !el.ccMore) return;
    var yes = !!open;
    el.ccAdvanced.hidden = !yes;
    el.ccPop.classList.toggle('expanded', yes);
    el.ccMore.setAttribute('aria-expanded', String(yes));
    if (el.ccMoreLabel) el.ccMoreLabel.textContent = yes ? '收起设置' : '更多设置';
    if (!yes) {
      var body = el.ccPop.querySelector('.pop-body');
      if (body) body.scrollTop = 0;
    }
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
      // Choosing rerenders this list; stop the click before its detached target can
      // look like a backdrop to the frame click-to-pause handler.
      b.addEventListener('click', function (e) { if (e) e.stopPropagation(); setRate(s, true); closePops(); wake(); });
      el.speedList.appendChild(b);
    });
  }

  /* The server may fall back when the saved request is not offered for this video
     (for example a higher tier on a different upload). Show the selected entry
     that actually belongs to this quality list rather than an unmatched id. */
  function resolveQuality(qn, list) {
    if (!list || !list.length) return qn;
    var i;
    for (i = 0; i < list.length; i++) if (list[i].qn === qn) return qn;
    var best = list[0];
    if (!(qn > 0)) return best.qn;
    for (i = 1; i < list.length; i++) {
      if (Math.abs(list[i].qn - qn) < Math.abs(best.qn - qn)) best = list[i];
    }
    return best.qn;
  }

  // Official web player wording (confirmed against the Bilibili quality menu reference):
  // 4K 超高清, 1080P 60帧, 1080P 高清, 720P 准高清, 480P 标清, 360P 流畅.
  // Unknown ids keep the API description as a fallback.
  var QUALITY_TEXT = {
    127: '8K 超高清', 126: '杜比视界', 125: 'HDR 真彩', 120: '4K 超高清', 116: '1080P 60帧',
    112: '1080P+ 高码率', 100: '智能修复', 80: '1080P 高清', 74: '720P 60帧', 64: '720P 准高清',
    32: '480P 标清', 16: '360P 流畅', 6: '240P 极速',
  };
  function qualityText(q) {
    if (!q) return '';
    // Live quality ids overlap VOD ids with different meanings (live 80 = 流畅, VOD 80 =
    // 1080P 高清). The live API already returns the official label via g_qn_desc
    // (qn_desc_more_ab=1 → e.g. "1080P 原画（高帧率）"), so trust it verbatim.
    if (state.isLive) return q.desc || '';
    if (q.qn > 0 && Object.prototype.hasOwnProperty.call(QUALITY_TEXT, q.qn)) return QUALITY_TEXT[q.qn];
    return q.desc || '';
  }

  function renderQualities() {
    if (!el.qualityList) return;
    el.qualityList.textContent = '';
    var has = state.qualities.length > 0;
    el.qualityNote.hidden = has;
    var currentDesc = '';
    state.qualities.forEach(function (q) {
      var active = q.qn === state.qn;
      if (active) currentDesc = qualityText(q);
      var b = document.createElement('button');
      b.type = 'button';
      b.className = 'opt' + (active ? ' active' : '');
      b.setAttribute('aria-pressed', String(active));
      var main = document.createElement('span');
      main.className = 'opt-main';
      var label = document.createElement('span');
      label.className = 'opt-name';
      label.textContent = qualityText(q) || '画质';
      main.appendChild(label);
      if (Object.prototype.hasOwnProperty.call(VIP_QUALITIES, q.qn)) {
        var vip = document.createElement('span');
        vip.className = 'opt-vip';
        vip.textContent = '大会员';
        main.appendChild(vip);
      }
      b.appendChild(main);
      b.insertAdjacentHTML('beforeend', CHECK_SVG);
      b.addEventListener('click', function (e) { if (e) e.stopPropagation(); requestQuality(q.qn); });
      el.qualityList.appendChild(b);
    });
    if (el.qualityBtn) {
      var qualityLabel = currentDesc || '画质';
      el.qualityBtn.textContent = qualityLabel;
      el.qualityBtn.classList.toggle('quality-empty', state.isLive && !has);
      el.qualityBtn.setAttribute('data-tip', currentDesc ? '播放画质 · ' + currentDesc : '播放画质');
      el.qualityBtn.setAttribute('aria-label', currentDesc ? '播放画质 ' + currentDesc : '播放画质');
    }
  }

  // 分段章节（view_points type 2）→ 一组连续的时间段，用于编排官网式的分段进度条。
  // 缺口处补一个无标题段，保证棒从 0 到结尾完整覆盖；重叠的段被截断。
  function buildChapterSegments(d) {
    var out = [];
    if (state.isLive || !(d > 0)) return out;
    (state.chapters || []).forEach(function (c) {
      if (!c) return;
      if (num(c.type, 0) !== 2) return;
      var from = clamp(num(c.from, 0), 0, d), to = clamp(num(c.to, 0), 0, d);
      if (!(to > from + 0.05)) return;
      out.push({ from: from, to: to, title: c.content ? String(c.content) : '' });
    });
    if (!out.length) return out;
    out.sort(function (a, b) { return a.from - b.from || a.to - b.to; });
    var clean = [], last = 0;
    out.forEach(function (seg) {
      var from = Math.max(seg.from, last);
      var to = Math.min(seg.to, d);
      if (!(to > from + 0.05)) return;
      clean.push({ from: from, to: to, title: seg.title });
      last = to;
    });
    if (!clean.length) return [];
    if (clean[0].from > 0.05) clean.unshift({ from: 0, to: clean[0].from, title: '' });
    var end = clean[clean.length - 1].to;
    if (end < d - 0.05) clean.push({ from: end, to: d, title: '' });
    return clean;
  }

  function fitChapterLabels() {
    if (!el.chapterLabels || !el.chapterRow) return;
    var rowW = el.chapterRow.clientWidth || 0;
    // The chapter menu button now sits beside the total duration, so labels may use
    // the full track width (a small right inset keeps the last one off the edge).
    var limit = rowW - 2;
    Array.prototype.forEach.call(el.chapterLabels.children, function (lab) {
      var pct = Number(lab.getAttribute('data-w')) || 0;
      var avail = Math.min(pct / 100 * rowW, limit - lab.offsetLeft);
      if (!(avail > 0)) {
        lab.style.width = '0px';
        lab.style.visibility = 'hidden';
        return;
      }
      lab.style.width = avail.toFixed(2) + 'px';
      var txt = lab.firstElementChild;
      var textW = txt ? txt.getBoundingClientRect().width : 0;
      lab.style.visibility = (textW > 0 && textW + 12 <= avail) ? 'visible' : 'hidden';
    });
  }

  var chapterCloseTimer = 0;
  var chapterHoverBtn = false, chapterHoverPop = false;

  function cancelChapterClose() {
    if (chapterCloseTimer) { clearTimeout(chapterCloseTimer); chapterCloseTimer = 0; }
  }

  function closeChapterMenu() {
    cancelChapterClose();
    chapterHoverBtn = false;
    chapterHoverPop = false;
    if (el.chapterPop) {
      el.chapterPop.classList.remove('open');
      el.chapterPop.setAttribute('aria-hidden', 'true');
    }
    if (el.chapterBtn) {
      el.chapterBtn.classList.remove('on');
      el.chapterBtn.setAttribute('aria-expanded', 'false');
    }
  }

  function showChapterMenu() {
    if (!el.chapterPop || !el.chapterBtn || !chapterSegs.length) return;
    // Only one floating list is shown at a time: drop any open quality/speed/dm popover
    // before the chapter list appears.
    if ((el.qualityPop && el.qualityPop.classList.contains('open'))
      || (el.ratePop && el.ratePop.classList.contains('open'))
      || (el.playSettingsPop && el.playSettingsPop.classList.contains('open'))
      || (el.dmPop && el.dmPop.classList.contains('open'))) closePops();
    cancelChapterClose();
    el.chapterPop.textContent = '';
    chapterSegs.forEach(function (seg, idx) {
      if (!seg.title) return;
      var b = document.createElement('button');
      b.type = 'button';
      b.className = 'chapter-item';
      b.setAttribute('role', 'menuitem');
      b.setAttribute('data-index', String(idx));
      var tm = document.createElement('span');
      tm.className = 'chapter-item-time';
      tm.textContent = fmtTime(seg.from);
      var tx = document.createElement('span');
      tx.className = 'chapter-item-title';
      tx.textContent = seg.title;
      b.appendChild(tm);
      b.appendChild(tx);
      el.chapterPop.appendChild(b);
    });
    el.chapterPop.classList.add('open');
    el.chapterPop.setAttribute('aria-hidden', 'false');
    el.chapterBtn.classList.add('on');
    el.chapterBtn.setAttribute('aria-expanded', 'true');
  }

  function toggleChapterMenu() {
    if (!el.chapterPop || !el.chapterBtn || !chapterSegs.length) return;
    if (el.chapterPop.classList.contains('open')) closeChapterMenu();
    else showChapterMenu();
  }

  // Hovering the chapter selector opens the list. The short grace period lets the
  // pointer travel from the button to the floating list across the gap between them.
  function scheduleChapterClose() {
    cancelChapterClose();
    chapterCloseTimer = setTimeout(function () {
      chapterCloseTimer = 0;
      closeChapterMenu();
    }, 180);
  }

  // Rebuilds the track for the current chapter list: one rounded segment per chapter,
  // separated by a 2px break, with a title label centered above each segment.
  function renderChapterTrack(d) {
    var active = chapterSegs.length > 0 && d > 0;
    el.seekArea.classList.toggle('has-chapters', active);
    el.track.classList.toggle('segmented', active);
    Array.prototype.slice.call(el.track.querySelectorAll('.chap')).forEach(function (n) {
      if (n.parentNode) n.parentNode.removeChild(n);
    });
    chapterSegEls = [];
    hotChapIndex = -1;
    if (el.chapterLabels) el.chapterLabels.textContent = '';
    if (el.chapterRow) el.chapterRow.hidden = !active;
    if (el.chapterBtn) el.chapterBtn.hidden = !active;
    closeChapterMenu();
    lastPct = -1;
    lastBufPct = -1;
    if (!active) {
      if (el.chapterPop) el.chapterPop.textContent = '';
      if (d > 0) paintProgress(Number(video.currentTime) || 0, d);
      return;
    }
    chapterSegs.forEach(function (seg, i) {
      var leftPct = seg.from / d * 100, rightPct = seg.to / d * 100;
      // Half of the 2px break is taken from each side of an interior boundary.
      var inL = i === 0 ? 0 : 1, inR = i === chapterSegs.length - 1 ? 0 : 1;
      var node = document.createElement('div');
      node.className = 'chap';
      node.style.left = 'calc(' + leftPct.toFixed(4) + '% + ' + inL + 'px)';
      node.style.width = 'calc(' + (rightPct - leftPct).toFixed(4) + '% - ' + (inL + inR) + 'px)';
      var buf = document.createElement('div');
      buf.className = 'chap-buf';
      var played = document.createElement('div');
      played.className = 'chap-play';
      node.appendChild(buf);
      node.appendChild(played);
      el.track.appendChild(node);
      chapterSegEls.push({ from: seg.from, to: seg.to, buf: buf, play: played, node: node });
      if (seg.title && el.chapterLabels) {
        var lab = document.createElement('span');
        lab.className = 'chapter-label';
        var labText = document.createElement('span');
        labText.className = 'chapter-label-text';
        labText.textContent = seg.title;
        lab.appendChild(labText);
        lab.style.left = leftPct.toFixed(4) + '%';
        lab.setAttribute('data-w', (rightPct - leftPct).toFixed(4));
        el.chapterLabels.appendChild(lab);
      }
    });
    fitChapterLabels();
    paintProgress(Number(video.currentTime) || 0, d);
  }

  function renderTicks() {
    el.ticks.textContent = '';
    var d = mediaDuration();
    chapterSegs = buildChapterSegments(d);
    renderChapterTrack(d);
    renderSponsorMarks(d);
    if (!(d > 0)) return;
    // Chaptered videos use the segmented chapter bar (and its title row) instead of
    // standalone boundary ticks; the high-energy curve is hidden for them as well.
    if (chapterSegs.length) return;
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

  /* skip intro / outro + community segments + danmaku jump ------------------- */

  var SPONSOR_META = {
    sponsor: { label: '恰饭', auto: true },
    filler: { label: '填充', auto: true },
    padding: { label: '填充内容', auto: true },
    music_offtopic: { label: '非音乐', auto: true },
    selfpromo: { label: '自我推广' },
    interaction: { label: '三连提醒' },
    preview: { label: '预告' },
    intro: { label: '片头' },
    outro: { label: '片尾' },
  };

  /* Same-hue palette as the SponsorBlock defaults (green stays green, yellow stays
     yellow, ...) with gentler saturation/lightness so it fits the pink player accent
     instead of the old neon tones. */
  var SPONSOR_COLORS = {
    sponsor: '#59cf59', selfpromo: '#f0f04c', interaction: '#d173e8', intro: '#5ae2e2',
    outro: '#6e6eed', preview: '#58b5e4', music_offtopic: '#f5b047', filler: '#a76feb', padding: '#f3885e',
  };

  var DM_JUMP_RE = /空降|指路|坐标|跳转|跳至|直达/;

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

  function sponsorAt(t) {
    var list = state.sponsors;
    if (!Array.isArray(list) || !list.length) return null;
    for (var i = 0; i < list.length; i++) {
      var s = list[i];
      if (s && t >= s.start && t < s.end) return s;
    }
    return null;
  }

  /* The skip suggestion that applies at time t: a BilibiliSponsorBlock segment.
     Bilibili view_points chapters (type 2) are ordinary navigation chapters, not
     OP/ED markers, so they never become skip suggestions or auto-skip targets. */
  function assistAt(t) {
    var picked = state.settings.assist.sponsorCategories;
    var sp = sponsorAt(t);
    var meta = sp && SPONSOR_META[sp.category];
    if (!meta) return null;
    // 众包跳过 multi-select: picked categories auto-skip; unpicked ones still show
    // their seek-bar colour, preview label and a manual skip hint.
    var auto = Array.isArray(picked) && picked.indexOf(sp.category) >= 0;
    return {
      key: 'sb:' + sp.category + ':' + sp.start.toFixed(2) + ':' + sp.end.toFixed(2),
      from: sp.start, to: sp.end, label: meta.label, auto: auto,
    };
  }

  function updateAssistUI() {
    var t = video.currentTime || 0;
    var item = assistAt(t);
    if (!item) hidePill(); else showPillFor(item, t);
  }

  function syncSkipPromptStack() {
    if (!el.skipPill || !el.skipUndo) return;
    var both = el.skipPill.classList.contains('show') && el.skipUndo.classList.contains('show');
    if (both) el.skipPill.style.setProperty('--skip-pill-lift', (el.skipUndo.offsetHeight + 8) + 'px');
    el.skipPill.classList.toggle('stacked', both);
  }

  function showPillFor(item, t) {
    if (!state.settings.assist.showButton) { hidePill(); return; }
    if (item.pill) {
      el.skipLabel.textContent = item.pill;
    } else {
      el.skipLabel.textContent = '跳过' + item.label +
        ' ' + fmtTime(Math.ceil(Math.max(0, item.to - t)));
    }
    el.skipPill.dataset.type = item.dm ? 'danmaku' : 'sponsor';
    el.skipPill.classList.add('show');
    el.skipPill.setAttribute('aria-hidden', 'false');
    syncSkipPromptStack();
  }

  function hidePill() {
    el.skipPill.classList.remove('show');
    el.skipPill.setAttribute('aria-hidden', 'true');
    syncSkipPromptStack();
  }

  var assistTickAt = 0;

  /* ---- actionable skip notice (undo) ------------------------------------- */
  var SKIP_UNDO_MS = 6000;
  var skipUndoTimer = 0;
  var skipUndoTick = 0;
  var skipUndoDeadline = 0;

  function paintSkipUndoCount() {
    if (!el.skipUndoCount) return;
    var left = Math.max(0, skipUndoDeadline - Date.now());
    el.skipUndoCount.textContent = Math.max(0, Math.ceil(left / 1000)) + 's';
  }

  function hideSkipUndo() {
    if (skipUndoTimer) { clearTimeout(skipUndoTimer); skipUndoTimer = 0; }
    if (skipUndoTick) { clearInterval(skipUndoTick); skipUndoTick = 0; }
    state.assist.undo = null;
    if (el.skipUndo) {
      el.skipUndo.classList.remove('show');
      el.skipUndo.setAttribute('aria-hidden', 'true');
    }
    syncSkipPromptStack();
  }

  function showSkipUndo(text, from, key) {
    if (!el.skipUndo) return;
    if (skipUndoTimer) { clearTimeout(skipUndoTimer); skipUndoTimer = 0; }
    if (skipUndoTick) { clearInterval(skipUndoTick); skipUndoTick = 0; }
    state.assist.undo = { from: from, key: key };
    if (el.skipUndoLabel) el.skipUndoLabel.textContent = text;
    el.skipUndo.classList.add('show');
    el.skipUndo.setAttribute('aria-hidden', 'false');
    syncSkipPromptStack();
    skipUndoDeadline = Date.now() + SKIP_UNDO_MS;
    paintSkipUndoCount();
    skipUndoTick = setInterval(paintSkipUndoCount, 200);
    skipUndoTimer = setTimeout(hideSkipUndo, SKIP_UNDO_MS);
  }

  /* ---- danmaku "空降 mm:ss" parsing -------------------------------------- */
  function cnNumber(text) {
    var digits = { 零: 0, 一: 1, 二: 2, 两: 2, 三: 3, 四: 4, 五: 5, 六: 6, 七: 7, 八: 8, 九: 9, 壹: 1, 贰: 2, 叁: 3, 肆: 4, 伍: 5, 陆: 6, 柒: 7, 捌: 8, 玖: 9 };
    var units = { 十: 10, 百: 100, 千: 1000 };
    var section = 0, num = 0;
    for (var i = 0; i < text.length; i++) {
      var ch = text.charAt(i);
      if (digits.hasOwnProperty(ch)) num = digits[ch];
      else if (units.hasOwnProperty(ch)) { if (num === 0) num = 1; section += num * units[ch]; num = 0; }
      else return '';
    }
    return String(section + num);
  }

  function parseDanmakuTarget(text) {
    if (!text || !DM_JUMP_RE.test(text)) return null;
    var s = text.replace(/[零一二三四五六七八九两壹贰叁肆伍陆柒捌玖十百千万]+/g, function (m) { return cnNumber(m); });
    var h = 0, mi = 0, se = 0, m;
    m = /(\d{1,2})\s*(?:小时|h|H)\s*(\d{1,2})\s*(?:分钟|分|m|M|[:：；;])\s*(\d{1,2})\s*(?:秒|s|S)?/.exec(s);
    if (m) { h = +m[1]; mi = +m[2]; se = +m[3]; }
    else if ((m = /(\d{1,2})\s*(?:分钟|分|m|M)\s*(\d{1,2})\s*(?:秒|s|S)?/.exec(s))) { mi = +m[1]; se = +m[2]; }
    else if ((m = /(\d{1,2})\s*[:：；;]\s*(\d{1,2})(?!\d)/.exec(s))) { mi = +m[1]; se = +m[2]; }
    else if ((m = /(\d{1,3}(?:\.\d+)?)\s*(?:秒|s|S)/.exec(s))) { se = Math.floor(parseFloat(m[1])); }
    else if ((m = /(\d{1,2})\s*(?:分钟|分|m|M)/.exec(s))) { mi = +m[1]; }
    else return null;
    var total = h * 3600 + mi * 60 + se;
    return total > 0 ? total : null;
  }

  /* Turns "空降 01:23" danmaku near their timestamp into a pending jump hint. */
  function scanDanmakuSkips(t) {
    var st = state.settings.assist;
    if (!st.enabled || !st.danmakuSkip || state.isLive) return;
    if (state.dmSkip.pending) return;
    var list = state.danmakuList;
    if (!Array.isArray(list) || !list.length) return;
    var d = mediaDuration();
    if (!(d > 0)) return;
    var seen = state.dmSkip.seen;
    for (var i = 0; i < list.length; i++) {
      if (seen[i]) continue;
      var dm = list[i];
      if (!dm || typeof dm !== 'object') { seen[i] = 1; continue; }
      var tm = num(dm.time, NaN);
      if (!isFinite(tm)) { seen[i] = 1; continue; }
      if (tm > t + 0.05) continue;
      if (tm < t - 1.2) { seen[i] = 1; continue; }
      seen[i] = 1;
      var target = parseDanmakuTarget(typeof dm.text === 'string' ? dm.text : '');
      if (target === null || target < t + 5 || target > d - 0.2) continue;
      state.dmSkip.pending = { target: target, from: t, key: 'dm:' + i + ':' + Math.round(target), until: t + 6 };
      return;
    }
  }

  function updateAssist(t) {
    var st = state.settings;
    if (!st.assist.enabled) { hidePill(); state.assist.key = null; state.assist.active = null; return; }
    if (state.dmSkip.pending && t > state.dmSkip.pending.until) state.dmSkip.pending = null;
    scanDanmakuSkips(t);
    var item = assistAt(t);
    if (!item && state.dmSkip.pending) {
      var dm = state.dmSkip.pending;
      item = {
        key: dm.key, from: dm.from, to: dm.target, label: '空降',
        dm: true, auto: false, pill: '空降 ' + fmtTime(dm.target),
      };
    }
    if (!item) { hidePill(); state.assist.key = null; state.assist.active = null; return; }

    if (state.assist.key !== item.key) { state.assist.key = item.key; state.assist.since = t; }
    state.assist.active = item;
    showPillFor(item, t);

    if (item.dm) {
      if (!st.assist.danmakuAuto) return;
      if (t - state.assist.since < 0.8) return;
      state.dmSkip.pending = null;
      state.assist.skipped[item.key] = true;
      commitSeek(item.to);
      hidePill();
      showSkipUndo('已跟随弹幕空降 ' + fmtTime(item.to), item.from, item.key);
      return;
    }

    /* auto-skip fires at most once per segment range, one second in */
    if (!item.auto || state.assist.skipped[item.key]) return;
    if (t - state.assist.since < 1) return;
    state.assist.skipped[item.key] = true;
    commitSeek(item.to);
    hidePill();
    showSkipUndo('已自动跳过' + item.label, item.from, item.key);
  }

  function hexToRgba(hex, alpha) {
    var h = String(hex || '').replace('#', '');
    if (h.length === 3) h = h.charAt(0) + h.charAt(0) + h.charAt(1) + h.charAt(1) + h.charAt(2) + h.charAt(2);
    var n = parseInt(h, 16);
    if (h.length !== 6 || !isFinite(n)) return hex;
    return 'rgba(' + ((n >> 16) & 255) + ',' + ((n >> 8) & 255) + ',' + (n & 255) + ',' + alpha + ')';
  }

  /* The played fill owns the played part of every sponsor segment: clip its mark there.
     Hovering a segment (onSeekMove) drops the clip so the segment's own colour is shown. */
  function updateSponsorPlayedClip(t) {
    for (var i = 0; i < sponsorMarkEls.length; i++) {
      var e = sponsorMarkEls[i];
      var span = e.end - e.start;
      var f = span > 0 ? clamp((t - e.start) / span, 0, 1) : 0;
      e.el.style.setProperty('--sp-clip', f <= 0 ? 'inset(0)' : (f >= 1 ? 'inset(0 0 0 100%)' : 'inset(0 0 0 ' + (f * 100).toFixed(2) + '%)'));
    }
  }

  /* Sponsor marks ahead of the buffered edge are translucent; the already-cached
     part of a mark stays solid. */
  function paintSponsorBuffers(b) {
    for (var i = 0; i < sponsorMarkEls.length; i++) {
      var e = sponsorMarkEls[i];
      var span = e.end - e.start;
      var f = span > 0 ? clamp((b - e.start) / span, 0, 1) : 0;
      var soft = hexToRgba(e.color, 0.36);
      e.el.style.background = f >= 1 ? e.color
        : f <= 0 ? soft
        : 'linear-gradient(90deg,' + e.color + ' 0 ' + (f * 100).toFixed(2) + '%,' + soft + ' ' + (f * 100).toFixed(2) + '% 100%)';
    }
  }

  function clearSponsorHover() {
    if (hotSponsorIndex >= 0 && sponsorMarkEls[hotSponsorIndex]) sponsorMarkEls[hotSponsorIndex].el.classList.remove('hot');
    hotSponsorIndex = -1;
  }

  function updateSponsorHover(t) {
    var idx = -1;
    for (var i = 0; i < sponsorMarkEls.length; i++) {
      var e = sponsorMarkEls[i];
      if (t >= e.start && t < e.end) { idx = i; break; }
    }
    if (idx === hotSponsorIndex) return;
    if (hotSponsorIndex >= 0 && sponsorMarkEls[hotSponsorIndex]) sponsorMarkEls[hotSponsorIndex].el.classList.remove('hot');
    hotSponsorIndex = idx;
    if (idx >= 0) sponsorMarkEls[idx].el.classList.add('hot');
  }

  /* Community segment colours on the seek bar (flat blocks, no border). Overlapping
     segments are flattened to one non-overlapping range per time (first match wins,
     the same priority as sponsorAt), so stacked translucent marks do not darken. */
  function renderSponsorMarks(d) {
    if (!el.sponsorMarks) return;
    el.sponsorMarks.textContent = '';
    sponsorMarkEls = [];
    hotSponsorIndex = -1;
    lastSponsorBuf = -1;
    var st = state.settings;
    if (!(d > 0) || !st.assist.enabled || !st.assist.sponsorBlock || !st.assist.sponsorMarkers) return;
    var list = state.sponsors;
    if (!Array.isArray(list) || !list.length) return;
    var bounds = [];
    for (var i = 0; i < list.length; i++) {
      var s = list[i];
      if (!s || !SPONSOR_COLORS[s.category]) continue;
      var a = clamp(s.start, 0, d), b = clamp(s.end, 0, d);
      if (b > a) bounds.push(a, b);
    }
    if (!bounds.length) return;
    bounds.sort(function (x, y) { return x - y; });
    var ranges = [];
    for (var bi = 0; bi < bounds.length - 1; bi++) {
      var lo = bounds[bi], hi = bounds[bi + 1];
      if (!(hi > lo + 1e-6)) continue;
      var mid = (lo + hi) / 2;
      var cat = null;
      for (var k = 0; k < list.length; k++) {
        var q = list[k];
        if (q && mid >= q.start && mid < q.end && SPONSOR_COLORS[q.category]) { cat = q.category; break; }
      }
      if (!cat) continue;
      var last = ranges.length ? ranges[ranges.length - 1] : null;
      if (last && last.category === cat && Math.abs(last.end - lo) < 1e-6) last.end = hi;
      else ranges.push({ start: lo, end: hi, category: cat });
    }
    for (var r = 0; r < ranges.length; r++) {
      var rg = ranges[r];
      var color = SPONSOR_COLORS[rg.category];
      var left = clamp(rg.start / d, 0, 1), right = clamp(rg.end / d, 0, 1);
      if (right - left < 0.0005) continue;
      var mark = document.createElement('i');
      mark.className = 'sponsor-mark';
      mark.style.left = (left * 100).toFixed(3) + '%';
      mark.style.width = ((right - left) * 100).toFixed(3) + '%';
      mark.style.setProperty('--sp-color', color);
      el.sponsorMarks.appendChild(mark);
      sponsorMarkEls.push({ el: mark, start: rg.start, end: rg.end, color: color });
    }
    updateSponsorPlayedClip(Number(video.currentTime) || 0);
    paintSponsorBuffers(bufferedEnd());
  }

  /* idle chrome ------------------------------------------------------------- */

  var idleTimer = 0;
  var liveIdleTimer = 0;

  function anyPopoverOpen() {
    return [el.qualityPop, el.ratePop, el.dmPop, el.dmSendPop, el.playSettingsPop, el.ccPop, el.chapterPop].some(function (p) {
      return !!(p && p.classList.contains('open'));
    });
  }

  function wake() {
    // Controls/canvas changes are driven by the frame loop; if the paused VOD
    // page let that loop sleep, wake a single frame for this interaction.
    ensureLoop();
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
    var count = state.loaded ? state.viewerCount : 0;
    var label = count > 0 ? (state.isLive ? String(count) : count + '人正在看') : '';
    if (el.viewerCountText) el.viewerCountText.textContent = label;
    else el.viewerCount.textContent = label;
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
    if (dmSendFocused()) { idleTimer = setTimeout(maybeIdle, 1500); return; }
    if (el.controls.matches && el.controls.matches(':hover')) { idleTimer = setTimeout(maybeIdle, 1500); return; }
    if (el.volWrap.matches && el.volWrap.matches(':hover')) { idleTimer = setTimeout(maybeIdle, 900); return; }
    if (el.sideToggle && el.sideToggle.matches(':hover')) { idleTimer = setTimeout(maybeIdle, 1500); return; }
    hideControlTip();
    el.stage.classList.add('idle');
  }

  /* Leaving the picture hides the VOD toolbar at once, even while paused or with the
     pointer resting on the controls (maybeIdle keeps those awake inside the player). */
  function hideVodChrome() {
    if (dmSendFocused()) { wake(); return; }
    if (idleTimer) { clearTimeout(idleTimer); idleTimer = 0; }
    hidePreview();
    hideControlTip();
    closePops();
    if (el.volWrap) el.volWrap.classList.remove('open');
    el.stage.classList.add('idle');
  }

  function revealLiveChrome(show) {
    // A paused live room keeps its toolbar (and the room title) on screen.
    var paused = state.loaded && video.paused && !state.error;
    var on = state.isLive && (!!show || paused || dmSendFocused());
    el.stage.classList.toggle('live-chrome-away', state.isLive && !on);
    if (!on) {
      if (liveIdleTimer) { clearTimeout(liveIdleTimer); liveIdleTimer = 0; }
      hideControlTip();
      closePops();
      if (el.volWrap) el.volWrap.classList.remove('open');
    }
  }

  /* Any pointer movement inside the live player reveals the toolbar, wherever
     it happens over the picture. It hides again after a short idle; resting on
     the controls or an open popover keeps it awake (same rule as VOD). */
  function liveMaybeIdle() {
    liveIdleTimer = 0;
    if (!state.isLive || !state.loaded || video.paused || state.seeking || anyPopoverOpen()) return;
    if (dmSendFocused()) { liveIdleTimer = setTimeout(liveMaybeIdle, 1500); return; }
    if (el.controls.matches && el.controls.matches(':hover')) { liveIdleTimer = setTimeout(liveMaybeIdle, 1200); return; }
    if (el.volWrap.matches && el.volWrap.matches(':hover')) { liveIdleTimer = setTimeout(liveMaybeIdle, 900); return; }
    if (el.sideToggle && el.sideToggle.matches(':hover')) { liveIdleTimer = setTimeout(liveMaybeIdle, 1200); return; }
    hideControlTip();
    revealLiveChrome(false);
  }

  function armLiveIdle() {
    if (liveIdleTimer) clearTimeout(liveIdleTimer);
    liveIdleTimer = setTimeout(liveMaybeIdle, 2500);
  }

  function syncLiveChrome(e) {
    if (!state.isLive || !e) return;
    revealLiveChrome(true);
    armLiveIdle();
  }

  // Quality and speed lists open on hover. A short grace period lets the pointer
  // travel from the trigger up into the floating list (and back) without closing it.
  var popHoverBtn = { quality: false, rate: false, dm: false, play: false, cc: false };
  var popHoverMenu = { quality: false, rate: false, dm: false, play: false, cc: false };
  var popCloseTimers = { quality: 0, rate: 0, dm: 0, play: 0, cc: 0 };
  /* The play popover collapses under a stationary pointer after "back", which fires
     pointerleave; ignore that synthetic leave so the default settings stay visible. */
  var popLayoutChangeAt = 0;

  function popParts(which) {
    if (which === 'rate') return { pop: el.ratePop, btn: el.rateBtn };
    if (which === 'quality') return { pop: el.qualityPop, btn: el.qualityBtn };
    if (which === 'play') return { pop: el.playSettingsPop, btn: el.playSettingsBtn };
    if (which === 'cc') return { pop: el.ccPop, btn: el.ccBtn };
    return { pop: el.dmPop, btn: el.dmSettingsBtn };
  }

  function cancelPopClose(which) {
    var t = popCloseTimers[which];
    if (t) { clearTimeout(t); popCloseTimers[which] = 0; }
  }

  function schedulePopClose(which) {
    cancelPopClose(which);
    popCloseTimers[which] = setTimeout(function () {
      popCloseTimers[which] = 0;
      if (popHoverBtn[which] || popHoverMenu[which]) return;
      var parts = popParts(which);
      if (parts.pop && parts.pop.classList.contains('open')) closePops();
    }, 240);
  }

  function showPop(which) {
    if (which !== 'quality' && which !== 'rate' && which !== 'dm' && which !== 'play' && which !== 'cc') return;
    if (state.isLive && which !== 'dm' && which !== 'quality') return;
    var parts = popParts(which), pop = parts.pop, btn = parts.btn;
    if (!pop || !btn) return;
    closePops();
    if (which === 'rate') renderSpeeds();
    else if (which === 'quality') renderQualities();
    else if (which === 'play') { syncPlaySettingsUI(); setPlayExpanded(false); setCdnOpen(false); }
    else if (which === 'cc') { Subtitles.renderLists(); Subtitles.syncControls(); setCcExpanded(false); }
    else { setDmExpanded(false); syncDmControls(); }
    pop.classList.add('open');
    pop.setAttribute('aria-hidden', 'false');
    btn.setAttribute('aria-expanded', 'true');
    btn.classList.add('on');
    if (which === 'cc') positionCcPop();
    wake();
  }

  function bindHoverPop(which, btn, pop) {
    if (btn) {
      btn.addEventListener('pointerenter', function () {
        popHoverBtn[which] = true;
        var parts = popParts(which);
        if (parts.pop && parts.pop.classList.contains('open')) { cancelPopClose(which); return; }
        showPop(which);
        popHoverBtn[which] = true;
      });
      btn.addEventListener('pointerleave', function () {
        popHoverBtn[which] = false;
        if (!popHoverMenu[which]) schedulePopClose(which);
      });
    }
    if (pop) {
      pop.addEventListener('pointerenter', function () {
        popHoverMenu[which] = true;
        cancelPopClose(which);
      });
      pop.addEventListener('pointerleave', function () {
        popHoverMenu[which] = false;
        if (which === 'play' && Date.now() - popLayoutChangeAt < 450) return;
        if (!popHoverBtn[which]) schedulePopClose(which);
      });
    }
  }

  function closePops() {
    cancelPopClose('quality');
    cancelPopClose('rate');
    cancelPopClose('dm');
    cancelPopClose('play');
    cancelPopClose('cc');
    popHoverBtn.quality = false;
    popHoverBtn.rate = false;
    popHoverBtn.dm = false;
    popHoverBtn.play = false;
    popHoverBtn.cc = false;
    popHoverMenu.quality = false;
    popHoverMenu.rate = false;
    popHoverMenu.dm = false;
    popHoverMenu.play = false;
    popHoverMenu.cc = false;
    closeChapterMenu();
    [el.qualityPop, el.ratePop, el.dmPop, el.playSettingsPop, el.ccPop].forEach(function (p) {
      if (!p) return;
      p.classList.remove('open');
      p.setAttribute('aria-hidden', 'true');
    });
    [el.qualityBtn, el.rateBtn, el.dmSettingsBtn, el.playSettingsBtn, el.ccBtn].forEach(function (b) {
      if (!b) return;
      b.setAttribute('aria-expanded', 'false');
      b.classList.remove('on');
    });
    setDmExpanded(false);
    setPlayExpanded(false);
    setCdnOpen(false);
    setCcExpanded(false);
    if (el.dmSendPop) {
      el.dmSendPop.classList.remove('open');
      el.dmSendPop.setAttribute('aria-hidden', 'true');
    }
    if (el.dmSendBtn) {
      el.dmSendBtn.setAttribute('aria-expanded', 'false');
      el.dmSendBtn.classList.remove('on');
    }
  }

  /* ---- outgoing danmaku composer --------------------------------------- */
  function dmSendLimit() { return state.isLive ? 20 : 100; }
  function dmSendIsOpen() { return !!(el.dmSendPop && el.dmSendPop.classList.contains('open')); }
  function dmSendFocused() { return !!(el.dmSendInput && document.activeElement === el.dmSendInput); }

  function setDmSendStatus(message, error) {
    if (!el.dmSendStatus) return;
    el.dmSendStatus.textContent = message;
    el.dmSendStatus.classList.toggle('error', !!error);
  }

  function dmSendDraftHint() {
    var raw = el.dmSendInput ? (el.dmSendInput.value || '') : '';
    var limit = dmSendLimit();
    if (raw.length > limit) setDmSendStatus('直播弹幕最多 ' + limit + ' 个字', true);
    else if (!raw.trim()) setDmSendStatus('发送后将以当前样式显示在画面中', false);
    else setDmSendStatus('Enter 发送', false);
  }

  function dmSendHex(color) { return '#' + ('000000' + (color >>> 0).toString(16)).slice(-6); }

  function renderDmSend() {
    if (!el.dmSendInput) return;
    var raw = el.dmSendInput.value || '';
    var text = raw.trim();
    var limit = dmSendLimit();
    var over = raw.length > limit;
    if (el.dmSendPreview) {
      el.dmSendPreview.textContent = text || '弹幕预览';
      el.dmSendPreview.classList.toggle('is-placeholder', !text);
      el.dmSendPreview.style.color = text ? dmSendHex(dmSend.color) : '';
      el.dmSendPreview.style.fontSize = text ? Math.max(13, Math.min(24, dmSend.fontSize * 0.64)) + 'px' : '';
      el.dmSendPreview.title = text;
    }
    if (el.dmSendSubmit) {
      el.dmSendSubmit.disabled = !!dmSend.pending || !text || over;
      el.dmSendSubmit.textContent = dmSend.pending ? '发送中…' : '发送';
    }
    if (el.dmSendBtn) {
      var colorButton = el.dmSendColors.find(function (b) { return Number(b.getAttribute('data-dm-color')) === dmSend.color; });
      var modeLabel = dmSend.mode === 5 ? '顶部' : (dmSend.mode === 4 ? '底部' : '滚动');
      var sizeLabel = dmSend.fontSize === 18 ? '小' : (dmSend.fontSize === 36 ? '大' : (dmSend.fontSize === 45 ? '特大' : '标准'));
      var styleName = (colorButton ? colorButton.getAttribute('aria-label') : '白色') + ' · ' + modeLabel + ' · ' + sizeLabel;
      el.dmSendBtn.style.setProperty('--dm-style-color', dmSendHex(dmSend.color));
      el.dmSendBtn.title = '弹幕样式：' + styleName;
      el.dmSendBtn.setAttribute('aria-label', '弹幕样式：' + styleName);
    }
    el.dmSendInput.readOnly = !!dmSend.pending;
  }

  function syncDmSendOptions() {
    el.dmSendModes.forEach(function (b) {
      var on = Number(b.getAttribute('data-dm-mode')) === dmSend.mode;
      b.classList.toggle('on', on);
      b.setAttribute('aria-pressed', on ? 'true' : 'false');
    });
    el.dmSendSizes.forEach(function (b) {
      var on = Number(b.getAttribute('data-dm-size')) === dmSend.fontSize;
      b.classList.toggle('on', on);
      b.setAttribute('aria-pressed', on ? 'true' : 'false');
    });
    el.dmSendColors.forEach(function (b) {
      var on = Number(b.getAttribute('data-dm-color')) === dmSend.color;
      b.classList.toggle('on', on);
      b.setAttribute('aria-pressed', on ? 'true' : 'false');
    });
    renderDmSend();
  }

  function syncDmSendKind() {
    if (!el.dmSendInput) return;
    var limit = dmSendLimit();
    el.dmSendInput.maxLength = limit;
    el.dmSendInput.placeholder = state.isLive ? '发个弹幕见证当下' : '发个友善的弹幕见证当下';
    if (!dmSend.pending) dmSendDraftHint();
    renderDmSend();
  }

  function positionDmSendPop() {
    if (!dmSendIsOpen()) return;
    var sr = el.stage.getBoundingClientRect();
    var anchor = (el.dmSendBtn.closest && el.dmSendBtn.closest('.dm-composer')) || el.dmSendBtn;
    var ar = anchor.getBoundingClientRect();
    var w = el.dmSendPop.offsetWidth || 332;
    var right = Math.max(8, Math.min(sr.right - ar.right, Math.max(8, sr.width - w - 8)));
    el.dmSendPop.style.right = Math.round(right) + 'px';
    el.dmSendPop.style.bottom = Math.round(Math.max(8, sr.bottom - ar.top + 10)) + 'px';
    el.dmSendPop.style.maxHeight = Math.max(120, Math.floor(ar.top - sr.top - 12)) + 'px';
  }

  function positionCcPop() {
    if (!el.ccPop || !el.ccBtn || !el.ccPop.classList.contains('open')) return;
    var sr = el.stage.getBoundingClientRect();
    var ar = el.ccBtn.getBoundingClientRect();
    var w = el.ccPop.offsetWidth || 252;
    var centeredRight = sr.right - (ar.left + ar.width / 2 + w / 2);
    el.ccPop.style.right = Math.round(Math.max(8, Math.min(centeredRight, Math.max(8, sr.width - w - 8)))) + 'px';
    el.ccPop.style.bottom = Math.round(Math.max(8, sr.bottom - ar.top + 10)) + 'px';
    el.ccPop.style.maxHeight = Math.max(120, Math.floor(ar.top - sr.top - 12)) + 'px';
  }

  function toggleDmSendPop() {
    if (!el.dmSendPop || !el.dmSendBtn || !el.dmSendInput) return;
    var opening = !dmSendIsOpen();
    closePops();
    if (!opening) return;
    syncDmSendOptions();
    syncDmSendKind();
    el.dmSendPop.classList.add('open');
    el.dmSendPop.setAttribute('aria-hidden', 'false');
    el.dmSendBtn.setAttribute('aria-expanded', 'true');
    el.dmSendBtn.classList.add('on');
    positionDmSendPop();
    wake();
  }

  function submitDmSend() {
    if (!el.dmSendInput || dmSend.pending) return;
    var text = (el.dmSendInput.value || '').trim();
    var limit = dmSendLimit();
    if (!text) { setDmSendStatus('请输入弹幕内容', true); el.dmSendInput.focus(); return; }
    if (text.length > limit) { dmSendDraftHint(); el.dmSendInput.focus(); return; }
    var requestId = 'dm-' + (++dmSend.requestId);
    var sent = Bridge.send('danmaku-send', {
      requestId: requestId, text: text, mode: dmSend.mode, fontSize: dmSend.fontSize, color: dmSend.color,
      progressMs: Math.max(0, Math.round((Number(video.currentTime) || 0) * 1000)),
    });
    if (!sent) { setDmSendStatus('当前环境无法发送弹幕', true); return; }
    dmSend.pending = requestId;
    setDmSendStatus('正在发送…', false);
    renderDmSend();
  }

  function finishDmSend(value) {
    if (!value || typeof value !== 'object' || !dmSend.pending || value.requestId !== dmSend.pending) return;
    dmSend.pending = '';
    if (value.ok) {
      if (el.dmSendInput) el.dmSendInput.value = '';
      renderDmSend();
      setDmSendStatus('已发送，可以继续发一条', false);
    } else {
      renderDmSend();
      setDmSendStatus('发送失败，内容已保留', true);
    }
    wake();
  }

  function bindDmSendComposer() {
    if (!el.dmSendPop || !el.dmSendBtn || !el.dmSendInput) return;
    el.dmSendBtn.addEventListener('click', function (e) { e.stopPropagation(); toggleDmSendPop(); });
    // The panel is click-only: it stays open while the pointer travels to the input or swatches.
    el.dmSendPop.addEventListener('pointerdown', function (e) { e.stopPropagation(); });
    el.dmSendPop.addEventListener('click', function (e) { e.stopPropagation(); });
    el.dmSendInput.addEventListener('input', function () {
      if (!dmSend.pending) dmSendDraftHint();
      renderDmSend();
      wake();
    });
    el.dmSendInput.addEventListener('keydown', function (e) {
      e.stopPropagation();
      if (e.isComposing || e.keyCode === 229) return;
      if (e.key === 'Enter') { e.preventDefault(); submitDmSend(); }
      else if (e.key === 'Escape') { e.preventDefault(); el.dmSendInput.blur(); closePops(); wake(); }
    });
    el.dmSendInput.addEventListener('focus', function () { if (state.isLive) armLiveIdle(); else wake(); });
    el.dmSendInput.addEventListener('blur', function () { if (state.isLive) armLiveIdle(); else wake(); });
    el.dmSendSubmit.addEventListener('click', function (e) { e.stopPropagation(); submitDmSend(); });
    el.dmSendModes.forEach(function (b) {
      b.addEventListener('click', function () { dmSend.mode = Number(b.getAttribute('data-dm-mode')) || 1; syncDmSendOptions(); wake(); });
    });
    el.dmSendSizes.forEach(function (b) {
      b.addEventListener('click', function () { dmSend.fontSize = Number(b.getAttribute('data-dm-size')) || 25; syncDmSendOptions(); wake(); });
    });
    el.dmSendColors.forEach(function (b) {
      b.addEventListener('click', function () { dmSend.color = Number(b.getAttribute('data-dm-color')) || 0; syncDmSendOptions(); wake(); });
    });
    renderDmSend();
  }


  var layoutRaf = 0;

  function scheduleLayout() {
    if (layoutRaf) return;
    layoutRaf = requestAnimationFrame(function () {
      layoutRaf = 0;
      applyVideoPresentation();
      positionDmSendPop();
      positionCcPop();
      Danmaku.resize();
      Subtitles.layout();
      Heat.draw();
      fitChapterLabels();
    });
  }

  /* ---- 11. transport state out ------------------------------------------ */

  var lastStateAt = 0, stateTimer = 0;

  function snapshotState() {
    return {
      // Match the transport control's state: play() clears paused immediately, while
      // readyState can still be below HAVE_FUTURE_DATA during startup/buffering.
      // Requiring readyState > 2 here swallowed the initial "playing" report (the
      // play event fires before enough data arrives, and readyState recovery did not
      // resend state), leaving the collection panel stuck on "已暂停".
      playing: !video.paused && !video.ended,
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
    var resumeSeek = false;
    if (state.pendingStart > 0.2) {
      var d = mediaDuration();
      var target = d > 0 ? Math.min(state.pendingStart, Math.max(0, d - 0.15)) : state.pendingStart;
      try { video.currentTime = target; } catch (e) { /* noop */ }
      Heat.resetMark();
      state.pendingStart = 0;
      resumeSeek = true;
    }
    try { video.volume = state.settings.volume; } catch (e) { /* noop */ }
    try { video.muted = !!state.settings.muted; } catch (e) { /* noop */ }
    try { video.playbackRate = state.rate; } catch (e) { /* noop */ }
    Danmaku.resize();
    updateTransportUI();
    updateVolumeUI();
    if (resumeSeek) {
      /* Keep the loading surface over the first frame until DASH reaches the
         stored position, otherwise entry flashes 0:00 before jumping. */
      state.resumeSeekPending = true;
      setBuffering(true, '定位到上次播放位置…');
      var seekToken = state.loadToken;
      setTimeout(function () {
        if (seekToken !== state.loadToken || !state.resumeSeekPending) return;
        state.resumeSeekPending = false;
        setBuffering(false);
        maybeAutoStart();
      }, 4000);
    } else {
      setBuffering(false);
      maybeAutoStart();
    }
    sendState(true);
    Heat.draw();
  }

  function onPlay() {
    state.playing = true;
    state.autoStarted = true;
    resumeAudioGraph();
    updateTransportUI();
    setBuffering(false);
    sendState(true);
    wake();
  }

  function onPause() {
    state.playing = false;
    Heat.finish();
    updateTransportUI();
    updateVolumeUI();
    sendState(true);
    wake();
    // A live stream that pauses by itself (not via the pause control) resumes on its own.
    // Explicit pauses set liveUserPaused in pause(), so those are left alone.
    if (state.isLive && state.loaded && !state.liveUserPaused && !state.error) {
      var token = state.loadToken;
      setTimeout(function () {
        if (token !== state.loadToken) return;
        resumeLiveIfNeeded();
      }, 350);
    }
  }

  function onEnded() {
    state.playing = false;
    Heat.finish();
    updateTransportUI();
    if (state.isLive) {
      /* A live stream that ends was cut or switched at the source: the viewer did not
         finish watching it. Ask the room page for a fresh address instead of resting
         on the centre play button. */
      refreshLiveStream('直播流中断，正在重新连接…', true);
      wake();
      return;
    }
    showCenterPlay(true);
    Bridge.send('ended');
    sendState(true);
    hidePill();
    wake();
  }

  /* Native HLS (WKWebView / WebView2) has no hls.js error events: an unsupported or
     undecodable HEVC tier surfaces as a media element error before metadata arrives.
     Route that through the same one-shot live codec fallback as the hls.js path. */
  function tryNativeLiveCodecFallback(err) {
    if (media.hlsJs || !state.isLive || state.kind !== 'hls' || state.loaded || state.codecFallbackPending) return false;
    if (!err || (err.code !== 3 && err.code !== 4)) return false;
    triggerLiveCodecFallback();
    return true;
  }

  function reportVideoError() {
    // Errors queued by the discarded source while a staged quality fallback is in flight must not trigger a live refresh.
    if (state.codecFallbackPending) return;
    var err = video.error;
    if (tryNativeLiveCodecFallback(err)) return;
    fail((err && MEDIA_ERRORS[err.code]) ? MEDIA_ERRORS[err.code] : '视频播放出错');
  }

  function onVideoError() {
    if (!state.url) return;
    var since = state.teardownAt ? nowMs() - state.teardownAt : 1e9;
    if (since < 600) {
      /* the error may belong to the source we just discarded: re-check once the switch settles */
      clearTimeout(errorRecheck);
      errorRecheck = setTimeout(function () {
        var e = video.error;
        if (e && state.url) reportVideoError();
      }, 620 - since);
      return;
    }
    reportVideoError();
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
    video.addEventListener('playing', function () {
      setBuffering(false);
      clearStallWatchdog();
      state.recoveries = 0;
      /* Older WebKit without frame callbacks: give the visible renderer time to
         present its first frame behind the entry surface. */
      if (typeof video.requestVideoFrameCallback !== 'function') {
        var token = state.loadToken;
        setTimeout(function () { if (token === state.loadToken) dismissBoot(); }, 280);
      }
    });
    video.addEventListener('seeking', function () { Danmaku.seekTo(video.currentTime || 0); });
    video.addEventListener('seeked', function () {
      if (state.resumeSeekPending) {
        state.resumeSeekPending = false;
        setBuffering(false);
        maybeAutoStart();
      }
      onSeekWaitSeeked();
      Danmaku.seekTo(video.currentTime || 0);
      sendState(true);
    });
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
    video.addEventListener('loadeddata', function () {
      setBuffering(false);
      // With autoplay off no frame callback is expected. Lift the entry gate
      // after giving the native paused poster a moment to render.
      if (!state.settings.autoPlay && state.loaded) dismissBoot();
    });
    // Paused VOD pages let the animation loop sleep. State changes still need
    // one frame to repaint progress, heat, danmaku or subtitles.
    ['seeking', 'seeked', 'timeupdate', 'durationchange', 'loadedmetadata', 'loadeddata', 'canplay']
      .forEach(function (type) { video.addEventListener(type, ensureLoop); });
  }

  /* ---- 13. controls ------------------------------------------------------ */

  var lastDragSeekAt = 0;

  function ratioFromClientX(clientX) {
    var rect = el.track.getBoundingClientRect();
    if (!rect.width) return 0;
    return clamp((clientX - rect.left) / rect.width, 0, 1);
  }

  /* Only the chapter segment under the pointer swells while hovering or dragging the
     seek bar; the rest of the segmented track keeps its thin height. */
  function clearChapterHover() {
    if (hotChapIndex >= 0) {
      for (var i = 0; i < chapterSegEls.length; i++) {
        if (chapterSegEls[i].node) chapterSegEls[i].node.classList.remove('hot');
      }
    }
    hotChapIndex = -1;
  }

  function updateChapterHover(t) {
    if (!el.track.classList.contains('segmented') || !chapterSegEls.length) {
      clearChapterHover();
      return;
    }
    var idx = -1;
    for (var i = 0; i < chapterSegEls.length; i++) {
      var seg = chapterSegEls[i];
      if (t >= seg.from && (t < seg.to || i === chapterSegEls.length - 1)) { idx = i; break; }
    }
    if (idx === hotChapIndex) return;
    hotChapIndex = idx;
    for (var j = 0; j < chapterSegEls.length; j++) {
      chapterSegEls[j].node.classList.toggle('hot', j === idx);
    }
  }

  function onSeekHover(e) {
    if (state.isLive) { clearChapterHover(); return; }
    var d = mediaDuration();
    if (!(d > 0)) { clearChapterHover(); return; }
    var t = ratioFromClientX(e.clientX) * d;
    updateChapterHover(t);
    updateSponsorHover(t);
  }

  function onSeekDown(e) {
    if (state.isLive || !state.loaded) return;
    if (typeof e.button === 'number' && e.button !== 0) return;
    state.seeking = true;
    seekGestureOrigin = isFinite(video.currentTime) ? video.currentTime : 0;
    Heat.resetMark();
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
    updateChapterHover(t);
    updateSponsorHover(t);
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
    if (isFinite(t)) commitSeek(t, Math.abs(t - seekGestureOrigin) > 0.05, true);
    hidePreview();
    sendState(true);
    wake();
    if (!state.isLive) {
      var rect = el.frame.getBoundingClientRect();
      if (e.clientX < rect.left || e.clientX > rect.right || e.clientY < rect.top || e.clientY > rect.bottom)
        hideVodChrome();
    }
  }

  /* ---- wheel-adjusted sliders ------------------------------------------- */

  function wheelNotches(e) {
    var dy = num(e && e.deltaY, 0);
    if (!dy) return 0;
    if (e.deltaMode === 1) return dy / 3;   // lines
    if (e.deltaMode === 2) return dy * 5;   // pages
    return dy / 40;                         // pixels: one mouse notch is about 40px
  }

  function bindRangeWheel() {
    var inputs = document.querySelectorAll('input[type="range"]');
    for (var i = 0; i < inputs.length; i++) {
      (function (input) {
        var accum = 0;
        input.addEventListener('wheel', function (e) {
          var notches = wheelNotches(e);
          if (!notches) return;
          e.preventDefault();
          e.stopPropagation();
          accum += notches;
          var whole = accum < 0 ? Math.ceil(accum) : Math.floor(accum);
          if (!whole) return;
          accum -= whole;
          var min = num(input.min, 0);
          var max = num(input.max, 100);
          var step = num(input.step, 1) || 1;
          var cur = num(input.value, min);
          // Scroll up increases, matching the AwAUI sliders and keyboard arrows.
          var next = clamp(Math.round((cur - whole * step) / step) * step, min, max);
          next = Math.round(next * 1000) / 1000;
          if (next === cur) { accum = 0; return; }
          input.value = String(next);
          input.dispatchEvent(new Event('input', { bubbles: true }));
        }, { passive: false });
      })(inputs[i]);
    }
  }

  function bindSeek() {
    el.seekArea.addEventListener('pointerdown', onSeekDown);
    el.seekArea.addEventListener('pointerenter', onSeekHover);
    el.seekArea.addEventListener('pointermove', onSeekMove);
    el.seekArea.addEventListener('pointerup', onSeekUp);
    el.seekArea.addEventListener('pointercancel', onSeekUp);
    el.seekArea.addEventListener('pointerleave', function () { clearChapterHover(); clearSponsorHover(); if (!state.seeking) hidePreview(); });
    // Wheel over the progress bar seeks by 5s per notch (scroll up = forward).
    var seekWheelAccum = 0;
    el.seekArea.addEventListener('wheel', function (e) {
      if (state.isLive || !state.loaded) return;
      var notches = wheelNotches(e);
      if (!notches) return;
      e.preventDefault();
      e.stopPropagation();
      seekWheelAccum += notches;
      var whole = seekWheelAccum < 0 ? Math.ceil(seekWheelAccum) : Math.floor(seekWheelAccum);
      if (!whole) return;
      seekWheelAccum -= whole;
      seekBy(-whole * 5);
      wake();
    }, { passive: false });
    if (el.chapterBtn) {
      el.chapterBtn.addEventListener('pointerdown', function (e) { e.stopPropagation(); });
      // Hover is the primary way in; click still opens it for keyboard/touch without
      // toggling closed on the click that follows an already-open hover.
      el.chapterBtn.addEventListener('pointerenter', function () { chapterHoverBtn = true; showChapterMenu(); });
      el.chapterBtn.addEventListener('pointerleave', function () { chapterHoverBtn = false; if (!chapterHoverPop) scheduleChapterClose(); });
      el.chapterBtn.addEventListener('click', function (e) {
        e.stopPropagation();
        showChapterMenu();
        wake();
      });
    }
    if (el.chapterPop) {
      el.chapterPop.addEventListener('pointerdown', function (e) { e.stopPropagation(); });
      el.chapterPop.addEventListener('pointerenter', function () { chapterHoverPop = true; cancelChapterClose(); });
      el.chapterPop.addEventListener('pointerleave', function () { chapterHoverPop = false; if (!chapterHoverBtn) scheduleChapterClose(); });
      el.chapterPop.addEventListener('click', function (e) {
        e.stopPropagation();
        var item = (e.target && e.target.closest) ? e.target.closest('.chapter-item') : null;
        if (!item) return;
        var idx = Number(item.getAttribute('data-index'));
        var seg = isFinite(idx) ? chapterSegs[idx] : null;
        if (!seg) return;
        closeChapterMenu();
        hidePreview();
        commitSeek(seg.from, undefined, true);
        wake();
      });
    }
    document.addEventListener('pointerdown', function (e) {
      if (!el.chapterPop || !el.chapterPop.classList.contains('open')) return;
      var t = e.target;
      if (el.chapterPop.contains(t) || (el.chapterBtn && el.chapterBtn.contains(t))) return;
      closeChapterMenu();
    }, true);
  }

  var dmSendTimer = 0;

  function queueDanmakuSettings() {
    if (dmSendTimer) return;
    dmSendTimer = setTimeout(function () {
      dmSendTimer = 0;
      Bridge.send('danmaku-settings', { settings: cloneDanmaku() });
    }, 240);
  }

  var controlTipTimer = 0;

  function hideControlTip() {
    if (controlTipTimer) { clearTimeout(controlTipTimer); controlTipTimer = 0; }
    if (!el.controlTip) return;
    el.controlTip.classList.remove('show');
    el.controlTip.setAttribute('aria-hidden', 'true');
  }

  function showControlTipNow(btn) {
    if (!el.controlTip || !btn) return;
    var text = btn.getAttribute('data-tip') || btn.getAttribute('aria-label') || '';
    if (!text) return;
    el.controlTip.textContent = text;
    el.controlTip.classList.add('show');
    el.controlTip.setAttribute('aria-hidden', 'false');
    var fr = el.frame.getBoundingClientRect();
    var br = btn.getBoundingClientRect();
    var tw = el.controlTip.offsetWidth;
    var th = el.controlTip.offsetHeight;
    var x = br.left - fr.left + br.width / 2;
    var minX = 8 + tw / 2;
    var maxX = fr.width - 8 - tw / 2;
    x = maxX < minX ? fr.width / 2 : clamp(x, minX, maxX);
    var y = br.top - fr.top - th - 8;
    if (y < 8) y = Math.min(fr.height - th - 8, br.bottom - fr.top + 8);
    el.controlTip.style.left = x.toFixed(1) + 'px';
    el.controlTip.style.top = Math.max(8, y).toFixed(1) + 'px';
  }

  /* Hover/focus hints appear at once; only the fade transition is animated. */
  function showControlTip(btn) {
    if (!el.controlTip || !btn) return;
    if (controlTipTimer) { clearTimeout(controlTipTimer); controlTipTimer = 0; }
    showControlTipNow(btn);
  }

  function bindControlTips() {
    if (!el.controlTip || !el.controls) return;
    // Controls that open a hover panel already explain themselves; don't stack a
    // tooltip on top of the panel trigger.
    var buttons = el.controls.querySelectorAll('.btn-row button:not([aria-haspopup])');
    Array.prototype.forEach.call(buttons, function (btn) {
      btn.addEventListener('pointerenter', function () { showControlTip(btn); });
      btn.addEventListener('pointerleave', hideControlTip);
      btn.addEventListener('pointerdown', hideControlTip);
      btn.addEventListener('focus', function () { showControlTipNow(btn); });
      btn.addEventListener('blur', hideControlTip);
    });
    if (el.sideToggle) {
      el.sideToggle.addEventListener('pointerenter', function () { showControlTip(el.sideToggle); });
      el.sideToggle.addEventListener('pointerleave', hideControlTip);
      el.sideToggle.addEventListener('pointerdown', hideControlTip);
    }
  }

  /* The in-player sidebar toggle mirrors the native collapsed state. */
  function renderSideToggle() {
    if (!el.sideToggle) return;
    var collapsed = !!state.sidebarCollapsed;
    el.sideToggle.classList.toggle('collapsed', collapsed);
    var label = collapsed ? '展开侧边栏' : '收起侧边栏';
    el.sideToggle.setAttribute('aria-label', label);
    el.sideToggle.setAttribute('data-tip', label);
  }

  /* The live chat panel owns the composer while it is visible; the
     control-bar composer is only offered once that list is collapsed. */
  function syncLiveComposer() {
    el.stage.classList.toggle('live-chat-collapsed', state.isLive && !!state.sidebarCollapsed);
  }

  function bindControls() {
    if (el.sideToggle) {
      renderSideToggle();
      el.sideToggle.addEventListener('click', function (e) {
        e.stopPropagation();
        Bridge.send('toggle-sidebar');
        wake();
      });
    }
    el.playBtn.addEventListener('click', function () { toggle(); wake(); });
    var refreshBtn = $('refresh-btn');
    if (refreshBtn) refreshBtn.addEventListener('click', function (e) {
      e.stopPropagation();
      Bridge.send('refresh-live');
    });
    bindDmSendComposer();
    el.centerPlay.addEventListener('click', function () { toggle(); wake(); });
    el.muteBtn.addEventListener('click', function () { setMuted(); wake(); });

    el.volRange.addEventListener('input', function () { setVolume(num(el.volRange.value, 0) / 100); });
    el.volWrap.addEventListener('pointerenter', function () { el.volWrap.classList.add('open'); });
    el.volWrap.addEventListener('pointerleave', function () { el.volWrap.classList.remove('open'); });

    el.dmBtn.addEventListener('click', function () {
      setDanmakuEnabled(!state.settings.danmaku.enabled);
      wake();
    });
    // All three control-bar panels (danmaku settings, quality, speed) open on hover and
    // stay open while the pointer is on the trigger or its list; a click keeps them open
    // for touch/keyboard use.
    el.dmSettingsBtn.addEventListener('click', function (e) { e.stopPropagation(); showPop('dm'); });
    el.qualityBtn.addEventListener('click', function (e) { e.stopPropagation(); showPop('quality'); });
    el.rateBtn.addEventListener('click', function (e) { e.stopPropagation(); showPop('rate'); });
    bindHoverPop('dm', el.dmSettingsBtn, el.dmPop);
    bindHoverPop('quality', el.qualityBtn, el.qualityPop);
    bindHoverPop('rate', el.rateBtn, el.ratePop);
    if (el.playSettingsBtn) {
      el.playSettingsBtn.addEventListener('click', function (e) { e.stopPropagation(); showPop('play'); });
      bindHoverPop('play', el.playSettingsBtn, el.playSettingsPop);
    }
    if (el.playCdnNode) el.playCdnNode.addEventListener('click', function (e) {
      e.stopPropagation();
      setCdnOpen(true);
      wake();
    });
    if (el.playCdnBack) el.playCdnBack.addEventListener('click', function (e) {
      e.stopPropagation();
      popLayoutChangeAt = Date.now();
      setCdnOpen(false);
      wake();
    });
    function startCdnTest(region) {
      if (!region || state.cdn.testing) return;
      var openOverseas = region === 'overseas' && !state.cdn.overseasOpen;
      state.cdn.testing = region;
      state.cdn.error = '';
      state.cdn.status = '';
      renderCdnPanel();
      if (openOverseas) toggleCdnOverseas();
      if (!Bridge.send('cdn-test', { region: region })) {
        state.cdn.testing = '';
        state.cdn.error = '当前环境无法连接测速服务';
        renderCdnPanel();
      }
      wake();
    }
    [el.playCdnTestDomestic, el.playCdnTestOverseas].forEach(function (btn) {
      if (!btn) return;
      btn.addEventListener('click', function (e) {
        e.stopPropagation();
        startCdnTest(btn.getAttribute('data-region'));
      });
    });
    if (el.ccBtn) {
      el.ccBtn.addEventListener('click', function (e) {
        e.stopPropagation();
        // A click toggles subtitles; the language/settings panel stays on hover.
        if (Subtitles.count() === 0) { showPop('cc'); wake(); return; }
        Subtitles.setEnabled(!state.settings.subtitle.enabled);
      });
      bindHoverPop('cc', el.ccBtn, el.ccPop);
    }
    if (el.ccEnabled) el.ccEnabled.addEventListener('click', function (e) {
      e.stopPropagation();
      Subtitles.setEnabled(!state.settings.subtitle.enabled);
    });
    if (el.ccBilingual) el.ccBilingual.addEventListener('click', function (e) {
      e.stopPropagation();
      Subtitles.setBilingual(!state.settings.subtitle.bilingual);
    });
    if (el.ccMore) el.ccMore.addEventListener('click', function (e) {
      e.stopPropagation();
      setCcExpanded(!el.ccPop.classList.contains('expanded'));
      wake();
    });
    function ccChipGroup(container, attr, field, numeric) {
      if (!container) return;
      container.addEventListener('click', function (e) {
        var chip = e.target && e.target.closest ? e.target.closest('[' + attr + ']') : null;
        if (!chip || !container.contains(chip)) return;
        e.stopPropagation();
        var raw = chip.getAttribute(attr);
        Subtitles.setStyle(field, numeric ? Number(raw) : raw);
      });
    }
    ccChipGroup(el.ccSizes, 'data-font-scale', 'fontScale', true);
    ccChipGroup(el.ccColors, 'data-color', 'color', false);
    ccChipGroup(el.ccShadows, 'data-shadow', 'shadow', true);
    ccChipGroup(el.ccPositions, 'data-position', 'position', false);
    if (el.ccScale) el.ccScale.addEventListener('click', function (e) {
      e.stopPropagation();
      Subtitles.setStyle('scale', state.settings.subtitle.scale === false);
    });
    if (el.ccBold) el.ccBold.addEventListener('click', function (e) {
      e.stopPropagation();
      Subtitles.setStyle('bold', !state.settings.subtitle.bold);
    });
    if (el.ccFade) el.ccFade.addEventListener('click', function (e) {
      e.stopPropagation();
      Subtitles.setStyle('fade', !state.settings.subtitle.fade);
    });
    if (el.ccReset) el.ccReset.addEventListener('click', function (e) {
      e.stopPropagation();
      Subtitles.resetStyle();
    });
    if (el.ccOpacity) el.ccOpacity.addEventListener('input', function () {
      var v = Math.round(clamp(num(el.ccOpacity.value, 87), 10, 100));
      state.settings.subtitle.opacity = v;
      el.ccOpacity.style.setProperty('--fill', Math.round(((v - 10) / 90) * 100) + '%');
      el.ccOpacityVal.textContent = v + '%';
      Subtitles.applyStyle();
      Subtitles.queueSettings();
    });
    if (el.setAutoplay) el.setAutoplay.addEventListener('click', function (e) { e.stopPropagation(); togglePlaySwitch('autoPlay'); });
    if (el.setMirror) el.setMirror.addEventListener('click', function (e) { e.stopPropagation(); togglePlaySwitch('mirror'); });
    if (el.setLoopSingle) el.setLoopSingle.addEventListener('click', function (e) { e.stopPropagation(); togglePlaySwitch('loopSingle'); });
    if (el.setLoopList) el.setLoopList.addEventListener('click', function (e) { e.stopPropagation(); togglePlaySwitch('loopList'); });
    if (el.setRounded) el.setRounded.addEventListener('click', function (e) { e.stopPropagation(); togglePlaySwitch('roundedCorners'); });
    if (el.playMoreSettings) el.playMoreSettings.addEventListener('click', function (e) {
      e.stopPropagation();
      setPlayExpanded(!el.playSettingsPop.classList.contains('expanded'));
      wake();
    });
    if (el.playSettingsPop) el.playSettingsPop.addEventListener('click', function (e) {
      var chip = e.target && e.target.closest ? e.target.closest('.play-chip') : null;
      if (!chip || !el.playSettingsPop.contains(chip)) return;
      e.stopPropagation();
      setPlayChoice(chip.getAttribute('data-group'), chip.getAttribute('data-value'));
    });

    el.theaterBtn.addEventListener('click', function () { setTheater(); });
    if (el.hdrBtn) el.hdrBtn.addEventListener('click', function (e) { e.stopPropagation(); toggleHdr(); });
    el.fullscreenBtn.addEventListener('click', function () { toggleFullscreen(); });
    el.retryBtn.addEventListener('click', function () {
      if (state.isLive) { refreshLiveStream('正在刷新直播流…'); return; }
      /* A manual retry gets a fresh budget: automatic attempts already stopped at the
         limit that showed the error overlay. */
      state.recoveries = 0;
      retry();
    });

    el.skipPill.addEventListener('click', function () {
      var item = state.assist.active || assistAt(video.currentTime || 0);
      if (!item) return;
      state.assist.skipped[item.key] = true;
      if (item.dm) state.dmSkip.pending = null;
      commitSeek(item.to);
      hidePill();
      showSkipUndo(item.dm ? '已空降 ' + fmtTime(item.to) : '已跳过' + item.label, item.from, item.key);
      wake();
    });

    if (el.skipUndo) el.skipUndo.addEventListener('click', function () {
      var undo = state.assist.undo;
      if (!undo) return;
      state.assist.skipped[undo.key] = true;
      hideSkipUndo();
      commitSeek(undo.from);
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
      var opening = !el.dmPop.classList.contains('expanded');
      setDmExpanded(opening);
      if (opening) syncDmControls();
      wake();
    });

    el.dmDensity.addEventListener('input', function () {
      var v = Math.round(clamp(num(el.dmDensity.value, 75), 0, 100));
      state.settings.danmaku.density = v;
      el.dmDensity.style.setProperty('--fill', v + '%');
      el.dmDensityVal.textContent = v + '%';
      Danmaku.refresh();
      queueDanmakuSettings();
    });
    el.dmArea.addEventListener('input', function () {
      var v = Math.round(clamp(num(el.dmArea.value, 60), 20, 100));
      state.settings.danmaku.area = v;
      el.dmArea.style.setProperty('--fill', Math.round(((v - 20) / 80) * 100) + '%');
      el.dmAreaVal.textContent = v + '%';
      Danmaku.refresh();
      queueDanmakuSettings();
    });
    el.dmStroke.addEventListener('input', function () {
      var v = Math.round(clamp(num(el.dmStroke.value, 2), 0, 4));
      state.settings.danmaku.stroke = v;
      el.dmStroke.style.setProperty('--fill', Math.round((v / 4) * 100) + '%');
      el.dmStrokeVal.textContent = String(v);
      Danmaku.refresh();
      queueDanmakuSettings();
    });

    function toggleDmChoice(btn, key) {
      if (!btn) return;
      var d = state.settings.danmaku;
      d[key] = !d[key];
      markDmToggle(btn, d[key], btn.getAttribute('role') === 'switch' ? 'aria-checked' : 'aria-pressed');
      Danmaku.refresh();
      queueDanmakuSettings();
      wake();
    }
    [
      [el.dmShowScroll, 'showScroll'], [el.dmShowTop, 'showTop'], [el.dmShowBottom, 'showBottom'],
      [el.dmBold, 'bold'], [el.dmMerge, 'mergeSame'], [el.dmSimplify, 'autoSimplify'],
      [el.dmThirdParty, 'thirdParty'],
    ].forEach(function (pair) {
      if (pair[0]) pair[0].addEventListener('click', function () { toggleDmChoice(pair[0], pair[1]); });
    });

    var suppressFrameClickAt = 0;
    el.frame.addEventListener('click', function (e) {
      // composedPath is captured at dispatch and still contains a panel whose
      // option button was replaced during its own click handler.
      var path = typeof e.composedPath === 'function' ? e.composedPath() : [e.target];
      for (var pi = 0; pi < path.length; pi++) {
        var node = path[pi];
        if (node && node.classList && (node.classList.contains('controls') || node.classList.contains('popover')
          || node.classList.contains('center-play') || node.classList.contains('skip-pill')
          || node.classList.contains('skip-undo')
          || node.classList.contains('error-overlay') || node.classList.contains('loading')
          || node.classList.contains('ll-layer') || node.classList.contains('side-toggle')
          || node.classList.contains('tool-panel') || node.classList.contains('ctx-menu'))) return;
      }
      if (anyPopoverOpen()) { closePops(); return; }
      if (suppressFrameClickAt && nowMs() - suppressFrameClickAt < 450) { suppressFrameClickAt = 0; return; }
      if (!state.loaded) return;
      // Live rooms: clicking the picture is never a play/pause toggle. Playback is
      // controlled only by the explicit buttons (control bar and center play button).
      if (state.isLive) return;
      toggle();
      wake();
    });

    document.addEventListener('pointerdown', function (e) {
      var t = e.target;
      if (dmSendFocused() && !(t && t.closest && t.closest('.dm-composer'))) el.dmSendInput.blur();
      if (!anyPopoverOpen()) return;
      // The chapter list is a popover too, but its own items must stay clickable: without
      // this exemption its pointerdown closed the list before the click could select a row.
      if (t && t.closest && (t.closest('.popover') || t.closest('#chapter-pop') || t.closest('#chapter-menu-btn')
        || t.closest('#quality-btn') || t.closest('#rate-btn') || t.closest('#dm-settings-btn')
        || t.closest('#play-settings-btn') || t.closest('#cc-btn') || t.closest('#dm-send-btn') || t.closest('.dm-composer'))) return;
      closePops();
      // The press that dismissed a panel over the video must only dismiss it,
      // not fall through as a click-to-pause on the player surface.
      if (!(t && t.closest && t.closest('.controls, .center-play, .skip-pill, .skip-undo, .error-overlay, .loading'))) {
        suppressFrameClickAt = nowMs();
      }
    }, true);

    /* Listen on the whole stage, not only the frame: idle overlays can own the
       hit test, and entering the WebView from the app shell must reveal the
       controls immediately. The cursor itself is never hidden (see player.css). */
    el.stage.addEventListener('pointerenter', function (e) {
      if (e.pointerType === 'touch') return;
      if (state.isLive) syncLiveChrome(e);
      else wake();
    }, true);
    el.stage.addEventListener('pointermove', function (e) {
      if (state.isLive) syncLiveChrome(e);
      else wake();
    }, true);
    window.addEventListener('pointermove', function (e) {
      if (!state.isLive) wake();
    }, true);
    el.frame.addEventListener('pointerleave', function (e) {
      if (!state.seeking) hidePreview();
      if (state.isLive) revealLiveChrome(false);
      else if (e.pointerType !== 'touch' && !state.seeking) hideVodChrome();
    });
    el.controls.addEventListener('pointermove', wake);
    bindControlTips();
  }

  /* ---- 14. keyboard ------------------------------------------------------ */

  function isTypingTarget(t) {
    if (!t) return false;
    if (t.isContentEditable) return true;
    var tag = (t.tagName || '').toUpperCase();
    return tag === 'INPUT' || tag === 'TEXTAREA' || tag === 'SELECT';
  }

  /* Long-pressing → fast-forwards at 2x; a short tap still seeks +5s. */
  var forwardHold = { down: false, timer: 0, boosting: false, base: 1 };
  var FORWARD_HOLD_MS = 380;

  function startForwardHold() {
    if (forwardHold.down) return;
    forwardHold.down = true;
    forwardHold.boosting = false;
    forwardHold.base = state.rate || 1;
    forwardHold.timer = setTimeout(function () {
      forwardHold.timer = 0;
      if (!forwardHold.down || state.isLive) return;
      forwardHold.boosting = true;
      if (video.paused) play();
      try { video.playbackRate = 2; } catch (e) { /* noop */ }
      state.rate = 2;
      updateRateUI();
      renderSpeeds();
      sendState(true);
      toast('长按快进 · 2 倍速');
    }, FORWARD_HOLD_MS);
  }

  function endForwardHold(cancel) {
    if (!forwardHold.down) return;
    forwardHold.down = false;
    if (forwardHold.timer) { clearTimeout(forwardHold.timer); forwardHold.timer = 0; }
    if (forwardHold.boosting) {
      forwardHold.boosting = false;
      setRate(forwardHold.base, true);
    } else if (!cancel) {
      seekBy(5);
    }
  }

  function bindKeyboard() {
    document.addEventListener('keydown', function (e) {
      if (e.defaultPrevented) return;
      if (e.metaKey || e.ctrlKey || e.altKey) return;
      if (isTypingTarget(e.target)) return;
      if (state.isLive && (e.key === '[' || e.key === ']' || e.key === '-' || e.key === '+' || e.key === '=' || e.key === '_' || e.key === 'Subtract' || e.key === 'Add')) return;

      if (e.key === 'ArrowRight' && !state.isLive) {
        e.preventDefault();
        startForwardHold();
        wake();
        return;
      }

      // Live rooms have no pause: neither space nor K may suspend the stream
      // (space also keeps focused player buttons from being activated by the space bar).
      if (state.isLive && (e.key === ' ' || e.key === 'k' || e.key === 'K')) {
        e.preventDefault();
        return;
      }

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
        case '[': case '-': case '_': case 'Subtract': stepRate(1); break;   /* SPEEDS is descending: +1 = slower */
        case ']': case '+': case '=': case 'Add': stepRate(-1); break;        /* faster */
        case 'Escape':
          if (!$('ctx-menu').hidden) hideCtxMenu();
          else if (anyPopoverOpen()) closePops();
          else if (anyToolPanelOpen()) closeToolPanels();
          else if (state.fullscreen) setFullscreen(false);
          break;
        default: handled = false;
      }
      if (handled) { e.preventDefault(); wake(); }
    });
    document.addEventListener('keyup', function (e) {
      if (e.key === 'ArrowRight') endForwardHold(false);
    });
    window.addEventListener('blur', function () { endForwardHold(true); });
    document.addEventListener('visibilitychange', function () {
      if (document.hidden) endForwardHold(true);
    });
    // Coming back from another window / app should never leave a live stream stuck paused.
    window.addEventListener('focus', function () { resumeLiveIfNeeded(); });
    document.addEventListener('visibilitychange', function () {
      if (!document.hidden) resumeLiveIfNeeded();
    });
  }

  /* ---- 14b. right-click menu & tool panels ------------------------------ */

  var colorFx = { brightness: 100, contrast: 100, saturation: 100, hue: 0 };
  var statsTimer = 0;
  var statsPrev = { frames: 0, at: 0, fps: 0 };
  var toolPanelIds = ['color-panel', 'audio-panel', 'shortcuts-panel', 'stats-panel'];

  function applyColorFx() {
    var parts = [];
    if (colorFx.brightness !== 100) parts.push('brightness(' + (colorFx.brightness / 100).toFixed(3) + ')');
    if (colorFx.contrast !== 100) parts.push('contrast(' + (colorFx.contrast / 100).toFixed(3) + ')');
    if (colorFx.saturation !== 100) parts.push('saturate(' + (colorFx.saturation / 100).toFixed(3) + ')');
    if (colorFx.hue !== 0) parts.push('hue-rotate(' + colorFx.hue + 'deg)');
    try { video.style.filter = parts.join(' '); } catch (e) { /* noop */ }
  }

  function syncColorPanel() {
    var map = [
      ['color-brightness', 'color-brightness-val', 'brightness', '%'],
      ['color-contrast', 'color-contrast-val', 'contrast', '%'],
      ['color-saturation', 'color-saturation-val', 'saturation', '%'],
      ['color-hue', 'color-hue-val', 'hue', '°']
    ];
    map.forEach(function (m) {
      var input = $(m[0]), out = $(m[1]);
      if (input) input.value = String(colorFx[m[2]]);
      if (out) out.textContent = colorFx[m[2]] + m[3];
    });
  }

  function setColorValue(key, raw) {
    if (!(key in colorFx)) return;
    colorFx[key] = Math.round(num(raw, colorFx[key]));
    syncColorPanel();
    applyColorFx();
  }

  function resetColorFx() {
    colorFx = { brightness: 100, contrast: 100, saturation: 100, hue: 0 };
    syncColorPanel();
    applyColorFx();
    toast('已恢复默认色彩');
  }

  function syncAudioPanel() {
    var input = $('audio-gain'), out = $('audio-gain-val');
    if (input) input.value = String(Math.round(audioFx.gain));
    if (out) out.textContent = Math.round(audioFx.gain) + '%';
  }

  function setAudioGain(raw) {
    audioFx.gain = clamp(Math.round(num(raw, 100)), 100, 300);
    syncAudioPanel();
    applyVolumeBalance(!!state.isLive);
    if (audioGraph.failed) toast('当前环境不支持音效增益');
  }

  function resetAudioFx() {
    audioFx.gain = 100;
    syncAudioPanel();
    applyVolumeBalance(!!state.isLive);
    toast('已恢复默认音效');
  }

  function stopStatsTimer() {
    if (statsTimer) { clearInterval(statsTimer); statsTimer = 0; }
    statsPrev = { frames: 0, at: 0, fps: 0 };
  }

  function escHtml(s) {
    return String(s == null ? '' : s).replace(/[&<>"']/g, function (ch) {
      return ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' })[ch];
    });
  }

  function niceRateCeiling(mbps) {
    if (!(mbps > 1)) return 1;
    var exp = Math.pow(10, Math.floor(Math.log(mbps) / Math.LN10));
    var f = mbps / exp;
    var n = f <= 1 ? 1 : (f <= 2 ? 2 : (f <= 2.5 ? 2.5 : (f <= 5 ? 5 : 10)));
    return n * exp;
  }

  function speedChartHtml() {
    var series = SpeedMeter.history();
    var now = nowMs();
    var WIN = 60000, W = 300, H = 56, TOP = 4, BOTTOM = 52;
    var pts = [], peak = 0, i;
    for (i = 0; i < series.length; i++) {
      var s = series[i];
      if (!s || !(s.t >= now - WIN) || s.t > now + 500) continue;
      var bps = Math.max(0, Number(s.bps) || 0);
      if (bps > peak) peak = bps;
      pts.push({ x: Math.max(0, Math.min(W, W - (now - s.t) / WIN * W)), bps: bps });
    }
    var maxMbps = niceRateCeiling(peak * 8 / 1e6);
    function yOf(bps) { return BOTTOM - Math.min(1, (bps * 8 / 1e6) / maxMbps) * (BOTTOM - TOP); }
    var line = '', area = '', last = null;
    for (i = 0; i < pts.length; i++) {
      var x = pts[i].x.toFixed(2), y = yOf(pts[i].bps).toFixed(2);
      line += (i ? ' L' : 'M') + x + ' ' + y;
      area += (i ? ' L' : 'M' + x + ' ' + BOTTOM + ' L') + x + ' ' + y;
      last = { x: x, y: y };
    }
    if (pts.length > 1) area += ' L' + last.x + ' ' + BOTTOM + ' Z';
    var grid = '';
    [TOP, (TOP + BOTTOM) / 2, BOTTOM].forEach(function (gy) {
      grid += '<line x1="0" y1="' + gy + '" x2="' + W + '" y2="' + gy + '" stroke="var(--stroke)" stroke-width="1" ' +
        (gy === BOTTOM ? '' : 'stroke-dasharray="2 3" ') + 'vector-effect="non-scaling-stroke"/>';
    });
    var shapes = (area && pts.length > 1 ? '<path d="' + area + '" fill="url(#statsSpeedFill)"/>' : '');
    if (line) shapes += '<path d="' + line + '" fill="none" stroke="var(--accent)" stroke-width="1.6" stroke-linejoin="round" stroke-linecap="round" vector-effect="non-scaling-stroke"/>';
    if (last) shapes += '<circle cx="' + last.x + '" cy="' + last.y + '" r="2.4" fill="var(--accent)"/>';
    function axis(v) { return (Math.round(v * 100) / 100) + 'Mbps'; }
    return '<div class="stats-speed-chart">' +
      '<div class="stats-speed-head"><span>最近 60 秒</span><span>峰值 ' + (peak * 8 / 1e6).toFixed(2) + 'Mbps</span></div>' +
      '<div class="stats-speed-plot">' +
        '<div class="stats-speed-y"><span>' + axis(maxMbps) + '</span><span>' + axis(maxMbps / 2) + '</span><span>0</span></div>' +
        '<svg class="stats-speed-svg" viewBox="0 0 ' + W + ' ' + H + '" preserveAspectRatio="none" aria-hidden="true">' +
          '<defs><linearGradient id="statsSpeedFill" x1="0" y1="' + TOP + '" x2="0" y2="' + BOTTOM + '" gradientUnits="userSpaceOnUse">' +
            '<stop offset="0" stop-color="var(--accent)" stop-opacity="0.26"/><stop offset="1" stop-color="var(--accent)" stop-opacity="0"/>' +
          '</linearGradient></defs>' +
          grid + shapes +
        '</svg>' +
      '</div>' +
      '<div class="stats-speed-axis"><span>-60s</span><span>-30s</span><span>现在</span></div>' +
    '</div>';
  }

  function updateStatsPanel() {
    var body = $('stats-body');
    if (!body) return;
    var w = video.videoWidth || 0, h = video.videoHeight || 0;
    var q = (typeof video.getVideoPlaybackQuality === 'function') ? video.getVideoPlaybackQuality() : null;
    var frames = q ? num(q.totalVideoFrames, 0) : 0;
    var dropped = q ? num(q.droppedVideoFrames, 0) : 0;
    var now = nowMs();
    if (statsPrev.at > 0 && now > statsPrev.at && frames >= statsPrev.frames) {
      var inst = (frames - statsPrev.frames) * 1000 / (now - statsPrev.at);
      statsPrev.fps = statsPrev.fps > 0 ? statsPrev.fps * 0.6 + inst * 0.4 : inst;
    }
    statsPrev.frames = frames; statsPrev.at = now;
    var media = state.qualities.filter(function (q2) { return q2.qn === state.qn; })[0];
    var quality = media ? media.desc : (state.qn ? String(state.qn) : '—');
    var buffered = 0;
    try { if (video.buffered && video.buffered.length) buffered = Math.max(0, video.buffered.end(video.buffered.length - 1) - (video.currentTime || 0)); } catch (e) { /* noop */ }
    var d = mediaDuration();
    var idText = (state.bvid || (state.aid ? 'av' + state.aid : '—')) + (state.page > 1 ? ' · P' + state.page : '');
    var kernel = state.kind === 'dash' ? 'dash.js' : (state.kind === 'flv' ? 'flv.js' : (state.kind === 'hls' ? (media.hlsJs ? 'hls.js' : 'HLS (原生)') : (state.kind === 'mp4' ? 'MP4 (原生)' : state.kind)));
    var cdnText = state.cdnNode || '—';
    var cdnKey = state.cdn && state.cdn.currentKey;
    if (cdnKey && cdnKey !== 'auto' && Array.isArray(state.cdn.nodes)) {
      for (var ci = 0; ci < state.cdn.nodes.length; ci++) {
        var cn = state.cdn.nodes[ci];
        if (cn && cn.key === cdnKey && cn.host && cdnText.indexOf(cn.host) < 0) { cdnText += ' · ' + cn.host; break; }
      }
    }
    if (state.cdnHost && cdnText.indexOf(state.cdnHost) < 0) cdnText += ' · ' + state.cdnHost;
    var enhanceInfo = (window.PlayerEnhance && typeof window.PlayerEnhance.info === 'function') ? window.PlayerEnhance.info() : null;
    var srOn = !state.isLive && state.settings && (state.settings.superResolution === 'performance' || state.settings.superResolution === 'quality');
    var srText = '未启用';
    if (srOn) {
      if (enhanceInfo && !enhanceInfo.on) srText = '未生效';
      else if (enhanceInfo && enhanceInfo.sr && enhanceInfo.outW > 0) srText = enhanceInfo.outW + ' × ' + enhanceInfo.outH;
      else srText = '准备中…';
    }
    var volumeText = Math.round((video.muted ? 0 : (video.volume || 0)) * 100) + '%' + (video.muted ? '（静音）' : '');
    var rows;
    if (state.isLive) {
      // 直播没有 BV 号、超分、总时长、倍速和音量均衡，只保留直播有效的统计项。
      rows = [
        ['标题', state.title || '—'],
        ['播放内核', kernel],
        ['分辨率', w && h ? w + ' × ' + h : '直播流'],
        ['实时帧率', statsPrev.fps > 0 ? statsPrev.fps.toFixed(1) + ' fps' : '—'],
        ['总帧数 / 丢帧', q ? (frames + ' / ' + dropped) : '—'],
        ['缓冲余量', buffered > 0 ? buffered.toFixed(1) + ' s' : '0.0 s'],
        ['下载速度', SpeedMeter.bitrateText()],
        ['当前画质', quality],
        ['CDN 节点', cdnText],
        ['音量', volumeText],
        ['音效增益', Math.round(audioFx.gain) + '%']
      ];
    } else {
      rows = [
        ['标题', state.title || '—'],
        ['BV / av', idText],
        ['播放内核', kernel],
        ['分辨率', w && h ? w + ' × ' + h : '—'],
        ['超分输出', srText],
        ['实时帧率', statsPrev.fps > 0 ? statsPrev.fps.toFixed(1) + ' fps' : '—'],
        ['总帧数 / 丢帧', q ? (frames + ' / ' + dropped) : '—'],
        ['播放进度', fmtTime(video.currentTime || 0) + ' / ' + fmtTime(d)],
        ['缓冲余量', buffered > 0 ? buffered.toFixed(1) + ' s' : '0.0 s'],
        ['当前画质', quality],
        ['CDN 节点', cdnText],
        ['倍速', rateLabel(state.rate) + 'x'],
        ['音量', volumeText],
        ['音量均衡', state.settings.volumeBalance || 'standard'],
        ['音效增益', Math.round(audioFx.gain) + '%']
      ];
    }
    body.innerHTML = rows.map(function (r) {
      var row = '<div class="stats-line"><span class="stats-k">' + escHtml(r[0]) + '</span><span class="stats-v">' + escHtml(r[1]) + '</span></div>';
      if (r[0] === '下载速度') row += speedChartHtml();
      return row;
    }).join('');
  }

  function anyToolPanelOpen() {
    for (var i = 0; i < toolPanelIds.length; i++) { var p = $(toolPanelIds[i]); if (p && !p.hidden) return true; }
    return false;
  }

  function closeToolPanels() {
    toolPanelIds.forEach(function (id) { var p = $(id); if (p) { p.hidden = true; p.setAttribute('aria-hidden', 'true'); } });
    stopStatsTimer();
  }

  function openToolPanel(id) {
    closeToolPanels();
    var p = $(id);
    if (!p) return;
    p.hidden = false;
    p.setAttribute('aria-hidden', 'false');
    if (id === 'color-panel') { syncColorPanel(); applyColorFx(); }
    else if (id === 'audio-panel') { syncAudioPanel(); applyVolumeBalance(!!state.isLive); }
    else if (id === 'stats-panel') { updateStatsPanel(); statsTimer = setInterval(updateStatsPanel, 500); }
    wake();
  }

  function hideCtxMenu() {
    var menu = $('ctx-menu');
    if (!menu || menu.hidden) return;
    menu.hidden = true;
    menu.setAttribute('aria-hidden', 'true');
  }

  function showCtxMenu(x, y) {
    var menu = $('ctx-menu');
    if (!menu) return;
    closePops();
    menu.hidden = false;
    menu.setAttribute('aria-hidden', 'false');
    var vw = window.innerWidth || 1280, vh = window.innerHeight || 720;
    var mw = menu.offsetWidth || 214, mh = menu.offsetHeight || 190;
    menu.style.left = Math.max(6, Math.min(x, vw - mw - 6)) + 'px';
    menu.style.top = Math.max(6, Math.min(y, vh - mh - 6)) + 'px';
  }

  function copyPlaybackLink() {
    var url;
    if (state.isLive && state.roomId) {
      url = 'https://live.bilibili.com/' + state.roomId;
    } else {
      var id = state.bvid || (state.aid ? 'av' + state.aid : '');
      if (!id) { toast('当前视频暂不支持复制链接'); return; }
      url = 'https://www.bilibili.com/video/' + id + '?t=' + Math.max(0, video.currentTime || 0).toFixed(1);
      if (state.page > 1) url += '&p=' + state.page;
    }
    function sent() { toast('已复制到剪贴板'); }
    try {
      if (navigator.clipboard && typeof navigator.clipboard.writeText === 'function') {
        var p = navigator.clipboard.writeText(url);
        if (p && typeof p.then === 'function') {
          p.then(sent, function () { Bridge.send('copy-text', { text: url }); sent(); });
          return;
        }
      }
    } catch (e) { /* fall through to native clipboard */ }
    Bridge.send('copy-text', { text: url });
    sent();
  }

  function runCtxAction(action) {
    if (action === 'copy-link') copyPlaybackLink();
    else if (action === 'color') openToolPanel('color-panel');
    else if (action === 'audio') openToolPanel('audio-panel');
    else if (action === 'shortcuts') openToolPanel('shortcuts-panel');
    else if (action === 'stats') {
      var stats = $('stats-panel');
      if (stats && !stats.hidden) closeToolPanels(); else openToolPanel('stats-panel');
    }
  }

  function bindTools() {
    var menu = $('ctx-menu');
    if (menu) {
      menu.addEventListener('contextmenu', function (e) { e.preventDefault(); hideCtxMenu(); });
      menu.addEventListener('click', function (e) {
        var item = e.target && e.target.closest ? e.target.closest('[data-ctx]') : null;
        if (!item) return;
        e.stopPropagation();
        var action = item.getAttribute('data-ctx');
        hideCtxMenu();
        runCtxAction(action);
      });
    }
    document.addEventListener('contextmenu', function (e) {
      if (isTypingTarget(e.target)) return;
      if (e.target && e.target.closest && (e.target.closest('#ctx-menu') || e.target.closest('.tool-panel'))) { e.preventDefault(); return; }
      e.preventDefault();
      showCtxMenu(e.clientX || 0, e.clientY || 0);
    });
    document.addEventListener('pointerdown', function (e) {
      var insideMenu = !!(e.target && e.target.closest && e.target.closest('#ctx-menu'));
      if (menu && !menu.hidden && !insideMenu) hideCtxMenu();
      var insidePanel = !!(e.target && e.target.closest && e.target.closest('.tool-panel'));
      if (!insidePanel && !insideMenu) closeToolPanels();
    }, true);
    window.addEventListener('blur', function () { hideCtxMenu(); });

    ['color-close', 'audio-close', 'shortcuts-close', 'stats-close'].forEach(function (id) {
      var b = $(id);
      if (b) b.addEventListener('click', function (e) { e.stopPropagation(); closeToolPanels(); wake(); });
    });
    var map = { 'color-brightness': 'brightness', 'color-contrast': 'contrast', 'color-saturation': 'saturation', 'color-hue': 'hue' };
    Object.keys(map).forEach(function (id) {
      var input = $(id);
      if (input) input.addEventListener('input', function () { setColorValue(map[id], input.value); });
    });
    var colorReset = $('color-reset');
    if (colorReset) colorReset.addEventListener('click', function (e) { e.stopPropagation(); resetColorFx(); });
    var gain = $('audio-gain');
    if (gain) gain.addEventListener('input', function () { setAudioGain(gain.value); });
    var audioReset = $('audio-reset');
    if (audioReset) audioReset.addEventListener('click', function (e) { e.stopPropagation(); resetAudioFx(); });
    syncColorPanel();
    syncAudioPanel();
  }

  /* ---- 15. boot / public api -------------------------------------------- */

  var rafId = 0;

  function needsFrames() {
    // The boot ring is rotated by JS; once it is gone a paused VOD page only
    // needs a frame when the transport state or a user action changes.
    if (el.boot && !el.boot.hidden) return true;
    if (state.isLive) return true;
    if (state.seeking) return true;
    return !video.paused && !video.ended;
  }

  function ensureLoop() {
    if (!rafId) rafId = requestAnimationFrame(loop);
  }

  function loop() {
    rafId = 0;
    syncBootSpinner();
    var t = video.currentTime || 0;
    if (!state.loaded) {
      Danmaku.tick(t, false);
      Subtitles.tick(t);
    } else {
      var d = mediaDuration();
      if (!state.isLive && d > 0) {
        Heat.observe(t, state.seeking);
        if (!state.seeking) paintProgress(t, d);
      }
      var n = nowMs();
      if (n - assistTickAt > 200) { assistTickAt = n; updateAssist(t); }
      Danmaku.tick(t, !video.paused && !state.seeking);
      Subtitles.tick(t);
      heartbeat(t, d);
    }
    if (needsFrames()) rafId = requestAnimationFrame(loop);
  }

  function destroy() {
    if (rafId) { cancelAnimationFrame(rafId); rafId = 0; }
    if (presentTimer) { clearTimeout(presentTimer); presentTimer = 0; }
    if (bufferUiTimer) { clearTimeout(bufferUiTimer); bufferUiTimer = 0; }
    cancelSeekWait();
    clearStallWatchdog();
    teardownMedia();
    hideSkipUndo();
    state.dmSkip = { seen: {}, pending: null };
    Danmaku.clear();
    Subtitles.clear();
    LiveSuperChat.clear();
    LiveLottery.reset();
    state.loaded = false;
    state.playing = false;
    state.viewerCount = 0;
    renderViewerCount();
    el.loading.hidden = true;
    el.loading.classList.remove('seek-loading');
    showCenterPlay(false);
    hidePreview();
    closePops();
  }

  function bindWindow() {
    if (window.ResizeObserver) {
      var ro = new ResizeObserver(function () { scheduleLayout(); });
      ro.observe(el.frame);
      ro.observe(el.seekArea);
    } else {
      window.addEventListener('resize', scheduleLayout);
    }

    window.addEventListener('resize', function () { scheduleLayout(); sendState(); });

    document.addEventListener('visibilitychange', function () { if (document.hidden) sendState(true); });

    /* The host uses this to retract the expanded title-bar search box. Capture
       phase so a control that stops propagation still reports the outside click. */
    document.addEventListener('pointerdown', function () { Bridge.send('search-dismiss'); }, true);

    window.addEventListener('beforeunload', function () { Bridge.send('state', snapshotState()); });
  }

  function boot() {
    bindVideo();
    armLiveResumeWatch();
    bindSeek();
    bindRangeWheel();
    bindControls();
    bindKeyboard();
    bindTools();
    bindWindow();
    Bridge.on(onNativeMessage);

    /* keep the initial chrome in sync with the received/persisted settings */
    try { video.volume = state.settings.volume; } catch (e) { /* noop */ }
    try { video.muted = !!state.settings.muted; } catch (e) { /* noop */ }

    Danmaku.resize();
    Danmaku.setEnabled(state.settings.danmaku.enabled);
    // Live elapsed time ticks on the wall clock, independent of the media frame loop
    // (a paused or buffering live room must still advance its 直播时长).
    setInterval(updateLiveClock, 1000);
    Subtitles.refresh();
    syncDmControls();
    syncPlaySettingsUI();
    updateVolumeUI();
    updateRateUI();
    updateTransportUI();
    renderSpeeds();
    renderQualities();
    renderTicks();
    el.stage.classList.toggle('no-round', !state.settings.roundedCorners);
    applyPlaybackPresentation();
    if (!Bridge.available) {
      el.idleHint.hidden = false;
      el.title.textContent = 'BiliAwA ' + Object.keys(window).filter(function (k) { return /awa|web|chrome|bridge/i.test(k); }).join(',');
    }

    ensureLoop();
    wake();
    Bridge.send('ready');
    /* Native boot is the single animated entry indicator and stays in place
       until dismissBoot() retires it on the first real video frame. */
    schedulePresent('boot', 40);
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
    pushLiveLottery: function (value) { LiveLottery.set(value); },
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
        lottery: LiveLottery.count(),
        mirror: !!state.settings.mirror,
        loopSingle: !!state.settings.loopSingle,
        loopList: !!state.settings.loopList,
        playMode: state.settings.playMode,
        aspectRatio: state.settings.aspectRatio,
        playStrategy: state.settings.playStrategy,
        volumeBalance: state.settings.volumeBalance,
        subtitle: Subtitles.state(),
        audio: {
          mode: state.settings.volumeBalance,
          context: audioGraph.ctx ? audioGraph.ctx.state : 'none',
          failed: audioGraph.failed,
        },
      };
    },
    destroy: destroy,
  };

  boot();

})();
