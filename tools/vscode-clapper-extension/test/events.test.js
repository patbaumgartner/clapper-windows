'use strict';

const assert = require('node:assert/strict');
const { test } = require('node:test');
const { focusEvent, isLoggable, markerEvent, toLoggedFile } = require('../lib/events');

const uri = (path, scheme = 'file') => ({ scheme, path });

test('events serialize exactly as the staging contract says', () => {
  const at = new Date(Date.UTC(2026, 11, 31, 20, 15, 3, 123));
  assert.equal(
    JSON.stringify(focusEvent(at, 'src/OrderService.java', 44)),
    '{"at":"2026-12-31T20:15:03.123Z","kind":"focus","app":"Code","file":"src/OrderService.java","line":44}',
  );
  assert.equal(
    JSON.stringify(markerEvent(at, 'chapter', 'The build')),
    '{"at":"2026-12-31T20:15:03.123Z","kind":"marker","label":"chapter","text":"The build"}',
  );
});

test('files are relative to the workspace folder, or only a basename outside of it', () => {
  const cases = [
    ['/home/me/demo/src/A.java', '/home/me/demo', 'src/A.java'],
    ['/home/me/demo/src/A.java', '/home/me/demo/', 'src/A.java'],
    ['/C:/Users/me/demo/src/A.java', '/c:/users/me/demo', 'src/A.java'],
    ['/home/me/notes.txt', undefined, 'notes.txt'],
    ['/home/me/demo-two/A.java', '/home/me/demo', 'A.java'],
    ['/home/me/Demo/A.java', '/home/me/demo', 'A.java'],
    ['/etc/hosts', '/', 'etc/hosts'],
  ];
  for (const [file, folder, expected] of cases) {
    assert.equal(toLoggedFile(uri(file), folder && uri(folder)), expected, `${file} in ${folder}`);
  }
});

test('only real files are loggable', () => {
  assert.deepEqual(
    ['file', 'vscode-remote', 'untitled', 'output', 'git', 'vscode-userdata'].filter((s) => isLoggable(uri('/a', s))),
    ['file', 'vscode-remote'],
  );
});
