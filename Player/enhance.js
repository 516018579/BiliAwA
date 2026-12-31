/*
 * BiliAwA player — optional GPU picture enhancement (WebGPU).
 *
 * Three independent features:
 *   • super resolution: the general model (Catmull-Rom bicubic upscale from nine bilinear taps
 *     followed by a contrast-adaptive sharpen that stays inside the local range) or Anime4K
 *     WebGPU 1.0.0 (CNNx2VL / CNNx2M, ModeA for low-resolution animation in quality mode);
 *   • frame interpolation: block motion estimation (coarse 32 px / fine 16 px search) on the
 *     luma plane, then both real frames are warped along that motion to the displayed moment
 *     and blended; poorly matched areas fall back to the nearer real frame.
 *   • HDR look: a tone curve applied in the final pass that deepens shadows, lifts highlights
 *     and enriches colour (an RTX Video HDR style SDR expansion, no extra network).
 *
 * The shaders and the display pacing (refresh measurement, output lattice, clock offset) are
 * adapted from Bili-Space's assets/enhance.js (GuqiGG/Bili-Space). The Anime4K bundle (MIT,
 * Anime4KWebBoost/Anime4K-WebGPU) is embedded by the host in anime4k-webgpu.js; there are no
 * downloads and no network access.
 *
 * Everything is driven by window.PlayerEnhance.apply(video, settings, isLive): the native
 * <video> keeps playing (and audible) underneath, a canvas simply covers it once the first
 * GPU frame has been drawn and validated.
 */
(function () {
  'use strict';

  if (typeof window === 'undefined' || typeof navigator === 'undefined') return;

  var BU = typeof GPUBufferUsage !== 'undefined' ? GPUBufferUsage : { COPY_DST: 0x08, UNIFORM: 0x40 };
  var TU = typeof GPUTextureUsage !== 'undefined' ? GPUTextureUsage : {
    COPY_SRC: 0x01, COPY_DST: 0x02, TEXTURE_BINDING: 0x04, STORAGE_BINDING: 0x08, RENDER_ATTACHMENT: 0x10
  };

  var SHADERS = {
    // Full-screen triangle shared by the render passes.
    vertex: `struct Out{@builtin(position) pos:vec4f,@location(0) uv:vec2f};
@vertex fn vs(@builtin(vertex_index) i:u32)->Out{var p=array<vec2f,3>(vec2f(-1.,-1.),vec2f(3.,-1.),vec2f(-1.,3.));var o:Out;o.pos=vec4f(p[i],0.,1.);o.uv=vec2f((p[i].x+1.)*.5,(1.-p[i].y)*.5);return o;}`,

    // General upscaling: Catmull-Rom bicubic from nine bilinear taps, then contrast-adaptive
    // sharpening that never overshoots the local range (no halos). u = (source width, source
    // height, sharpen amount, 0).
    general: `@group(0) @binding(0) var src:texture_2d<f32>;@group(0) @binding(1) var samp:sampler;@group(0) @binding(2) var<uniform> u:vec4f;
fn bicubic(uv:vec2f)->vec3f{let size=u.xy;let p=uv*size-.5;let f=fract(p);let base=floor(p)+.5;
  let w0=f*(-.5+f*(1.-.5*f));let w1=1.+f*f*(-2.5+1.5*f);let w2=f*(.5+f*(2.-1.5*f));let w3=f*f*(-.5+.5*f);
  let w12=w1+w2;let t0=(base-1.)/size;let t3=(base+2.)/size;let t12=(base+w2/w12)/size;
  var c=vec3f(0.);
  c+=textureSampleLevel(src,samp,vec2f(t0.x,t0.y),0.).rgb*w0.x*w0.y;c+=textureSampleLevel(src,samp,vec2f(t12.x,t0.y),0.).rgb*w12.x*w0.y;c+=textureSampleLevel(src,samp,vec2f(t3.x,t0.y),0.).rgb*w3.x*w0.y;
  c+=textureSampleLevel(src,samp,vec2f(t0.x,t12.y),0.).rgb*w0.x*w12.y;c+=textureSampleLevel(src,samp,vec2f(t12.x,t12.y),0.).rgb*w12.x*w12.y;c+=textureSampleLevel(src,samp,vec2f(t3.x,t12.y),0.).rgb*w3.x*w12.y;
  c+=textureSampleLevel(src,samp,vec2f(t0.x,t3.y),0.).rgb*w0.x*w3.y;c+=textureSampleLevel(src,samp,vec2f(t12.x,t3.y),0.).rgb*w12.x*w3.y;c+=textureSampleLevel(src,samp,vec2f(t3.x,t3.y),0.).rgb*w3.x*w3.y;
  return c;}
@fragment fn fs(@location(0) uv:vec2f)->@location(0) vec4f{
  let px=1./u.xy;let c=bicubic(uv);
  let n=textureSampleLevel(src,samp,uv+vec2f(0.,-px.y),0.).rgb;let s=textureSampleLevel(src,samp,uv+vec2f(0.,px.y),0.).rgb;
  let e=textureSampleLevel(src,samp,uv+vec2f(px.x,0.),0.).rgb;let w=textureSampleLevel(src,samp,uv+vec2f(-px.x,0.),0.).rgb;
  let lo=min(min(min(n,s),min(e,w)),c);let hi=max(max(max(n,s),max(e,w)),c);
  let amount=u.z*sqrt(clamp(min(lo,1.-hi)/max(hi,vec3f(.001)),vec3f(0.),vec3f(1.)));
  let sharp=c+(c-(n+s+e+w)*.25)*amount*2.;
  return vec4f(clamp(sharp,lo,hi),1.);}`,

    // Block motion: for each block of the newest frame, the offset d with newest(x) ≈
    // previous(x + d), in source pixels. A coarse pass searches widely on 32 px blocks; the
    // fine pass refines 16 px blocks from the coarse neighbours. u = (width, height, 0, 0).
    motion: `@group(0) @binding(0) var a:texture_2d<f32>;@group(0) @binding(1) var b:texture_2d<f32>;@group(0) @binding(2) var samp:sampler;
@group(0) @binding(3) var coarseIn:texture_2d<f32>;@group(0) @binding(4) var outField:texture_storage_2d<rgba16float,write>;@group(0) @binding(5) var<uniform> u:vec4f;
fn luma(t:texture_2d<f32>,p:vec2f)->f32{return dot(textureSampleLevel(t,samp,p/u.xy,0.).rgb,vec3f(.299,.587,.114));}
fn cost(center:vec2f,size:f32,d:vec2f)->f32{var s=0.;let step=size/6.;
  for(var y=0;y<6;y++){for(var x=0;x<6;x++){let o=center+(vec2f(f32(x),f32(y))-2.5)*step;s+=abs(luma(b,o)-luma(a,o+d));}}
  return s/36.+length(d)*.0004;}
@compute @workgroup_size(8,8) fn coarse(@builtin(global_invocation_id) id:vec3u){
  let dims=textureDimensions(outField);if(id.x>=dims.x||id.y>=dims.y){return;}
  let center=(vec2f(id.xy)+.5)*32.;var best=vec2f(0.);var bestCost=cost(center,32.,best);
  for(var y=-8;y<=8;y++){for(var x=-8;x<=8;x++){let d=vec2f(f32(x),f32(y))*8.;let c=cost(center,32.,d);if(c<bestCost){bestCost=c;best=d;}}}
  let still=cost(center,32.,vec2f(0.));if(bestCost>still-.004){best=vec2f(0.);bestCost=still;}
  textureStore(outField,id.xy,vec4f(best,bestCost,1.));}
@compute @workgroup_size(8,8) fn fine(@builtin(global_invocation_id) id:vec3u){
  let dims=textureDimensions(outField);if(id.x>=dims.x||id.y>=dims.y){return;}
  let center=(vec2f(id.xy)+.5)*16.;let cdims=vec2i(textureDimensions(coarseIn));let cid=vec2i(id.xy/2u);
  var mean=vec2f(0.);for(var y=-1;y<=1;y++){for(var x=-1;x<=1;x++){mean+=textureLoad(coarseIn,clamp(cid+vec2i(x,y),vec2i(0),cdims-1),0).xy;}}mean/=9.;
  var best=vec2f(0.);var bestCost=cost(center,16.,best)+length(mean)*.004;
  for(var y=-1;y<=1;y++){for(var x=-1;x<=1;x++){let q=clamp(cid+vec2i(x,y),vec2i(0),cdims-1);let d=textureLoad(coarseIn,q,0).xy;let c=cost(center,16.,d)+length(d-mean)*.004;if(c<bestCost){bestCost=c;best=d;}}}
  for(var r=0;r<2;r++){let stepSize=select(1.,4.,r==0);let around=best;
    for(var y=-2;y<=2;y++){for(var x=-2;x<=2;x++){let d=around+vec2f(f32(x),f32(y))*stepSize;let c=cost(center,16.,d)+length(d-mean)*.004;if(c<bestCost){bestCost=c;best=d;}}}}
  let still=cost(center,16.,vec2f(0.));if(bestCost>still-.003){best=vec2f(0.);bestCost=still;}
  textureStore(outField,id.xy,vec4f(best,bestCost,1.));}`,

    // Frame generation: both frames move along the motion to the shown moment and are
    // blended; where the match is poor (occlusion, scene change) the nearer real frame is
    // shown instead of a guess. u = (width, height, phase, use motion field).
    // Frame generation: both frames move along the motion to the shown moment and are
    // blended; where the match is poor the nearer real frame is used. After that an optional
    // HDR look: a gentle S-curve, extra saturation and a highlight lift.
    // u = (width, height, phase, use motion field); hdr = (enabled, saturation, lift, 0).
    present: `@group(0) @binding(0) var ua:texture_2d<f32>;@group(0) @binding(1) var ub:texture_2d<f32>;@group(0) @binding(2) var field:texture_2d<f32>;
@group(0) @binding(3) var samp:sampler;@group(0) @binding(4) var<uniform> u:vec4f;@group(0) @binding(5) var<uniform> hdr:vec4f;
@group(0) @binding(6) var<uniform> clip:vec4f;
@group(0) @binding(7) var<uniform> corners:vec4f;
fn hdrLook(c:vec3f)->vec3f{
  let s=mix(c,c*c*(3.-2.*c),.6);
  let ls=dot(s,vec3f(.2126,.7152,.0722));
  var o=mix(vec3f(ls),s,hdr.y);
  o=o+vec3f(hdr.z*smoothstep(.5,1.,ls))*(1.-o);
  return clamp(o,vec3f(0.),vec3f(1.));}
@fragment fn fs(@builtin(position) pos:vec4f,@location(0) uv:vec2f)->@location(0) vec4f{
  let t=u.z;let b=textureSampleLevel(ub,samp,uv,0.);
  var col=b.rgb;
  if(u.w>=.5&&t<.999){
    let a=textureSampleLevel(ua,samp,uv,0.);
    if(t<=.001){col=a.rgb;}
    else{
      let m=textureSampleLevel(field,samp,uv,0.);let d=m.xy/u.xy;
      let wa=textureSampleLevel(ua,samp,uv+t*d,0.).rgb;let wb=textureSampleLevel(ub,samp,uv-(1.-t)*d,0.).rgb;
      let warped=mix(wa,wb,t);let nearest=select(b.rgb,a.rgb,t<.5);
      let trust=(1.-smoothstep(.03,.09,m.z))*(1.-smoothstep(.05,.16,length(wa-wb)));
      col=mix(nearest,warped,trust);
    }
  }
  if(hdr.x>.5){col=hdrLook(col);}
  let half=clip.xy*.5;let dx=min(pos.x,clip.x-pos.x);let dy=min(pos.y,clip.y-pos.y);
  var r=corners.x;
  if(pos.x>=half.x){r=corners.y;}
  if(pos.y>=half.y){if(pos.x<half.x){r=corners.w;}else{r=corners.z;}}
  var cov=1.;
  if(dx<r&&dy<r){cov=clamp(r-length(vec2f(r-dx,r-dy))+.5,0.,1.);}
  return vec4f(col*cov,cov);}`
  };

  // Wait for the first second of playback, and for an idle moment once the video is already
  // running: the device request and shader compilation never compete with the start of play.
  var SETTLE_MS = 1000, IDLE_MS = 1000;
  // Super resolution output is capped near 4 megapixels; 1080p and larger files are left alone.
  var MAX_PIXELS = 4.2e6;

  function median(list) {
    if (!list || !list.length) return 0;
    var sorted = list.slice().sort(function (x, y) { return x - y; });
    return sorted[sorted.length >> 1];
  }

  // The steady spacing in a list of intervals: the mean of all of them that lie within a fifth
  // of the recent median, so a missed refresh or a dropped frame does not count.
  function steady(list) {
    if (!list || !list.length) return 0;
    var mid = median(list.slice(-15));
    if (!mid) return 0;
    var sum = 0, count = 0;
    for (var i = 0; i < list.length; i++) {
      if (Math.abs(list[i] - mid) <= mid * 0.2) { sum += list[i]; count++; }
    }
    return count ? sum / count : 0;
  }

  function Enhancer(video, opts) {
    this.video = video;
    this.opts = opts;
    this.sr = opts.sr === 'performance' || opts.sr === 'quality';
    // The Anime4K bundle is an inline script loaded before this file; without it the general
    // shader stays in use so the feature still works.
    this.anime = !!(this.sr && opts.model === 'anime' && window['anime4k-webgpu'] && window['anime4k-webgpu'].CNNx2VL);
    this.fi = !!opts.fi;
    this.hdr = !!opts.hdr;
    this.stopped = false;
    this.shown = false;
    this.slots = [];
    this.current = -1;
    this.history = 0;
    this.builds = 0;
    this.confirmed = -1;
    this.presented = -1;
    this.frames = 0;
    this.sourceFrames = 0;

    this.parent = video.parentElement;
    if (!this.parent) throw new Error('视频元素没有容器');
    this.canvas = document.createElement('canvas');
    this.canvas.className = 'enhance-canvas';
    this.canvas.setAttribute('aria-hidden', 'true');
    this.canvas.style.visibility = 'hidden';
    this.parent.appendChild(this.canvas);
    this.syncBox();
    this.syncBound = this.syncBox.bind(this);
    try {
      this.resizeObserver = new ResizeObserver(this.syncBound);
      this.resizeObserver.observe(video);
      this.resizeObserver.observe(this.parent);
    } catch (e) { /* no ResizeObserver: the window listener still follows size changes */ }
    window.addEventListener('resize', this.syncBound);

    this.onFrame = this.onFrame.bind(this);
    this.onDisplay = this.onDisplay.bind(this);
    this.resync = this.resync.bind(this);
    this.onReset = function () { if (!this.stopped) restartActive(); }.bind(this);
    // Pausing between generated frames would leave an in-between picture on screen; show the
    // real frame instead.
    this.onPause = function () {
      if (this.stopped) return;
      if (this.interpolating && this.current >= 0) {
        try { this.present(1); } catch (e) { this.fail(e && e.message ? e.message : String(e)); return; }
      }
      this.resync();
    }.bind(this);

    video.addEventListener('emptied', this.onReset);
    video.addEventListener('pause', this.onPause);
    // Pausing, a stall and a new speed move the player's clock against the display's: the
    // mapping starts afresh on each, and again on play.
    var types = ['play', 'playing', 'ratechange'];
    for (var i = 0; i < types.length; i++) video.addEventListener(types[i], this.resync);

    this.begin = function () {
      if (this.started || this.stopped) return;
      this.started = true;
      this.start().catch(function (e) { this.fail(e && e.message ? e.message : String(e)); }.bind(this));
    }.bind(this);

    var self = this;
    var settle = function (delay) {
      self.settleTimer = setTimeout(function () {
        self.settleTimer = 0;
        if (self.stopped) return;
        if (typeof requestIdleCallback === 'function') self.idleHandle = requestIdleCallback(self.begin, { timeout: IDLE_MS });
        else self.begin();
      }, delay);
    };
    if (video.readyState >= 2) settle(video.currentTime < 1 ? SETTLE_MS : 0);
    else this.frameHandle = video.requestVideoFrameCallback(function () {
      self.frameHandle = null;
      if (!self.stopped) settle(SETTLE_MS);
    });
  }

  Enhancer.prototype.syncBox = function () {
    var v = this.video, p = this.parent;
    if (!v || !p) return;
    var b = v.getBoundingClientRect(), r = p.getBoundingClientRect();
    if (b.width < 1 || b.height < 1) return;
    var x = b.left - r.left, y = b.top - r.top, w = b.width, h = b.height;
    // The canvas replaces the picture the <video> would draw, not its whole element box.
    // With object-fit: contain (the default) the picture keeps its own aspect ratio and is
    // centred inside the box; with fill (the 视频比例 override) it stretches to the box.
    var fit = window.getComputedStyle ? window.getComputedStyle(v).objectFit : 'contain';
    var vw = v.videoWidth, vh = v.videoHeight;
    if (vw > 0 && vh > 0 && fit !== 'fill') {
      var k = fit === 'cover' ? Math.max(w / vw, h / vh) : Math.min(w / vw, h / vh);
      var pw = vw * k, ph = vh * k;
      x += (w - pw) / 2;
      y += (h - ph) / 2;
      w = pw;
      h = ph;
    }
    var s = this.canvas.style;
    s.left = x + 'px';
    s.top = y + 'px';
    s.width = w + 'px';
    s.height = h + 'px';
    // Only corners which reach the player frame follow its radius. A letterboxed / pinned
    // picture keeps square corners in the middle of the frame.
    var cs = window.getComputedStyle(p);
    var near = 2;
    var touch = [
      x <= near && y <= near,
      x + w >= r.width - near && y <= near,
      x + w >= r.width - near && y + h >= r.height - near,
      x <= near && y + h >= r.height - near
    ];
    var names = ['borderTopLeftRadius', 'borderTopRightRadius', 'borderBottomRightRadius', 'borderBottomLeftRadius'];
    var scale = this.canvas.width / w;
    this.cornerPx = names.map(function (name, i) {
      return touch[i] ? (parseFloat(cs[name]) || 0) * scale : 0;
    });
  };

  Enhancer.prototype.start = async function () {
    if (this.stopped) return;
    var adapter = await navigator.gpu.requestAdapter({ powerPreference: 'high-performance' });
    if (!adapter) throw new Error('找不到 WebGPU 显卡');
    if (this.stopped) return;
    var d = this.device = await adapter.requestDevice();
    if (this.stopped) { d.destroy(); return; }
    d.addEventListener && d.addEventListener('uncapturederror', function (e) {
      e.preventDefault && e.preventDefault();
      if (!this.stopped) this.fail(e.error && e.error.message ? e.error.message : String(e.error));
    }.bind(this));
    d.lost && d.lost.then(function (info) {
      if (!this.stopped) this.fail('显卡已重置：' + ((info && (info.message || info.reason)) || ''));
    }.bind(this));
    this.scopes = typeof d.pushErrorScope === 'function' && typeof d.popErrorScope === 'function';
    this.context = this.canvas.getContext('webgpu');
    if (!this.context) throw new Error('WebGPU 画布不可用');
    this.format = navigator.gpu.getPreferredCanvasFormat();
    // The canvas sits above rounded player chrome. Keep its corners transparent so the page
    // behind the WebView shows through instead of an opaque rectangular compositor layer.
    this.context.configure({ device: d, format: this.format, alphaMode: 'premultiplied' });
    this.sampler = d.createSampler({ magFilter: 'linear', minFilter: 'linear', addressModeU: 'clamp-to-edge', addressModeV: 'clamp-to-edge' });
    this.uniform = d.createBuffer({ size: 16, usage: BU.UNIFORM | BU.COPY_DST });
    this.presentUniform = d.createBuffer({ size: 16, usage: BU.UNIFORM | BU.COPY_DST });
    this.hdrUniform = d.createBuffer({ size: 16, usage: BU.UNIFORM | BU.COPY_DST });
    this.clipUniform = d.createBuffer({ size: 16, usage: BU.UNIFORM | BU.COPY_DST });
    this.cornerUniform = d.createBuffer({ size: 16, usage: BU.UNIFORM | BU.COPY_DST });
    d.queue.writeBuffer(this.hdrUniform, 0, new Float32Array([this.hdr ? 1 : 0, 1.22, 0.10, 0]));

    var render = function (code, format) {
      var module = d.createShaderModule({ code: SHADERS.vertex + code });
      var descriptor = {
        layout: 'auto',
        vertex: { module: module, entryPoint: 'vs' },
        fragment: { module: module, entryPoint: 'fs', targets: [{ format: format }] },
        primitive: { topology: 'triangle-list' }
      };
      return typeof d.createRenderPipelineAsync === 'function' ? d.createRenderPipelineAsync(descriptor) : d.createRenderPipeline(descriptor);
    };
    var motion = this.fi ? d.createShaderModule({ code: SHADERS.motion }) : null;
    var compute = function (entryPoint) {
      var descriptor = { layout: 'auto', compute: { module: motion, entryPoint: entryPoint } };
      return typeof d.createComputePipelineAsync === 'function' ? d.createComputePipelineAsync(descriptor) : d.createComputePipeline(descriptor);
    };
    var built = await Promise.all([
      render(SHADERS.present, this.format),
      this.sr && !this.anime ? render(SHADERS.general, 'rgba16float') : null,
      this.fi ? compute('coarse') : null,
      this.fi ? compute('fine') : null
    ]);
    this.presentPipeline = built[0];
    this.generalPipeline = built[1];
    this.coarsePipeline = built[2];
    this.finePipeline = built[3];
    if (this.stopped) return;
    this.frameHandle = this.video.requestVideoFrameCallback(this.onFrame);
    if (this.fi) this.raf = requestAnimationFrame(this.onDisplay);
  };

  // Source size and output size; output follows what the player actually shows, capped near
  // 4 megapixels.
  Enhancer.prototype.plan = function () {
    var w = this.video.videoWidth, h = this.video.videoHeight;
    if (!w || !h) return null;
    var factor = 1;
    if (this.sr) {
      if (w * h > 1920 * 1080) return { w: w, h: h, inW: w, inH: h, outW: w, outH: h, upscale: false, key: w + 'x' + h + '@native' };
      var box = this.video.getBoundingClientRect(), dpr = Math.min(window.devicePixelRatio || 1, 2);
      // "contain" letterboxes a picture whose ratio differs from the element box (e.g. a
      // 4:3 or portrait video in the 16:9 player): the displayed picture uses the smaller
      // of the two fits, not the element box's larger side.
      var fit = window.getComputedStyle ? window.getComputedStyle(this.video).objectFit : 'contain';
      var shown = fit === 'fill'
        ? Math.max(box.width * dpr / w, box.height * dpr / h)
        : Math.min(box.width * dpr / w, box.height * dpr / h);
      var scale = Math.max(1, Math.min(3, Number(this.opts.scale) || 2));
      factor = Math.min(scale, Math.max(1, shown), Math.sqrt(MAX_PIXELS / (w * h)));
      if (this.anime) {
        // Anime4K's networks upscale 2x. In quality mode a low-resolution picture (540P and
        // below) uses ModeA instead, which can enlarge toward the displayed size (up to 4x).
        factor = this.opts.sr === 'quality' && w * h <= 960 * 540
          ? Math.max(1.25, Math.min(4, Math.max(1, shown), Math.sqrt(MAX_PIXELS / (w * h))))
          : 2;
      }
      if (factor < 1.05) factor = 1;
    }
    var upscale = this.sr && factor > 1;
    var restore = !!(this.anime && this.sr && this.opts.sr === 'quality' && w * h <= 960 * 540);
    return {
      w: w, h: h, inW: w, inH: h,
      outW: Math.round(w * factor), outH: Math.round(h * factor),
      upscale: upscale, restore: restore,
      key: w + 'x' + h + '@' + factor.toFixed(2) + (restore ? 'r' : '')
    };
  };

  Enhancer.prototype.build = function (plan) {
    this.releaseSlots();
    this.builds++;
    var d = this.device, w = plan.w, h = plan.h, self = this;
    this.plan_ = plan;
    var srcUsage = TU.TEXTURE_BINDING | TU.COPY_DST | TU.COPY_SRC | TU.RENDER_ATTACHMENT;
    var lib = this.anime ? window['anime4k-webgpu'] : null;
    for (var i = 0; i < 3; i++) {
      var src = d.createTexture({ size: [w, h], format: 'rgba16float', usage: srcUsage });
      var up = src;
      var anime = null;
      if (plan.upscale) {
        if (lib) {
          if (plan.restore && lib.ModeA) {
            anime = new lib.ModeA({
              device: d, inputTexture: src,
              nativeDimensions: { width: w, height: h },
              targetDimensions: { width: plan.outW, height: plan.outH }
            });
          } else {
            var Network = this.opts.sr === 'quality' ? lib.CNNx2VL : lib.CNNx2M;
            anime = new Network({ device: d, inputTexture: src });
          }
          up = anime.getOutputTexture();
        } else {
          up = d.createTexture({ size: [plan.outW, plan.outH], format: 'rgba16float', usage: TU.TEXTURE_BINDING | TU.RENDER_ATTACHMENT });
        }
      }
      this.slots.push({ src: src, up: up, anime: anime, time: 0, media: 0 });
    }
    if (plan.upscale && !this.anime) {
      d.queue.writeBuffer(this.uniform, 0, new Float32Array([plan.inW, plan.inH, this.opts.sr === 'quality' ? 1 : 0.7, 0]));
      for (var j = 0; j < this.slots.length; j++) {
        this.slots[j].general = d.createBindGroup({
          layout: this.generalPipeline.getBindGroupLayout(0),
          entries: [
            { binding: 0, resource: this.slots[j].src.createView() },
            { binding: 1, resource: this.sampler },
            { binding: 2, resource: { buffer: this.uniform } }
          ]
        });
      }
    }
    var fieldUsage = TU.TEXTURE_BINDING | TU.STORAGE_BINDING;
    this.fields = [0, 1, 2].map(function () {
      return d.createTexture({ size: [Math.ceil(w / 16), Math.ceil(h / 16)], format: 'rgba16float', usage: fieldUsage });
    });
    this.field = this.fields[0];
    if (this.fi && this.coarsePipeline) {
      this.coarse = d.createTexture({ size: [Math.ceil(w / 32), Math.ceil(h / 32)], format: 'rgba16float', usage: fieldUsage });
      this.motionUniform = this.motionUniform || d.createBuffer({ size: 16, usage: BU.UNIFORM | BU.COPY_DST });
      d.queue.writeBuffer(this.motionUniform, 0, new Float32Array([w, h, 0, 0]));
      this.motionGroups = [0, 1, 2].map(function (k) {
        var b = self.slots[k].src.createView(), a = self.slots[(k + 2) % 3].src.createView();
        var entries = function (pipeline, coarseIn, out) {
          var list = [
            { binding: 0, resource: a },
            { binding: 1, resource: b },
            { binding: 2, resource: self.sampler }
          ];
          if (coarseIn) list.push({ binding: 3, resource: coarseIn.createView() });
          list.push({ binding: 4, resource: out.createView() }, { binding: 5, resource: { buffer: self.motionUniform } });
          return d.createBindGroup({ layout: pipeline.getBindGroupLayout(0), entries: list });
        };
        return {
          coarse: entries(self.coarsePipeline, null, self.coarse),
          fine: entries(self.finePipeline, self.coarse, self.fields[k])
        };
      });
    }
    this.presentGroups = [0, 1, 2].map(function (k) {
      return d.createBindGroup({
        layout: self.presentPipeline.getBindGroupLayout(0),
        entries: [
          { binding: 0, resource: self.slots[(k + 2) % 3].up.createView() },
          { binding: 1, resource: self.slots[k].up.createView() },
          { binding: 2, resource: self.fields[k].createView() },
          { binding: 3, resource: self.sampler },
          { binding: 4, resource: { buffer: self.presentUniform } },
          { binding: 5, resource: { buffer: self.hdrUniform } },
          { binding: 6, resource: { buffer: self.clipUniform } },
          { binding: 7, resource: { buffer: self.cornerUniform } }
        ]
      });
    });
    var real = this.slots[0].up;
    this.canvas.width = real.width || plan.outW;
    this.canvas.height = real.height || plan.outH;
    this.current = -1;
    this.history = 0;
    this.syncBox();
  };

  Enhancer.prototype.releaseSlots = function () {
    for (var i = 0; i < this.slots.length; i++) {
      var slot = this.slots[i];
      if (slot.anime) releaseAnime(slot.anime, slot.src);
      else if (slot.up !== slot.src) slot.up.destroy();
      slot.src.destroy();
    }
    this.slots = [];
    if (this.coarse) this.coarse.destroy();
    if (this.fields) for (var j = 0; j < this.fields.length; j++) this.fields[j].destroy();
    this.coarse = this.field = this.fields = null;
  };

  Enhancer.prototype.maxGap = function (now) {
    return now - (this.lastRepeat == null ? -1e9 : this.lastRepeat) < 1500 ? 0.18 : 0.12;
  };

  Enhancer.prototype.resync = function () {
    this.history = 0;
    this.anchor = null;
    this.clockOffset = null;
    this.rawTimes = [];
  };

  Enhancer.prototype.onFrame = function (now, meta) {
    if (this.stopped) return;
    try {
      this.frameHandle = this.video.requestVideoFrameCallback(this.onFrame);
      if (!this.video.isConnected) { this.stop(); return; }
      var plan = this.plan();
      // Nothing to enhance (no picture, or neither upscaling nor frame generation needed):
      // the native video shows.
      if (!plan || (!this.fi && !plan.upscale && !this.hdr)) { this.conceal(); return; }
      var d = this.device;
      var rebuilt = !this.plan_ || plan.key !== this.plan_.key;
      // New textures, and the first frame drawn with them, can fail on the GPU after the
      // calls have returned. Their errors are captured for this frame and the canvas covers
      // the video only after a clean result.
      var check = this.scopes && !this.revealing && (rebuilt || this.confirmed !== this.builds);
      if (check) { d.pushErrorScope('out-of-memory'); d.pushErrorScope('validation'); }
      try {
        if (rebuilt) {
          if (this.plan_ && (this.plan_.w !== plan.w || this.plan_.h !== plan.h)) this.conceal();
          this.build(plan);
        }
        var next = this.current < 0 ? 0 : (this.current + 1) % 3;
        var slot = this.slots[next];
        var raw = meta && meta.mediaTime != null ? meta.mediaTime : this.video.currentTime;
        var shown = meta && meta.expectedDisplayTime != null ? meta.expectedDisplayTime : now;
        var previous = this.current < 0 ? null : this.slots[this.current];
        var rawGap = previous ? raw - (previous.raw != null ? previous.raw : previous.media) : 0;
        var maxGap = this.maxGap(now);
        // After repeated frames are skipped, real frames arrive on screen refresh boundaries,
        // which is uneven (24 fps in a 60 fps file is 50/33 ms). Spread them by the spacing of
        // the recent frames so generated frames advance evenly.
        var media = raw;
        if (!previous || rawGap <= 0 || rawGap > 0.25 || this.video.seeking) this.rawTimes = [];
        else {
          var list = this.rawTimes || (this.rawTimes = []);
          if (now - (this.lastRepeat == null ? -1e9 : this.lastRepeat) < 1500 && list.length >= 5) {
            var cadence = (list[list.length - 1] - list[0]) / (list.length - 1);
            var predicted = previous.media + cadence;
            if (cadence > 0.004 && cadence < maxGap && Math.abs(raw - predicted) < cadence * 0.6)
              media = predicted + (raw - predicted) * 0.15;
          }
        }
        (this.rawTimes || (this.rawTimes = [])).push(raw);
        if (this.rawTimes.length > 13) this.rawTimes.shift();
        // Seeking, a stall or a backwards jump starts a fresh pair instead of generating
        // frames across the gap.
        var gap = previous ? media - previous.media : 0;
        if (!previous || gap <= 0 || gap > 0.25 || this.video.seeking) { this.history = 0; this.anchor = null; }
        else if (gap < maxGap) {
          (this.sourceGaps || (this.sourceGaps = [])).push(gap);
          if (this.sourceGaps.length > 30) this.sourceGaps.shift();
        }
        // While a quality switch is settling the reported size and this frame can disagree:
        // skip that frame instead of tearing the enhancer down.
        if (meta && meta.width && meta.height && (meta.width < plan.w || meta.height < plan.h)) return;
        d.queue.copyExternalImageToTexture({ source: this.video }, { texture: slot.src }, [plan.w, plan.h]);
        var encoder = d.createCommandEncoder();
        if (plan.upscale) {
          if (slot.anime) {
            // Anime4K records its whole CNN chain into the same command encoder and leaves the
            // result in the texture returned by getOutputTexture().
            slot.anime.pass(encoder);
          } else {
            var upPass = encoder.beginRenderPass({
              colorAttachments: [{ view: slot.up.createView(), loadOp: 'clear', storeOp: 'store', clearValue: { r: 0, g: 0, b: 0, a: 1 } }]
            });
            upPass.setPipeline(this.generalPipeline);
            upPass.setBindGroup(0, slot.general);
            upPass.draw(3);
            upPass.end();
          }
        }
        // Frames are generated only when the screen shows more outputs than the source has
        // frames: a 120 cap on a 60 Hz display shows 60 fps content as it is.
        var interpolate = this.fi && !!this.coarsePipeline && this.history > 0 && gap > 0 && gap < maxGap
          && gap * 1000 / this.outputInterval() > (this.video.playbackRate || 1) * 1.1;
        if (interpolate) {
          var groups = this.motionGroups[next];
          var c = encoder.beginComputePass();
          c.setPipeline(this.coarsePipeline);
          c.setBindGroup(0, groups.coarse);
          c.dispatchWorkgroups(Math.ceil(this.coarse.width / 8), Math.ceil(this.coarse.height / 8));
          c.setPipeline(this.finePipeline);
          c.setBindGroup(0, groups.fine);
          c.dispatchWorkgroups(Math.ceil(this.field.width / 8), Math.ceil(this.field.height / 8));
          c.end();
        }
        d.queue.submit([encoder.finish()]);
        // Display times are snapped to the screen refresh; media times are exact. Map one to
        // the other with a slowly corrected offset so generated frames advance evenly.
        var offset = media - shown * (this.video.playbackRate || 1) / 1000;
        this.clockOffset = this.history === 0 || this.clockOffset == null ? offset : this.clockOffset + (offset - this.clockOffset) * 0.08;
        slot.time = shown;
        slot.media = media;
        slot.raw = raw;
        this.current = next;
        this.history = Math.min(3, this.history + 1);
        this.sourceFrames++;
        this.interpolating = interpolate;
        // Without frame generation each source frame is shown as it arrives.
        this.present(1);
      } finally { if (check) this.confirm(); }
    } catch (e) { this.fail(e && e.message ? e.message : String(e)); }
  };

  Enhancer.prototype.onDisplay = function (now) {
    if (this.stopped) return;
    this.raf = requestAnimationFrame(this.onDisplay);
    // The display's refresh interval comes from the spacing of recent callbacks (two seconds
    // at 60 Hz), measured whether or not frames are generated.
    var since = now - this.lastDisplay;
    this.lastDisplay = now;
    if (since > 1 && since < 100) {
      (this.refreshes || (this.refreshes = [])).push(since);
      if (this.refreshes.length > 120) this.refreshes.shift();
    }
    if (!this.interpolating || this.current < 0 || this.video.paused || document.hidden) return;
    try {
      var refresh = steady(this.refreshes), interval = this.outputInterval(refresh);
      if (now - (this.lastPresent || 0) < (refresh ? interval - refresh / 2 : interval * 0.8)) return;
      this.lastPresent = now;
      if (this.history < 2) { this.present(1, this.current); return; }
      var newest = this.current, b = this.slots[newest], a = this.slots[(newest + 2) % 3], dur = b.media - a.media;
      if (!(dur > 0.002 && dur < this.maxGap(now))) { this.present(1, newest); return; }
      var rate = this.video.playbackRate || 1;
      var target = now * rate / 1000 + (this.clockOffset || 0) - 1.5 * dur;
      var pair = newest;
      if (target < a.media && this.history >= 3) pair = (newest + 2) % 3;
      var nb = this.slots[pair], na = this.slots[(pair + 2) % 3], span = Math.max(0.001, nb.media - na.media);
      this.present(this.phaseAt((target - na.media) / span, span, interval * rate / 1000), pair);
    } catch (e) { this.fail(e && e.message ? e.message : String(e)); }
  };

  // Time between drawn outputs: the measured refresh times the whole number of refreshes the
  // cap allows. At least one; the cap may be passed by up to half (120 on 144 Hz draws every
  // refresh). Until the display has been measured, use the cap itself.
  Enhancer.prototype.outputInterval = function (refresh) {
    if (refresh === undefined) refresh = steady(this.refreshes);
    var cap = 1000 / (Number(this.opts.fps) || 120);
    if (!refresh) return cap;
    return refresh * Math.max(1, Math.ceil(cap / refresh / 1.5 - 0.01));
  };

  // The phase to draw between two real frames, given the unclamped time phase `raw`, the
  // pair's media span and the media time one output covers (`step`). Whole-number cadences are
  // held on a lattice so real frames show unmodified and the in-between outputs stay evenly
  // spaced; other ratios keep the exact time phase.
  Enhancer.prototype.phaseAt = function (raw, span, step) {
    var frame = steady(this.sourceGaps) || span, ratio = frame / step;
    var per = 0;
    var factors = [1, 2];
    for (var i = 0; i < factors.length; i++) {
      var p = Math.round(ratio * factors[i]);
      if (p >= 2 && Math.abs(ratio * factors[i] / p - 1) <= 0.007) { per = p; break; }
    }
    if (per !== this.lattice) { this.lattice = per; this.anchor = null; }
    if (!per) {
      var phase = Math.max(0, Math.min(1, raw)), real = Math.round(phase);
      return Math.abs(phase - real) < 0.1 * step / span ? real : phase;
    }
    var units = per * Math.max(1, Math.round(span / frame)), at = raw * units;
    var anchor = this.anchor == null ? 0 : this.anchor;
    var whole = Math.round(at + anchor);
    if (this.anchor == null || Math.abs(at + this.anchor - whole) > 0.25) {
      this.anchor = Math.round(at) - at;
      whole = Math.round(at);
    }
    return Math.max(0, Math.min(1, whole / units));
  };

  Enhancer.prototype.present = function (phase, pair) {
    if (pair === undefined) pair = this.current;
    var d = this.device, plan = this.plan_;
    if (!plan || this.current < 0) return;
    d.queue.writeBuffer(this.presentUniform, 0, new Float32Array([plan.w, plan.h, phase, this.fi && this.history > 1 ? 1 : 0]));
    d.queue.writeBuffer(this.clipUniform, 0, new Float32Array([this.canvas.width, this.canvas.height, 0, 0]));
    d.queue.writeBuffer(this.cornerUniform, 0, new Float32Array(this.cornerPx || [0, 0, 0, 0]));
    var encoder = d.createCommandEncoder();
    var pass = encoder.beginRenderPass({
      colorAttachments: [{ view: this.context.getCurrentTexture().createView(), loadOp: 'clear', storeOp: 'store', clearValue: { r: 0, g: 0, b: 0, a: 1 } }]
    });
    pass.setPipeline(this.presentPipeline);
    pass.setBindGroup(0, this.presentGroups[pair]);
    pass.draw(3);
    pass.end();
    d.queue.submit([encoder.finish()]);
    this.frames++;
    this.presented = this.builds;
    // The canvas covers the video in the same task as a draw with a confirmed texture set, so
    // it never shows an empty canvas; until then the native video stays on screen.
    if (!this.shown) {
      if (!this.scopes || this.confirmed === this.builds) this.reveal();
    } else if (this.video.style.opacity !== '0') {
      this.video.style.opacity = '0';
    }
  };

  // Pops the two scopes pushed for one source frame: an error ends enhancement; a clean
  // result lets the next draw cover the video.
  Enhancer.prototype.confirm = function () {
    var d = this.device, build = this.builds;
    this.revealing = true;
    Promise.all([d.popErrorScope(), d.popErrorScope()]).then(function (results) {
      this.revealing = false;
      if (this.stopped) return;
      var error = results[0] || results[1];
      if (error) { this.fail(error.message || String(error)); return; }
      this.confirmed = build;
      if (!this.shown && this.presented === build && (this.video.paused || !this.interpolating)) {
        try { this.present(1); } catch (e) { this.fail(e && e.message ? e.message : String(e)); }
      }
    }.bind(this), function (error) {
      this.revealing = false;
      if (!this.stopped) this.fail(error && error.message ? error.message : String(error));
    }.bind(this));
  };

  Enhancer.prototype.reveal = function () {
    if (this.stopped || this.shown) return;
    this.shown = true;
    this.canvas.style.visibility = 'visible';
    this.video.style.opacity = '0';
  };

  // The canvas steps aside and the native video shows: nothing needs enhancing, or a new
  // source size is being built.
  Enhancer.prototype.conceal = function () {
    if (!this.shown) return;
    this.shown = false;
    this.canvas.style.visibility = 'hidden';
    this.video.style.opacity = '';
  };

  Enhancer.prototype.fail = function (message) {
    if (this.stopped) return;
    if (window.console && console.warn) console.warn('[enhance] 画面增强已关闭：' + message);
    this.stop();
  };

  Enhancer.prototype.stop = function () {
    if (this.stopped) return;
    this.stopped = true;
    this.shown = false;
    this.canvas.remove();
    this.video.style.opacity = '';
    this.video.removeEventListener('emptied', this.onReset);
    this.video.removeEventListener('pause', this.onPause);
    var types = ['play', 'playing', 'ratechange'];
    for (var i = 0; i < types.length; i++) this.video.removeEventListener(types[i], this.resync);
    clearTimeout(this.settleTimer);
    if (this.idleHandle && typeof cancelIdleCallback === 'function') cancelIdleCallback(this.idleHandle);
    if (this.resizeObserver) this.resizeObserver.disconnect();
    window.removeEventListener('resize', this.syncBound);
    try {
      cancelAnimationFrame(this.raf);
      if (this.frameHandle != null && this.video.cancelVideoFrameCallback) this.video.cancelVideoFrameCallback(this.frameHandle);
      this.releaseSlots();
      if (this.context) this.context.unconfigure();
      if (this.device) this.device.destroy();
    } catch (e) { /* the device may already be gone */ }
  };

  /* ---- module entry points ------------------------------------------------------------- */

  // Anime4K objects own a chain of intermediate textures. Destroy every texture reachable from
  // the object (but not the slot's source texture, nor anything on the GPU device).
  function releaseAnime(obj, keep) {
    if (!obj || typeof obj !== 'object') return;
    var seen = [];
    var visit = function (o) {
      if (!o || typeof o !== 'object' || seen.indexOf(o) >= 0) return;
      seen.push(o);
      if (typeof o.destroy === 'function' && typeof o.createView === 'function') {
        if (o !== keep) o.destroy();
        return;
      }
      if (Array.isArray(o)) { for (var i = 0; i < o.length; i++) visit(o[i]); return; }
      var keys = Object.keys(o);
      for (var k = 0; k < keys.length; k++) if (keys[k] !== 'device') visit(o[keys[k]]);
    };
    visit(obj);
  }

  var active = null, activeKey = '', last = null;


  function apply(video, settings, isLive, animeHint) {
    if (!video || !settings) return;
    last = { video: video, settings: settings, isLive: !!isLive, anime: !!animeHint };
    var sr = isLive ? 'off' : (settings.superResolution === 'performance' || settings.superResolution === 'quality' ? settings.superResolution : 'off');
    var fi = isLive ? 'off' : (settings.frameInterpolation === 'flow' ? 'flow' : 'off');
    // "auto" asks the native side whether this video is animation (zone / tags, see
    // Core/AnimeClassifier.cs) and otherwise behaves like Bili-Space's automatic choice.
    var model = settings.superResolutionModel === 'anime' ? 'anime'
      : settings.superResolutionModel === 'general' ? 'general'
      : (animeHint ? 'anime' : 'general');
    var scale = Number(settings.superResolutionScale) || 2;
    var fps = Number(settings.frameInterpolationFps) || 120;
    var hdr = !isLive && settings.hdr === true;
    var key = sr + '|' + model + '|' + scale + '|' + fi + '|' + fps + '|' + (hdr ? 'hdr' : '');
    if (key === activeKey && (active ? !active.stopped : (sr === 'off' && fi === 'off' && !hdr))) return;
    activeKey = key;
    if (active) { active.stop(); active = null; }
    if (sr === 'off' && fi === 'off' && !hdr) return;
    if (!navigator.gpu || !video.requestVideoFrameCallback) return;
    try {
      active = new Enhancer(video, { sr: sr, scale: scale, model: model, fi: fi === 'flow', fps: fps, hdr: hdr });
    } catch (e) {
      active = null;
      if (window.console && console.warn) console.warn('[enhance]', e);
    }
  }

  // Called when the <video> is handed a new source (the element is reused): rebuild the
  // enhancer so the new dimensions and textures are picked up.
  function restartActive() {
    activeKey = '';
    if (active) { active.stop(); active = null; }
    // Read `last` when the timer fires: the player updates the settings and isLive flag while
    // loading the new source, so the captured values would be one load behind.
    setTimeout(function () { if (last) apply(last.video, last.settings, last.isLive, last.anime); }, 0);
  }

  function stop() {
    activeKey = '';
    if (active) { active.stop(); active = null; }
  }

  // Read by the player's 视频统计信息 panel: the resolution actually produced by the
  // current super resolution pass (0 while it is still being prepared).
  function info() {
    if (!active) return null;
    var plan = active.plan_;
    return {
      on: !active.stopped, sr: !!active.sr, fi: !!active.fi, hdr: !!active.hdr, anime: !!active.anime,
      outW: plan ? plan.outW : 0, outH: plan ? plan.outH : 0
    };
  }

  window.PlayerEnhance = { apply: apply, stop: stop, info: info };

})();
