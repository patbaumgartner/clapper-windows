'use strict';

const fs = require('node:fs');
const path = require('node:path');

/**
 * @param {import('node:test').TestContext} t
 * @returns {string} a directory that is removed when the test ends
 */
function tempDir(t) {
  const directory = fs.mkdtempSync(path.join(__dirname, '.tmp-'));
  t.after(() => fs.rmSync(directory, { recursive: true, force: true }));
  return directory;
}

module.exports = { tempDir };
