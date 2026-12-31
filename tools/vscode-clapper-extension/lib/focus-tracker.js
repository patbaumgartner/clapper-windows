// @ts-check
'use strict';

/**
 * @typedef {{ file: string, line: number }} Position
 */

/**
 * @param {Position | undefined} a
 * @param {Position | undefined} b
 */
function isSame(a, b) {
  return a?.file === b?.file && a?.line === b?.line;
}

/**
 * Turns a stream of cursor positions into focus events: a position is reported once it has been held
 * for `delayMs`, and never twice in a row. The reported time is when the cursor arrived there.
 */
class FocusTracker {
  /**
   * @param {(position: Position, at: Date) => void} report
   * @param {number} [delayMs]
   */
  constructor(report, delayMs = 400) {
    this._report = report;
    this._delayMs = delayMs;
    /** @type {Position | undefined} */
    this._pending = undefined;
    /** @type {Position | undefined} */
    this._reported = undefined;
    /** @type {NodeJS.Timeout | undefined} */
    this._timer = undefined;
  }

  /** @param {Position | undefined} position undefined when the active document must not be logged */
  observe(position) {
    // Typing on one line fires many events; they must not keep pushing the report back.
    if (position && isSame(position, this._pending)) {
      return;
    }

    this._cancelPending();
    if (!position || isSame(position, this._reported)) {
      return;
    }

    const at = new Date();
    this._pending = position;
    this._timer = setTimeout(() => {
      this._pending = undefined;
      this._reported = position;
      this._report(position, at);
    }, this._delayMs);
  }

  /** Drops anything not yet reported and forgets the last position. */
  reset() {
    this._cancelPending();
    this._reported = undefined;
  }

  _cancelPending() {
    clearTimeout(this._timer);
    this._pending = undefined;
  }
}

module.exports = { FocusTracker };
