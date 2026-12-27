// Fullscreen adapter for cadu.design's Atmosphere Shader Playground (MIT).
// The original GLSL and the saved controls used for this scene live in atmosphere/.
(() => {
  'use strict';
  const {settings,seed}=window.focusMistPreset;
  const target=document.getElementById('scene')||document.querySelector('.stage-viewport')||document.body;
  let renderer, renderCanvas, video, poster, playRequested=false, readyWatchId=0, isMistActive=false;
  const pointer={x:.5,y:.54,presence:0};
  const aim={...pointer};
  let pointerIdle=true;
  // Each layer is lit by its own mass, normals and occlusion in the original
  // shader. Leave the shadow subtraction alone so the dark pockets survive.
  const fogTones = [
    ['base', 'Base', 0, .024, .23],
    ['back', 'Back', 0, .063, .31],
    ['cobalt', 'Cobalt', 1, .090, .22],
    ['back_lit', 'BackLit', 2, .16, .65],
    ['front', 'Front', 1, .086, .43],
    ['rim', 'Rim', 3, .19, .76],
    ['dense', 'Dense', 2, .20, .48],
    ['violet', 'Violet', 3, .075, .28],
    ['pointer', 'Pointer', 3, .135, .59],
  ];

  function stopReadyWatch() {
    if (readyWatchId) { cancelAnimationFrame(readyWatchId); readyWatchId = 0; }
  }

  let videoFailed = false;
  function initWebGL() {
    const canvas=document.createElement('canvas');
    renderCanvas=canvas;
    const tier = document.body?.dataset?.perfTier || 'high';
    const gl=canvas.getContext('webgl',{alpha:false,antialias:false,depth:false,
      stencil:false,preserveDrawingBuffer:true,failIfMajorPerformanceCaveat:true,
      powerPreference:tier==='high'?'high-performance':'low-power'});
    if(!gl){renderCanvas=undefined;return null;}
    const parallelExt=gl.getExtension('KHR_parallel_shader_compile');
    const program=gl.createProgram();
    function attach(type,source) {
      const shader=gl.createShader(type);
      gl.shaderSource(shader,source);gl.compileShader(shader);
      gl.attachShader(program,shader);gl.deleteShader(shader);
    }
    attach(gl.VERTEX_SHADER,window.focusMistShader.vertex);
    attach(gl.FRAGMENT_SHADER,window.focusMistShader.fragment);
    gl.linkProgram(program);

    let status='compiling';
    let uniforms=null;
    let previousLight;
    function setColor(name,color) {
      const rgb=parseInt(color.slice(1),16);
      gl.uniform3f(uniforms[name],((rgb>>16)&255)/255,((rgb>>8)&255)/255,(rgb&255)/255);
    }
    let lastT, lastStatic=false, lastDrawWallMs=-Infinity, hasDrawnFrame=false;
    const fpsCap=Math.max(15,Number(settings.fpsCap)||45);
    const minFrameMs=1000/fpsCap;

    function finalize() {
      if(!gl.getProgramParameter(program,gl.LINK_STATUS)){
        console.warn('薄雾切换到原版雾场录像',gl.getProgramInfoLog(program));
        gl.deleteProgram(program);
        status='failed';
        renderCanvas=undefined;
        canvas.width=canvas.height=0;
        gl.getExtension('WEBGL_lose_context')?.loseContext();
        return false;
      }
      gl.useProgram(program);
      const buffer=gl.createBuffer();gl.bindBuffer(gl.ARRAY_BUFFER,buffer);
      gl.bufferData(gl.ARRAY_BUFFER,new Float32Array([-1,-1,1,-1,-1,1,-1,1,1,-1,1,1]),gl.STATIC_DRAW);
      const a=gl.getAttribLocation(program,'a_position');
      gl.enableVertexAttribArray(a);gl.vertexAttribPointer(a,2,gl.FLOAT,false,0,0);
      uniforms={};
      for(let i=0;i<gl.getProgramParameter(program,gl.ACTIVE_UNIFORMS);i++){
        const {name}=gl.getActiveUniform(program,i);
        uniforms[name]=gl.getUniformLocation(program,name);
      }
    gl.uniform1f(uniforms.u_scroll, settings.scrollSim);
    gl.uniform2f(uniforms.u_seed, seed[0], seed[1]);
    gl.uniform1f(uniforms.u_view_mode, 0);

    gl.uniform1f(uniforms.u_time_scale, settings.timeScale);
    gl.uniform1f(uniforms.u_back_scale, settings.backScale);
    gl.uniform1f(uniforms.u_front_scale, settings.frontScale);
    gl.uniform1f(uniforms.u_warp_strength, settings.warpStrength);
    gl.uniform1f(uniforms.u_back_warp_mix, settings.backWarpMix);
    gl.uniform1f(uniforms.u_front_warp_mix, settings.frontWarpMix);
    gl.uniform2f(uniforms.u_back_cover, settings.backCoverLo, settings.backCoverHi);
    gl.uniform2f(uniforms.u_front_cover, settings.frontCoverLo, settings.frontCoverHi);
    gl.uniform2f(uniforms.u_dense_cover, settings.denseCoverLo, settings.denseCoverHi);
    gl.uniform2f(uniforms.u_height_fade, settings.heightFadeLo, settings.heightFadeHi);

    gl.uniform2f(uniforms.u_warp_drift_a, settings.warpDriftAx, settings.warpDriftAy);
    gl.uniform2f(uniforms.u_warp_drift_b, settings.warpDriftBx, settings.warpDriftBy);
    gl.uniform2f(uniforms.u_back_drift, settings.backDriftX, settings.backDriftY);
    gl.uniform2f(uniforms.u_front_drift, settings.frontDriftX, settings.frontDriftY);
    gl.uniform1f(uniforms.u_warp_scroll, settings.warpScroll);
    gl.uniform1f(uniforms.u_back_scroll, settings.backScroll);
    gl.uniform1f(uniforms.u_front_scroll, settings.frontScroll);

    gl.uniform2f(uniforms.u_light_step, settings.lightX, settings.lightY);
    gl.uniform1f(uniforms.u_back_shade_gain, settings.backShadeGain);
    gl.uniform1f(uniforms.u_front_shade_gain, settings.frontShadeGain);
    gl.uniform1f(uniforms.u_back_highlight_weight, settings.backHighlightWeight);
    gl.uniform1f(uniforms.u_front_highlight_weight, settings.frontHighlightWeight);
    gl.uniform1f(uniforms.u_dense_highlight_weight, settings.denseHighlightWeight);
    gl.uniform1f(uniforms.u_shadow_weight, settings.shadowWeight);
    gl.uniform1f(uniforms.u_volume_samples, settings.volumeSamples);
    gl.uniform1f(uniforms.u_cobalt_weight, settings.cobaltWeight);
    gl.uniform1f(uniforms.u_violet_weight, settings.violetWeight);

    setColor('u_color_shadow', settings.colorShadow);

    gl.uniform1f(uniforms.u_grain_amount, settings.grainAmount);
    gl.uniform1f(uniforms.u_grain_back_bias, settings.grainBackBias);
    gl.uniform1f(uniforms.u_grain_front_bias, settings.grainFrontBias);
    gl.uniform1f(uniforms.u_vignette_dark, settings.vignetteDark);
    gl.uniform1f(uniforms.u_vignette_range, settings.vignetteRange);
    gl.uniform1f(uniforms.u_quiet_floor, settings.quietFloor);
    gl.uniform1f(uniforms.u_quiet_range, settings.quietRange);
    gl.uniform1f(uniforms.u_pointer_inner, settings.pointerInner);
    gl.uniform1f(uniforms.u_pointer_outer, settings.pointerOuter);
      status='ready';
      return true;
    }

    function watchReducedReady() {
      if (readyWatchId || status !== 'compiling') return;
      const poll = () => {
        readyWatchId = 0;
        if (gl.isContextLost() || status !== 'compiling') return;
        if (parallelExt && !gl.getProgramParameter(program, parallelExt.COMPLETION_STATUS_KHR)) {
          readyWatchId = requestAnimationFrame(poll);
          return;
        }
        if (finalize()) {
          document.dispatchEvent(new CustomEvent('focusbackgroundready', { detail: 'mist' }));
        }
      };
      readyWatchId = requestAnimationFrame(poll);
    }

    canvas.addEventListener('webglcontextlost',event=>{if(event.target!==renderCanvas)return;event.preventDefault();stopReadyWatch();});
    canvas.addEventListener('webglcontextrestored',()=>{
      if(renderCanvas!==canvas)return;
      renderer=renderCanvas=undefined;
      canvas.width=canvas.height=0;
      gl.getExtension('WEBGL_lose_context')?.loseContext();
      document.dispatchEvent(new CustomEvent('focusbackgroundready',{detail:'mist'}));
    });
    return function draw(ctx,frame,light){
      if(gl.isContextLost())return 'failed';
      if(status==='compiling'){
        if(parallelExt && !gl.getProgramParameter(program,parallelExt.COMPLETION_STATUS_KHR)){
          if(frame.reduced || frame.paused)watchReducedReady();
          return 'pending';
        }
        if(!finalize())return 'failed';
      }
      if(status!=='ready')return 'failed';
      // The background is composited into this canvas before it reaches the display.
      const scale=Math.min(devicePixelRatio||1,settings.dprCap,
        ctx.canvas.width/frame.w,ctx.canvas.height/frame.h);
      const w=Math.max(1,Math.round(frame.w*scale)),h=Math.max(1,Math.round(frame.h*scale));
      const resized=canvas.width!==w||canvas.height!==h;
      if(resized){canvas.width=w;canvas.height=h;gl.viewport(0,0,w,h)}
      const t=frame.reduced?0:(frame.current ?? frame.t);
      const moving=!frame.reduced&&!frame.paused;
      const now=performance.now();
      const due=!moving ? (!lastStatic || lastT!==t) : (lastStatic || now-lastDrawWallMs+0.5>=minFrameMs);
      if(resized || !hasDrawnFrame || due || (!moving && previousLight !== light)){
        if (previousLight !== light) {
          for (const [uniform, property, role, level, strength] of fogTones) {
            const base = settings['color' + property];
            setColor('u_color_' + uniform, light?.tone(base, role, level, strength) || base);
          }
          previousLight = light;
        }
        const enabled=settings.pointerEnabled && !frame.reduced;
        if(enabled && moving){
          const dt=Math.max(0,now-lastDrawWallMs)/1000;
          const follow=pointer.presence<.01?1:1-Math.exp(-dt*34);
          pointer.x+=(aim.x-pointer.x)*follow;pointer.y+=(aim.y-pointer.y)*follow;
          pointer.presence+=(aim.presence-pointer.presence)*(1-Math.exp(-dt*(aim.presence?16:5)));
        }
        gl.uniform2f(uniforms.u_resolution,w,h);gl.uniform1f(uniforms.u_time,t);
        const music = !frame.reduced && frame.music;
        gl.uniform3f(uniforms.u_music, music?.kick || 0, music?.spark || 0, music?.drive || 0);
        gl.uniform2f(uniforms.u_pointer,pointer.x,pointer.y);
        gl.uniform1f(uniforms.u_pointer_presence,enabled?pointer.presence:0);
        gl.drawArrays(gl.TRIANGLES,0,6);
        lastStatic=!moving;lastT=t;lastDrawWallMs=now;hasDrawnFrame=true;
      }
      ctx.drawImage(canvas,0,0,frame.w,frame.h);return 'ready';
    };
  }

  function pauseVideo() {
    if(video){playRequested=false;video.pause()}
  }
  function deactivate() {
    isMistActive = false;
    videoFailed = false;
    stopReadyWatch();
    pauseVideo();
    if (video) {
      video.removeAttribute('src');
      video.load();
      video = undefined;
    }
    poster = undefined;
    if (renderCanvas) {
      const oldCanvas = renderCanvas;
      const loseExt = oldCanvas.getContext('webgl')?.getExtension('WEBGL_lose_context');
      renderCanvas = undefined;
      renderer = undefined;
      oldCanvas.width = oldCanvas.height = 1;
      loseExt?.loseContext();
    } else {
      renderer = undefined;
    }
  }
  function drawPosterFrame(ctx,frame){
    if (!poster) {
      poster = new Image();
      poster.onload = () => document.dispatchEvent(new CustomEvent('focusbackgroundready', { detail: 'mist' }));
      poster.src = 'atmosphere/first-frame.jpg?v=20261227-focus';
    }
    if(!poster.naturalWidth){ctx.fillStyle=settings.colorBase;ctx.fillRect(0,0,frame.w,frame.h);return}
    const sw=poster.naturalWidth,sh=poster.naturalHeight;
    const factor=Math.max(frame.w/sw,frame.h/sh),dw=sw*factor,dh=sh*factor;
    ctx.drawImage(poster,(frame.w-dw)/2,(frame.h-dh)/2,dw,dh);
  }
  function drawRecording(ctx,frame){
    if (!poster) {
      poster = new Image();
      poster.onload = () => document.dispatchEvent(new CustomEvent('focusbackgroundready', { detail: 'mist' }));
      poster.src = 'atmosphere/first-frame.jpg?v=20261227-focus';
    }
    if (frame.reduced || frame.paused || document.hidden) {
      if (playRequested) pauseVideo();
    } else {
      if (!video) {
        video = document.createElement('video');
        video.muted = true;
        video.loop = true;
        video.playsInline = true;
        const source = video;
        video.addEventListener('error', () => {
          if (source !== video) return;
          videoFailed = true;
          pauseVideo();
          document.dispatchEvent(new CustomEvent('focusbackgroundready', { detail: 'mist' }));
        });
        video.src = 'atmosphere/mist-loop.mp4?v=20261227-focus';
      }
      if (!playRequested && !videoFailed && !video.error) {
        playRequested = true;
        const source = video;
        video.play().catch(error => {
          if (video !== source || error.name === 'AbortError') return;
          videoFailed = true;
          playRequested = false;
        });
      }
    }
    const src=!frame.reduced && !videoFailed && !video?.error && video?.readyState>=2?video:poster.naturalWidth?poster:null;
    if(!src){ctx.fillStyle=settings.colorBase;ctx.fillRect(0,0,frame.w,frame.h);return}
    const sw=src.videoWidth||src.naturalWidth,sh=src.videoHeight||src.naturalHeight;
    const factor=Math.max(frame.w/sw,frame.h/sh),dw=sw*factor,dh=sh*factor;
    ctx.drawImage(src,(frame.w-dw)/2,(frame.h-dh)/2,dw,dh);
  }
  function drawBackground(ctx,frame){
    isMistActive = true;
    if(renderer===undefined)renderer=initWebGL();
    const light = window.focusAlbum.material(frame.reduced);
    const state=renderer?renderer(ctx,frame,light):'failed';
    if(state==='ready'){
      if(video){
        pauseVideo();
        const old=video;
        video=undefined;
        old.removeAttribute('src');
        old.load();
      }
      return;
    }
    if(state==='pending')drawPosterFrame(ctx,frame);
    else drawRecording(ctx,frame);
    // Keep the recorded fallback on the same lighting cue as the shader.
    if (frame.music && !frame.reduced) {
      const m = frame.music;
      ctx.save();
      ctx.globalCompositeOperation = 'screen';
      ctx.globalAlpha = .20*m.drive + .076*m.kick + .058*m.spark;
      const rim = ctx.createLinearGradient(0,0,frame.w,frame.h);
      rim.addColorStop(0, settings.colorRim);
      rim.addColorStop(.5, 'transparent');
      rim.addColorStop(1, settings.colorBackLit);
      ctx.fillStyle = rim;
      ctx.fillRect(0,0,frame.w,frame.h);
      ctx.restore();
    }
    // On the recorded fallback keep the luminance of the moving fog intact.
    if (light) {
      ctx.save();
      ctx.globalCompositeOperation = 'color';
      ctx.globalAlpha = .51 * light.amount;
      const tint = ctx.createLinearGradient(0, frame.h, frame.w, 0);
      tint.addColorStop(0,light.tone(settings.colorRim,3,.25));
      tint.addColorStop(.64,light.tone(settings.colorBack,0,.12));
      tint.addColorStop(1,light.tone(settings.colorViolet,1,.20));
      ctx.fillStyle = tint;
      ctx.fillRect(0,0,frame.w,frame.h);
      ctx.restore();
    }
  }
  function pointerMove(event){
    if(!isMistActive)return;
    const w=Math.max(window.innerWidth||1,1);
    const h=Math.max(window.innerHeight||1,1);
    aim.x=Math.max(0,Math.min(1,event.clientX/w));
    aim.y=Math.max(0,Math.min(1,1-event.clientY/h));
    aim.presence=1;
    pointerIdle=false;
  }
  function setCoupling(x,y,presence){
    if(!pointerIdle)return;
    aim.x=x;aim.y=1-y;aim.presence=presence*.72;
  }
  target.addEventListener('pointermove',pointerMove,{passive:true});
  target.addEventListener('pointerleave',()=>{aim.presence=0;pointerIdle=true});
  document.addEventListener('visibilitychange',()=>{if(document.hidden)pauseVideo()});
  window.addEventListener('pagehide',pauseVideo);

  // The letter mask has its own fine texture. The air follows the front layer's drift.
  function wind() {
    const n=Math.hypot(settings.frontDriftX,settings.frontDriftY)||1;
    return {x:settings.frontDriftX/n,y:settings.frontDriftY/n};
  }
  function blend(a, b, amount) {
    return a + (b - a) * amount;
  }

  function lattice(x, y, seed) {
    const n = Math.imul(x + seed, 374761393) ^ Math.imul(y - seed, 668265263);
    return ((Math.imul(n ^ (n >>> 13), 1274126177) >>> 8) & 0xffff) / 65535;
  }

  function noise(x, y, seed) {
    const ix = Math.floor(x);
    const iy = Math.floor(y);
    let a = x - ix;
    let b = y - iy;
    a = a * a * (3 - 2 * a);
    b = b * b * (3 - 2 * b);
    return blend(
      blend(lattice(ix, iy, seed), lattice(ix + 1, iy, seed), a),
      blend(lattice(ix, iy + 1, seed), lattice(ix + 1, iy + 1, seed), a),
      b,
    );
  }

  function billow(x, y, seed) {
    return 0.53 * noise(x, y, seed)
      + 0.25 * noise(x * 1.77 + y * 0.68, y * 1.91 - x * 0.55, seed + 7)
      + 0.14 * noise(x * 3.42 - y * 1.24, y * 3.32 + x * 1.54, seed + 17)
      + 0.08 * noise(x * 6.93 + y * 2.34, y * 7.61 - x * 1.74, seed + 31);
  }
  window.focusMist={drawBackground,billow,wind,deactivate,suspend:pauseVideo,setCoupling};
})();
