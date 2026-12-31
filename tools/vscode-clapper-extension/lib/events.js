// @ts-check
'use strict';

/**
 * The parts of a `vscode.Uri` that are used here.
 * @typedef {{ scheme: string, path: string }} UriLike
 */

const LOGGED_SCHEMES = new Set(['file', 'vscode-remote']);

/**
 * @param {UriLike} uri
 * @returns {boolean} false for untitled, output, git, settings and other virtual documents
 */
function isLoggable(uri) {
  return LOGGED_SCHEMES.has(uri.scheme);
}

/**
 * The name that goes into the log. Files outside the workspace are reduced to their basename so that
 * home directory and user names never leak.
 *
 * @param {UriLike} uri
 * @param {UriLike | undefined} workspaceFolder
 * @returns {string}
 */
function toLoggedFile(uri, workspaceFolder) {
  const basename = uri.path.slice(uri.path.lastIndexOf('/') + 1);
  if (!workspaceFolder) {
    return basename;
  }

  const root = workspaceFolder.path.endsWith('/') ? workspaceFolder.path : `${workspaceFolder.path}/`;
  // Windows paths ignore case, and the drive letter really does arrive in either case.
  const isWindowsPath = /^\/[a-z]:/i.test(root);
  const isInside = isWindowsPath
    ? uri.path.toLowerCase().startsWith(root.toLowerCase())
    : uri.path.startsWith(root);
  return isInside ? uri.path.slice(root.length) : basename;
}

/**
 * @param {Date} at
 * @param {string} file
 * @param {number} line 1-based
 */
function focusEvent(at, file, line) {
  return { at: at.toISOString(), kind: 'focus', app: 'Code', file, line };
}

/**
 * @param {Date} at
 * @param {'chapter' | 'retake'} label
 * @param {string} text the chapter title, or `start` / `end` for a retake
 */
function markerEvent(at, label, text) {
  return { at: at.toISOString(), kind: 'marker', label, text };
}

module.exports = { isLoggable, toLoggedFile, focusEvent, markerEvent };
