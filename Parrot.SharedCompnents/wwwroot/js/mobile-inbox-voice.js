// Browser preview adapter only. Native uses the platform recorder, not WebView permissions.
export async function start() {
  if (!navigator.mediaDevices?.getUserMedia || typeof MediaRecorder === 'undefined') throw new Error('Recording unavailable');
  const stream = await navigator.mediaDevices.getUserMedia({ audio: true });
  let recorder, context, analyser, timer, failed = false, complete = false;
  try {
    const mime = ['audio/webm;codecs=opus', 'audio/mp4'].find(type => MediaRecorder.isTypeSupported(type));
    if (!mime) throw new Error('Recording format unavailable');
    recorder = new MediaRecorder(stream, { mimeType: mime, audioBitsPerSecond: 64000 });
    const chunks = []; let bytes = 0, elapsed = 0, from = performance.now(), paused = false;
    context = new AudioContext(); analyser = context.createAnalyser(); analyser.fftSize = 256;
    context.createMediaStreamSource(stream).connect(analyser);
    const samples = new Uint8Array(analyser.fftSize);
    const seconds = () => Math.floor((elapsed + (paused ? 0 : performance.now() - from)) / 1000);
    const release = () => { clearTimeout(timer); document.removeEventListener('visibilitychange', visibility); stream.getTracks().forEach(track => track.stop()); context?.close().catch(() => {}); };
    const interrupt = () => { failed = true; if (recorder.state !== 'inactive') recorder.stop(); release(); };
    const visibility = () => { if (document.hidden && !complete) interrupt(); };
    document.addEventListener('visibilitychange', visibility);
    recorder.ondataavailable = event => { if (!event.data.size) return; bytes += event.data.size; if (bytes > 5 * 1024 * 1024) { interrupt(); return; } chunks.push(event.data); };
    recorder.onerror = interrupt;
    timer = setTimeout(interrupt, 125000); recorder.start(250);
    return {
      status() { analyser.getByteTimeDomainData(samples); const level = Math.min(1, Math.max(...samples.map(sample => Math.abs(sample - 128))) / 50); return { seconds: seconds(), level: paused ? 0 : level, paused, interrupted: failed }; },
      format() { return mime.startsWith('audio/mp4') ? 'audio/mp4' : 'audio/webm'; },
      pause() { if (complete || paused) return; recorder.pause(); elapsed += performance.now() - from; paused = true; },
      resume() { if (complete || !paused) return; recorder.resume(); from = performance.now(); paused = false; },
      async stop() {
        if (complete || failed) throw new Error('Recording interrupted'); complete = true;
        await new Promise(resolve => { recorder.onstop = resolve; recorder.stop(); }); release();
        const blob = new Blob(chunks, { type: mime });
        // IJSStreamReference return conversion is performed by Blazor; return
        // the bytes, not an already-wrapped reference (which gets wrapped twice).
        return new Uint8Array(await blob.arrayBuffer());
      },
      cancel() { if (!complete) { complete = true; if (recorder.state !== 'inactive') recorder.stop(); } release(); }
    };
  } catch (error) { clearTimeout(timer); stream.getTracks().forEach(track => track.stop()); context?.close().catch(() => {}); throw error; }
}
