// @ts-check
'use strict';

const fs = require('node:fs/promises');
const os = require('node:os');
const path = require('node:path');

const STAGING_FILE = 'clapper-events.jsonl';

/**
 * @typedef {object} Environment
 * @property {NodeJS.Platform} platform
 * @property {Record<string, string | undefined>} env
 * @property {string} home
 */

/**
 * @param {string | undefined} setting value of `clapper.stagingDirectory`
 * @param {Environment} [environment]
 * @returns {string} path of the staging file
 */
function resolveStagingFile(
  setting,
  { platform, env, home } = { platform: process.platform, env: process.env, home: os.homedir() },
) {
  const paths = platform === 'win32' ? path.win32 : path.posix;
  const configured = setting?.trim() || env.CLAPPER_STAGING_DIR;
  if (configured) {
    if (!paths.isAbsolute(configured)) {
      throw new Error(`the staging directory must be an absolute path: ${configured}`);
    }
    return paths.join(configured, STAGING_FILE);
  }

  if (platform === 'win32') {
    const localAppData = env.LOCALAPPDATA || paths.join(home, 'AppData', 'Local');
    return paths.join(localAppData, 'Clapper', 'staging', STAGING_FILE);
  }
  return paths.join(home, '.clapper', 'staging', STAGING_FILE);
}

/** Appends events to the staging file, one at a time and in order. Failures never reject. */
class StagingWriter {
  /**
   * @param {() => string} getFile evaluated for every write so that a changed setting applies at once
   * @param {(error: Error) => void} onFirstFailure called at most once
   */
  constructor(getFile, onFirstFailure) {
    this._getFile = getFile;
    this._onFirstFailure = onFirstFailure;
    this._hasFailed = false;
    this._queue = Promise.resolve();
  }

  /**
   * @param {object} event
   * @returns {Promise<boolean>} false when the event could not be written
   */
  append(event) {
    const result = this._queue.then(() => this._write(`${JSON.stringify(event)}\n`));
    this._queue = result.then(() => undefined);
    return result;
  }

  /** @returns {Promise<void>} resolves once everything appended so far has been handled */
  flush() {
    return this._queue;
  }

  /** @param {string} text */
  async _write(text) {
    try {
      const file = this._getFile();
      await fs.mkdir(path.dirname(file), { recursive: true });
      await fs.appendFile(file, text, 'utf8');
      return true;
    } catch (error) {
      if (!this._hasFailed) {
        this._hasFailed = true;
        this._onFirstFailure(/** @type {Error} */ (error));
      }
      return false;
    }
  }
}

module.exports = { resolveStagingFile, StagingWriter };
