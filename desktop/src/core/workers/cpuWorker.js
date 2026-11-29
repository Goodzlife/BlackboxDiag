'use strict';

const { parentPort, workerData } = require('worker_threads');

// FR-03(1): CPU Floating-Point SIMD-style Vector Worker
const seed = (workerData && workerData.workerId) || 0;
const a = new Float64Array(4);
const b = new Float64Array([0.999999, 0.999998, 0.999997, 0.999996]);
const c = new Float64Array([0.5, 0.25, 0.75, 0.125]);
a[0] = 1.000001 + seed * 0.0001;
a[1] = 1.000002;
a[2] = 1.000003;
a[3] = 1.000004;

let running = true;
parentPort.on('message', (msg) => {
  if (msg === 'stop') running = false;
});

function runBatch() {
  if (!running) {
    process.exit(0);
    return;
  }

  let x0 = a[0], x1 = a[1], x2 = a[2], x3 = a[3];
  const b0 = b[0], b1 = b[1], b2 = b[2], b3 = b[3];
  const c0 = c[0], c1 = c[1], c2 = c[2], c3 = c[3];

  const iters = 250_000;
  for (let i = 0; i < iters; i++) {
    x0 = x0 * b0 + c0;
    x1 = x1 * b1 + c1;
    x2 = x2 * b2 + c2;
    x3 = x3 * b3 + c3;
    x0 = x0 * b1 + c2;
    x1 = x1 * b2 + c3;
    x2 = x2 * b3 + c0;
    x3 = x3 * b0 + c1;
  }

  if (!Number.isFinite(x0) || Math.abs(x0) > 1e100) {
    x0 = 1.0001; x1 = 1.0002; x2 = 1.0003; x3 = 1.0004;
  }
  a[0] = x0; a[1] = x1; a[2] = x2; a[3] = x3;

  // 8 multiply-add ops = 16 FLOPs per iteration
  parentPort.postMessage({ flops: iters * 16 });
  setImmediate(runBatch);
}

runBatch();
