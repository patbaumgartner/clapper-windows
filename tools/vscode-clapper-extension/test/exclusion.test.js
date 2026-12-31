'use strict';

const assert = require('node:assert/strict');
const { test } = require('node:test');
const { createExclusion } = require('../lib/exclusion');
const manifest = require('../package.json');

const defaults = manifest.contributes.configuration.properties['clapper.exclude'].default;

test('default globs skip files that usually hold secrets, at any depth and in any case', () => {
  const isExcluded = createExclusion(defaults);
  for (const file of [
    '.env', '.env.local', 'api/.env.production', '.ENV',
    'client_secret.json', 'config/MySecrets.yml', 'certs/server.pem', 'a/b/id.KEY',
  ]) {
    assert.equal(isExcluded(file), true, file);
  }
  for (const file of ['src/OrderService.java', 'environment.ts', 'src/env/index.js', 'keyboard.js', 'key']) {
    assert.equal(isExcluded(file), false, file);
  }
});

test('glob syntax', () => {
  const cases = [
    ['docs/*.md', 'docs/a.md', true],
    ['docs/*.md', 'docs/sub/a.md', false],
    ['docs/**/*.md', 'docs/a.md', true],
    ['docs/**/*.md', 'docs/x/y/a.md', true],
    ['**/private/**', 'a/private/b/c.txt', true],
    ['**/private/**', 'a/privateer/c.txt', false],
    ['**/*.{pem,key}', 'x/a.key', true],
    ['**/{a,b{1,2}}.txt', 'x/b2.txt', true],
    ['file?.txt', 'file1.txt', true],
    ['file[0-9].txt', 'filex.txt', false],
    ['file[!0-9].txt', 'filex.txt', true],
    ['a.b', 'axb', false],
    ['src\\*.js', 'src/a.js', true],
    ['**', 'any/thing', true],
    ['  ', 'a', false],
    // Broken patterns are taken literally instead of throwing.
    ['a{b', 'a{b', true],
    ['a[b', 'a[b', true],
    ['[z-a]', '[z-a]', true],
  ];
  for (const [glob, file, expected] of cases) {
    assert.equal(createExclusion([glob])(file), expected, `${glob} vs ${file}`);
  }
});
