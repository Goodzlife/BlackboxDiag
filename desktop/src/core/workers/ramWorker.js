'use strict';

const { parentPort, workerData } = require('worker_threads');

// FR-03(2): RAM Buffer Pattern Inversion & Bit-Flip Verification Worker
const sizeMb = Math.min(256, Math.max(16, (workerData && workerData.sizeMb) || 64));
const elementCount = Math.floor((sizeMb * 1024 * 1024) / 8);
const buffer = new BigUint64Array(elementCount);
const mask64 = 0xFFFFFFFFFFFFFFFFn;

const patterns = [
  0xAAAAAAAAAAAAAAAAn,
  0xFFFFFFFFFFFFFFFFn,
  0x0F0F0F0F0F0F0F0Fn,
  0xA5A55A5AF0F00F0Fn
];

let running = true;
let patternIndex = 0;

parentPort.on('message', (msg) => {
  if (msg === 'stop') running = false;
});

function runPass() {
  if (!running) {
    process.exit(0);
    return;
  }

  const base = patterns[patternIndex++ % patterns.length];
  const inv = (~base) & mask64;
  let errors = 0;

  // Phase 1: Write base pattern
  buffer.fill(base);

  // Phase 2: Verify base pattern & invert in place
  for (let i = 0; i < elementCount; i++) {
    if (buffer[i] !== base) errors++;
    buffer[i] = inv;
  }

  // Phase 3: Verify inverted pattern
  for (let i = 0; i < elementCount; i++) {
    if (buffer[i] !== inv) errors++;
  }

  // 3 full scans of the buffer
  const bytesVerified = elementCount * 8 * 3;
  parentPort.postMessage({ bytesVerified, errors, passes: 1 });
  setImmediate(runPass);
}

runPass();
