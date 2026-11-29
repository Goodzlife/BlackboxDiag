'use strict';

const fs = require('fs');
const path = require('path');
const { parentPort, workerData } = require('worker_threads');

// FR-03(4): Storage Multi-threaded WriteThrough I/O Burst Worker
const workDir = workerData.workDir;
const workerId = workerData.workerId || 0;
const blocksPerPass = workerData.blocksPerPass || 16; // 16 MB per pass
const blockSize = 1024 * 1024; // 1 MB

fs.mkdirSync(workDir, { recursive: true });
const filePath = path.join(workDir, `ioburst_${workerId}_${Date.now()}.tmp`);
const writeBuf = Buffer.alloc(blockSize);
const readBuf = Buffer.alloc(blockSize);

let running = true;
let passSeed = (workerId + 1) & 0xff;

parentPort.on('message', (msg) => {
  if (msg === 'stop') running = false;
});

function cleanup() {
  try {
    if (fs.existsSync(filePath)) fs.unlinkSync(filePath);
  } catch {}
}

function runBurst() {
  if (!running) {
    cleanup();
    process.exit(0);
    return;
  }

  let bytesTransferred = 0;
  let errors = 0;
  passSeed = (passSeed + 1) & 0xff;
  writeBuf.fill(passSeed);

  const flags =
    fs.constants.O_RDWR |
    fs.constants.O_CREAT |
    fs.constants.O_TRUNC |
    (fs.constants.O_SYNC || 0);

  let fd = null;
  try {
    fd = fs.openSync(filePath, flags, 0o600);

    // Write burst
    for (let b = 0; b < blocksPerPass && running; b++) {
      writeBuf[0] = b & 0xff;
      fs.writeSync(fd, writeBuf, 0, blockSize, b * blockSize);
      bytesTransferred += blockSize;
    }
    fs.fsyncSync(fd);

    // Read-back verification burst
    for (let b = 0; b < blocksPerPass && running; b++) {
      const n = fs.readSync(fd, readBuf, 0, blockSize, b * blockSize);
      bytesTransferred += n;
      if (n !== blockSize || readBuf[0] !== (b & 0xff) || readBuf[blockSize - 1] !== passSeed) {
        errors++;
      }
    }
  } catch {
    errors++;
  } finally {
    if (fd !== null) {
      try { fs.closeSync(fd); } catch {}
    }
  }

  parentPort.postMessage({ bytesTransferred, errors });
  if (!running) {
    cleanup();
    process.exit(0);
  } else {
    setImmediate(runBurst);
  }
}

runBurst();
