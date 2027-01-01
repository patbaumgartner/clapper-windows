'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { test } = require('node:test');
const { resolveStagingFile, StagingWriter } = require('../lib/staging');
const { tempDir } = require('./temp-dir');

test('staging file: setting, then environment, then platform default', () => {
  const windows = {
    platform: 'win32',
    env: { CLAPPER_STAGING_DIR: 'D:\\env', LOCALAPPDATA: 'C:\\Users\\me\\AppData\\Local' },
    home: 'C:\\Users\\me',
  };
  const windowsDefault = 'C:\\Users\\me\\AppData\\Local\\Clapper\\staging\\clapper-events.jsonl';
  assert.equal(resolveStagingFile('E:\\set', windows), 'E:\\set\\clapper-events.jsonl');
  assert.equal(resolveStagingFile(' ', windows), 'D:\\env\\clapper-events.jsonl');
  windows.env.CLAPPER_STAGING_DIR = '';
  assert.equal(resolveStagingFile('', windows), windowsDefault);
  windows.env.LOCALAPPDATA = undefined;
  assert.equal(resolveStagingFile(undefined, windows), windowsDefault);

  const linux = { platform: 'linux', env: {}, home: '/home/me' };
  assert.equal(resolveStagingFile('', linux), '/home/me/.clapper/staging/clapper-events.jsonl');
  assert.throws(() => resolveStagingFile('relative/dir', linux), /absolute/);
});

test('appends UTF-8 lines in order, without a BOM, keeping what other producers wrote', async (t) => {
  const file = path.join(tempDir(t), 'new', 'dir', 'clapper-events.jsonl');
  const writer = new StagingWriter(() => file, assert.fail);
  await writer.append({ text: 'Grüezi' });
  fs.appendFileSync(file, '{"other":true}\n');
  for (let i = 0; i < 20; i++) {
    void writer.append({ i });
  }
  await writer.flush();
  const expected = ['{"text":"Grüezi"}', '{"other":true}', ...Array.from({ length: 20 }, (_, i) => `{"i":${i}}`), ''];
  assert.equal(fs.readFileSync(file).toString('utf8'), expected.join('\n'));
});

test('reports the first failure only and recovers when writing works again', async (t) => {
  const directory = tempDir(t);
  const blocker = path.join(directory, 'blocker');
  fs.writeFileSync(blocker, '');
  let file = path.join(blocker, 'clapper-events.jsonl');
  const failures = [];
  const writer = new StagingWriter(() => file, (error) => failures.push(error));

  assert.deepEqual(await Promise.all([writer.append({}), writer.append({})]), [false, false]);
  assert.equal(failures.length, 1);

  file = path.join(directory, 'clapper-events.jsonl');
  assert.equal(await writer.append({ ok: 1 }), true);
  assert.equal(fs.readFileSync(file, 'utf8'), '{"ok":1}\n');
});
