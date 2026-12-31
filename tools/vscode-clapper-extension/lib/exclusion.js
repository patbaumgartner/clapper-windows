// @ts-check
'use strict';

/**
 * @param {string} text
 * @returns {string}
 */
function escapeRegExp(text) {
  return text.replace(/[\\^$.*+?()[\]{}|/-]/g, '\\$&');
}

/**
 * Finds the brace that closes the one at `start`, honouring nesting.
 *
 * @param {string} glob
 * @param {number} start
 * @returns {number} -1 when the brace is never closed
 */
function findClosingBrace(glob, start) {
  let depth = 0;
  for (let i = start; i < glob.length; i++) {
    if (glob[i] === '{') {
      depth++;
    } else if (glob[i] === '}' && --depth === 0) {
      return i;
    }
  }
  return -1;
}

/**
 * @param {string} text the text between two braces
 * @returns {string[]} the alternatives, split at top-level commas only
 */
function splitAlternatives(text) {
  const parts = [''];
  let depth = 0;
  for (const char of text) {
    if (char === ',' && depth === 0) {
      parts.push('');
      continue;
    }
    if (char === '{') {
      depth++;
    } else if (char === '}') {
      depth--;
    }
    parts[parts.length - 1] += char;
  }
  return parts;
}

/**
 * @param {string} glob
 * @returns {string} regular expression source, without anchors
 */
function globToSource(glob) {
  let source = '';
  let i = 0;
  while (i < glob.length) {
    const char = glob[i];
    const atSegmentStart = i === 0 || glob[i - 1] === '/';

    if (atSegmentStart && glob.startsWith('**/', i)) {
      while (glob.startsWith('**/', i)) {
        i += 3;
      }
      source += '(?:[^/]+/)*';
      continue;
    }
    if (atSegmentStart && glob.slice(i) === '**') {
      return source + '.*';
    }
    if (char === '*') {
      while (glob[i] === '*') {
        i++;
      }
      source += '[^/]*';
      continue;
    }
    if (char === '?') {
      source += '[^/]';
      i++;
      continue;
    }
    if (char === '{') {
      const end = findClosingBrace(glob, i);
      if (end !== -1) {
        const alternatives = splitAlternatives(glob.slice(i + 1, end));
        source += `(?:${alternatives.map(globToSource).join('|')})`;
        i = end + 1;
        continue;
      }
    }
    if (char === '[') {
      const set = /^\[([!^]?)([^\]/]+)\]/.exec(glob.slice(i));
      if (set) {
        const members = set[2].replace(/[\\[^]/g, '\\$&');
        source += set[1] ? `[^/${members}]` : `[${members}]`;
        i += set[0].length;
        continue;
      }
    }
    source += escapeRegExp(char);
    i++;
  }
  return source;
}

/**
 * Supports `*`, `**`, `?`, `{a,b}` and `[abc]`, like VS Code's own glob settings. Matching ignores
 * case because this is a privacy filter: `.ENV` and `Secrets.json` must not slip through.
 *
 * @param {string} glob
 * @returns {RegExp}
 */
function globToRegExp(glob) {
  const normalized = glob.trim().replace(/\\/g, '/');
  try {
    return new RegExp(`^${globToSource(normalized)}$`, 'i');
  } catch {
    // For example a reversed range such as [z-a]: match the pattern literally instead.
    return new RegExp(`^${escapeRegExp(normalized)}$`, 'i');
  }
}

/**
 * @param {readonly string[]} globs
 * @returns {(...paths: string[]) => boolean} true when any path matches any glob
 */
function createExclusion(globs) {
  const expressions = globs.filter((glob) => glob.trim() !== '').map(globToRegExp);
  return (...paths) => paths.some((path) => expressions.some((expression) => expression.test(path)));
}

module.exports = { createExclusion };
