// The live wave while a voice message records (designer, 7 December 2026: chosen after comparing ChatGPT's and Gemini's
// on the Pixel). A row of dots; each moment of sound comes in at the right as a rounded bar and the row slides left, so
// the last few seconds of speech stay in sight, and silence stays dots. The recorder sends a level (0 to 1) about ten
// times a second; this draws at the screen's own rate, so it flows instead of stepping. The colour is the canvas's CSS
// colour, so it follows the theme. The chat's voice notes use the same bars (voice.js, drawNote).

const SLOT = 6, BAR = 3;   // 3px bars, 3px apart
const GATE = 0.12;         // a quiet room's hiss, under about a tenth, is silence

export function bind(canvas) {
  const context = canvas.getContext("2d");
  const reduced = matchMedia("(prefers-reduced-motion: reduce)");
  const samples = [];      // newest first
  let width = 0, height = 0, ratio = 1, colour = "#000", frame = 0, running = true, frames = 0;
  let pushedAt = performance.now(), every = 100, paused = false;

  const size = () => {
    const box = canvas.getBoundingClientRect();
    ratio = devicePixelRatio || 1; width = box.width; height = box.height;
    canvas.width = Math.round(width * ratio); canvas.height = Math.round(height * ratio);
    colour = getComputedStyle(canvas).color;
  };
  const observer = new ResizeObserver(size);
  observer.observe(canvas);
  size();

  const pill = (x, h) => {
    context.beginPath();
    context.roundRect(x - BAR / 2, (height - h) / 2, BAR, h, BAR / 2);
    context.fill();
  };

  const tick = (now) => {
    if (!running) return;
    if (++frames % 30 === 0) colour = getComputedStyle(canvas).color;
    context.setTransform(ratio, 0, 0, ratio, 0, 0);
    context.clearRect(0, 0, width, height);
    context.fillStyle = colour;
    // Between readings the row keeps sliding, so the motion is continuous.
    const progress = reduced.matches || paused ? 0 : Math.min(1, (now - pushedAt) / every);
    const slots = Math.ceil(width / SLOT) + 2;
    for (let k = 0; k < slots; k++) {
      const x = width - BAR / 2 - (k + progress) * SLOT;
      if (x < -BAR) break;
      pill(x, Math.max(BAR, Math.pow(samples[k] ?? 0, 0.85) * height));
    }
    frame = requestAnimationFrame(tick);
  };
  frame = requestAnimationFrame(tick);

  return {
    /** One reading from the microphone: 0 (silence) to 1. */
    push(value, isPaused) {
      paused = isPaused;
      if (isPaused) return;
      const now = performance.now();
      every += (Math.min(250, Math.max(40, now - pushedAt)) - every) * 0.3;
      pushedAt = now;
      samples.unshift(Math.max(0, Math.min(1, (value - GATE) / (1 - GATE))));
      if (samples.length > 400) samples.length = 400;
    },
    dispose() { running = false; cancelAnimationFrame(frame); observer.disconnect(); }
  };
}

// The same wave for a voice note whose level voice.js writes onto an element as --level (VoiceNoteRecording, designer,
// 16 December 2026: Knowledge's recorder looks as the Inbox's): read ten times a second, as the Inbox recorder pushes.
export function follow(canvas, host) {
  const wave = bind(canvas);
  let paused = false;
  const timer = setInterval(() => wave.push(Number.parseFloat(host?.style?.getPropertyValue("--level")) || 0, paused), 100);
  return {
    pause(isPaused) { paused = isPaused; },
    dispose() { clearInterval(timer); wave.dispose(); }
  };
}
