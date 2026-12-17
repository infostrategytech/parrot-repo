/* Blazor's JavaScript initializer for this library: loaded and called by
   blazor.web.js itself. Tells early-input.js when the live connection has
   started, so a page with no design-system fields still stops holding early
   typing and submits. */
import { watchEmptyStateFill } from "./js/empty-state-fill.js";

export function afterServerStarted() {
  window.auroraEarly?.connected();
}

// Whole-view empty states centre in the free space (empty-state-fill.js). Started as soon as this file loads,
// on the web and in the phone app's web view alike, so it is already watching when the first page draws.
watchEmptyStateFill();
